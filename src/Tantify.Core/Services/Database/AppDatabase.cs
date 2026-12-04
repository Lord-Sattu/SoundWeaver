using System.Text.Json;
using Microsoft.Data.Sqlite;
using Tantify.Core.Models;

namespace Tantify.Core.Services.Database;

/// <summary>
/// Cross-platform SQLite persistence layer using Microsoft.Data.Sqlite.
/// Stores user preferences, playlists, liked tracks, play history,
/// offline downloads, and local library track index.
/// </summary>
public sealed class AppDatabase
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private readonly string _connectionString;
    private bool _initialized;

    public AppDatabase(string? dbPath = null)
    {
        var path = dbPath;
        if (string.IsNullOrWhiteSpace(path))
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var dir = Path.Combine(appData, "SoundWeaver");
            Directory.CreateDirectory(dir);
            path = Path.Combine(dir, "soundweaver.db");

            // Smooth migration from legacy TantiTunes / Tantify database if present
            if (!File.Exists(path))
            {
                string[] legacyPaths =
                [
                    Path.Combine(appData, "TantiTunes", "tantitunes.db"),
                    Path.Combine(appData, "Tantify", "tantify.db")
                ];
                foreach (var legacyDb in legacyPaths)
                {
                    if (File.Exists(legacyDb))
                    {
                        try
                        {
                            File.Copy(legacyDb, path);
                            break;
                        }
                        catch { }
                    }
                }
            }
        }
        else
        {
            var parent = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(parent))
                Directory.CreateDirectory(parent);
        }

        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = path,
            ForeignKeys = true,
            Pooling = false
        }.ToString();
    }

    private async Task<SqliteConnection> OpenAsync(CancellationToken ct = default)
    {
        var conn = new SqliteConnection(_connectionString);
        await conn.OpenAsync(ct);

        if (!_initialized)
        {
            await InitializeSchemaAsync(conn, ct);
            _initialized = true;
        }
        return conn;
    }

    private static async Task InitializeSchemaAsync(SqliteConnection conn, CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS preferences (
                key TEXT PRIMARY KEY,
                value TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS liked_tracks (
                id TEXT PRIMARY KEY,
                payload TEXT NOT NULL,
                liked_at INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS play_history (
                id TEXT PRIMARY KEY,
                payload TEXT NOT NULL,
                played_at INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS playlists (
                id TEXT PRIMARY KEY,
                name TEXT NOT NULL,
                description TEXT NOT NULL,
                cover_url TEXT,
                created_at INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS playlist_tracks (
                playlist_id TEXT NOT NULL,
                track_id TEXT NOT NULL,
                position INTEGER NOT NULL,
                payload TEXT NOT NULL,
                PRIMARY KEY (playlist_id, track_id),
                FOREIGN KEY (playlist_id) REFERENCES playlists(id) ON DELETE CASCADE
            );
            CREATE TABLE IF NOT EXISTS downloaded_tracks (
                id TEXT PRIMARY KEY,
                local_path TEXT NOT NULL,
                payload TEXT NOT NULL,
                downloaded_at INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS local_tracks (
                id TEXT PRIMARY KEY,
                local_path TEXT UNIQUE NOT NULL,
                payload TEXT NOT NULL,
                indexed_at INTEGER NOT NULL
            );
            CREATE TABLE IF NOT EXISTS cached_catalog (
                cache_key TEXT PRIMARY KEY,
                payload TEXT NOT NULL,
                updated_at INTEGER NOT NULL
            );
            """;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // -------------------------------------------------------------------------
    // Preferences
    // -------------------------------------------------------------------------

    public async Task<UserPreferences> LoadPreferencesAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT value FROM preferences WHERE key = 'user_preferences'";
        var raw = await cmd.ExecuteScalarAsync(ct) as string;
        if (string.IsNullOrWhiteSpace(raw)) return new UserPreferences();
        return JsonSerializer.Deserialize<UserPreferences>(raw, JsonOptions) ?? new UserPreferences();
    }

    public async Task SavePreferencesAsync(UserPreferences prefs, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO preferences (key, value) VALUES ('user_preferences', $value)
            ON CONFLICT(key) DO UPDATE SET value = excluded.value;
            """;
        cmd.Parameters.AddWithValue("$value", JsonSerializer.Serialize(prefs, JsonOptions));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // -------------------------------------------------------------------------
    // Liked Tracks & Play History
    // -------------------------------------------------------------------------

    public async Task<IReadOnlyList<TantifyTrack>> GetLikedTracksAsync(CancellationToken ct = default)
        => await ReadTrackTableAsync("SELECT payload FROM liked_tracks ORDER BY liked_at DESC", ct);

    public async Task SetTrackLikedAsync(TantifyTrack track, bool liked, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        if (liked)
        {
            cmd.CommandText = """
                INSERT INTO liked_tracks (id, payload, liked_at) VALUES ($id, $payload, $ts)
                ON CONFLICT(id) DO UPDATE SET payload = excluded.payload, liked_at = excluded.liked_at;
                """;
            cmd.Parameters.AddWithValue("$id", track.Id);
            cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(track, JsonOptions));
            cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        }
        else
        {
            cmd.CommandText = "DELETE FROM liked_tracks WHERE id = $id";
            cmd.Parameters.AddWithValue("$id", track.Id);
        }
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<TantifyTrack>> GetPlayHistoryAsync(int limit = 30, CancellationToken ct = default)
        => await ReadTrackTableAsync($"SELECT payload FROM play_history ORDER BY played_at DESC LIMIT {limit}", ct);

    public async Task RecordPlayAsync(TantifyTrack track, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO play_history (id, payload, played_at) VALUES ($id, $payload, $ts)
            ON CONFLICT(id) DO UPDATE SET payload = excluded.payload, played_at = excluded.played_at;
            """;
        cmd.Parameters.AddWithValue("$id", track.Id);
        cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(track, JsonOptions));
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // -------------------------------------------------------------------------
    // Playlists
    // -------------------------------------------------------------------------

    public async Task<IReadOnlyList<TantifyPlaylist>> GetPlaylistsAsync(CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT id, name, description, cover_url, created_at FROM playlists ORDER BY created_at DESC";

        var list = new List<TantifyPlaylist>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var id = reader.GetString(0);
            var tracks = await GetPlaylistTracksAsync(conn, id, ct);
            var cover = reader.IsDBNull(3) ? tracks.FirstOrDefault()?.ArtworkUrl : reader.GetString(3);
            list.Add(new TantifyPlaylist
            {
                Id = id,
                Name = reader.GetString(1),
                Description = reader.GetString(2),
                CoverUrl = cover,
                CreatedAt = DateTimeOffset.FromUnixTimeMilliseconds(reader.GetInt64(4)),
                Tracks = tracks
            });
        }
        return list;
    }

    private static async Task<IReadOnlyList<TantifyTrack>> GetPlaylistTracksAsync(
        SqliteConnection conn,
        string playlistId,
        CancellationToken ct)
    {
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT payload FROM playlist_tracks WHERE playlist_id = $pid ORDER BY position ASC";
        cmd.Parameters.AddWithValue("$pid", playlistId);

        var tracks = new List<TantifyTrack>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var t = JsonSerializer.Deserialize<TantifyTrack>(reader.GetString(0), JsonOptions);
            if (t is not null) tracks.Add(t);
        }
        return tracks;
    }

    public async Task UpsertPlaylistAsync(TantifyPlaylist playlist, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO playlists (id, name, description, cover_url, created_at)
            VALUES ($id, $name, $desc, $cover, $created)
            ON CONFLICT(id) DO UPDATE SET name = excluded.name, description = excluded.description, cover_url = excluded.cover_url;
            """;
        cmd.Parameters.AddWithValue("$id", playlist.Id);
        cmd.Parameters.AddWithValue("$name", playlist.Name);
        cmd.Parameters.AddWithValue("$desc", playlist.Description);
        cmd.Parameters.AddWithValue("$cover", (object?)playlist.CoverUrl ?? DBNull.Value);
        cmd.Parameters.AddWithValue("$created", playlist.CreatedAt.ToUnixTimeMilliseconds());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task DeletePlaylistAsync(string playlistId, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM playlists WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", playlistId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task AddTrackToPlaylistAsync(string playlistId, TantifyTrack track, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        using var countCmd = conn.CreateCommand();
        countCmd.CommandText = "SELECT COUNT(*) FROM playlist_tracks WHERE playlist_id = $pid";
        countCmd.Parameters.AddWithValue("$pid", playlistId);
        var pos = Convert.ToInt32(await countCmd.ExecuteScalarAsync(ct));

        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO playlist_tracks (playlist_id, track_id, position, payload)
            VALUES ($pid, $tid, $pos, $payload)
            ON CONFLICT(playlist_id, track_id) DO UPDATE SET payload = excluded.payload;
            """;
        cmd.Parameters.AddWithValue("$pid", playlistId);
        cmd.Parameters.AddWithValue("$tid", track.Id);
        cmd.Parameters.AddWithValue("$pos", pos);
        cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(track, JsonOptions));
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task RemoveTrackFromPlaylistAsync(string playlistId, string trackId, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM playlist_tracks WHERE playlist_id = $pid AND track_id = $tid";
        cmd.Parameters.AddWithValue("$pid", playlistId);
        cmd.Parameters.AddWithValue("$tid", trackId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    // -------------------------------------------------------------------------
    // Downloads & Local Library
    // -------------------------------------------------------------------------

    public async Task<IReadOnlyList<TantifyTrack>> GetDownloadedTracksAsync(CancellationToken ct = default)
    {
        var tracks = await ReadTrackTableAsync("SELECT payload FROM downloaded_tracks ORDER BY downloaded_at DESC", ct);
        return tracks.Where(t => !string.IsNullOrWhiteSpace(t.LocalPath) &&
                (t.LocalPath.StartsWith("content://", StringComparison.OrdinalIgnoreCase) || File.Exists(t.LocalPath)))
            .Select(t => t with { SourceKind = TrackSourceKind.Downloaded })
            .ToList();
    }

    public async Task SaveDownloadedTrackAsync(TantifyTrack track, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(track.LocalPath)) return;
        await using var conn = await OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO downloaded_tracks (id, local_path, payload, downloaded_at)
            VALUES ($id, $path, $payload, $ts)
            ON CONFLICT(id) DO UPDATE SET local_path = excluded.local_path, payload = excluded.payload, downloaded_at = excluded.downloaded_at;
            """;
        cmd.Parameters.AddWithValue("$id", track.Id);
        cmd.Parameters.AddWithValue("$path", track.LocalPath);
        cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(track, JsonOptions));
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task RemoveDownloadedTrackAsync(string trackId, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "DELETE FROM downloaded_tracks WHERE id = $id";
        cmd.Parameters.AddWithValue("$id", trackId);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<IReadOnlyList<TantifyTrack>> GetLocalTracksAsync(CancellationToken ct = default)
        => await ReadTrackTableAsync("SELECT payload FROM local_tracks ORDER BY indexed_at DESC", ct);

    public async Task ReplaceLocalTracksAsync(IReadOnlyList<TantifyTrack> tracks, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);

        using (var del = conn.CreateCommand())
        {
            del.Transaction = (SqliteTransaction)tx;
            del.CommandText = "DELETE FROM local_tracks";
            await del.ExecuteNonQueryAsync(ct);
        }

        var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        foreach (var track in tracks)
        {
            if (string.IsNullOrWhiteSpace(track.LocalPath)) continue;
            using var cmd = conn.CreateCommand();
            cmd.Transaction = (SqliteTransaction)tx;
            cmd.CommandText = """
                INSERT INTO local_tracks (id, local_path, payload, indexed_at)
                VALUES ($id, $path, $payload, $ts)
                ON CONFLICT(local_path) DO UPDATE SET id = excluded.id, payload = excluded.payload, indexed_at = excluded.indexed_at;
                """;
            cmd.Parameters.AddWithValue("$id", track.Id);
            cmd.Parameters.AddWithValue("$path", track.LocalPath);
            cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(track, JsonOptions));
            cmd.Parameters.AddWithValue("$ts", now);
            await cmd.ExecuteNonQueryAsync(ct);
        }

        await tx.CommitAsync(ct);
    }

    private async Task<IReadOnlyList<TantifyTrack>> ReadTrackTableAsync(string sql, CancellationToken ct)
    {
        await using var conn = await OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;

        var tracks = new List<TantifyTrack>();
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var t = JsonSerializer.Deserialize<TantifyTrack>(reader.GetString(0), JsonOptions);
            if (t is not null) tracks.Add(t);
        }
        return tracks;
    }

    public async Task<IReadOnlyList<CatalogSection>?> GetCachedCatalogAsync(string cacheKey, CancellationToken ct = default)
    {
        await using var conn = await OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT payload FROM cached_catalog WHERE cache_key = $key";
        cmd.Parameters.AddWithValue("$key", cacheKey);
        var result = await cmd.ExecuteScalarAsync(ct);
        if (result is string json && !string.IsNullOrWhiteSpace(json))
        {
            try
            {
                return JsonSerializer.Deserialize<List<CatalogSection>>(json, JsonOptions);
            }
            catch { }
        }
        return null;
    }

    public async Task SaveCachedCatalogAsync(string cacheKey, IReadOnlyList<CatalogSection> sections, CancellationToken ct = default)
    {
        if (sections.Count == 0) return;
        await using var conn = await OpenAsync(ct);
        using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO cached_catalog (cache_key, payload, updated_at)
            VALUES ($key, $payload, $ts)
            ON CONFLICT(cache_key) DO UPDATE SET payload = excluded.payload, updated_at = excluded.updated_at;
            """;
        cmd.Parameters.AddWithValue("$key", cacheKey);
        cmd.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(sections, JsonOptions));
        cmd.Parameters.AddWithValue("$ts", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds());
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
