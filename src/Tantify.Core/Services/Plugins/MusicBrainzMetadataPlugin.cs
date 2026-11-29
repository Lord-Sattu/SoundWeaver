using System.Text.Json;
using Tantify.Core.Models;

namespace Tantify.Core.Services.Plugins;

/// <summary>
/// Open MusicBrainz + Cover Art Archive metadata catalog plugin (keyless, open-source).
/// </summary>
public sealed class MusicBrainzMetadataPlugin : IMetadataPlugin
{
    private readonly HttpClient _http;

    public MusicBrainzMetadataPlugin(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        if (!_http.DefaultRequestHeaders.UserAgent.Any())
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("Tantify/1.0.0 (https://github.com/tantify/tantify)");
    }

    public string Id => "musicbrainz";
    public string Name => "MusicBrainz Open Catalog";
    public string Description => "Community-maintained MusicBrainz recording database with Cover Art Archive covers.";
    public string Version => "1.0.0";

    public async Task<IReadOnlyList<CatalogSection>> GetHomeSectionsAsync(
        string countryCode = "in",
        CancellationToken cancellationToken = default)
    {
        var sections = new List<CatalogSection>();
        foreach (var (id, title, sub, q) in new[]
        {
            ("mb-electronic", "Open Electronic Discovery", "Curated via MusicBrainz tags", "tag:electronic"),
            ("mb-rock", "Classic & Indie Rock", "Community-tagged recordings", "tag:rock"),
            ("mb-jazz", "Jazz & Instrumental", "Acoustic & fusion recordings", "tag:jazz")
        })
        {
            try
            {
                var res = await SearchAsync(q, 12, cancellationToken);
                if (res.Tracks.Count > 0)
                    sections.Add(new CatalogSection(id, title, res.Tracks, sub));
            }
            catch { }
        }
        return sections;
    }

    public async Task<SearchResults> SearchAsync(string query, int limit = 25, CancellationToken cancellationToken = default)
    {
        var trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed)) return SearchResults.Empty();

        using var resp = await _http.GetAsync(
            $"https://musicbrainz.org/ws/2/recording?query={Uri.EscapeDataString(trimmed)}&limit={limit}&fmt=json",
            cancellationToken);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        var tracks = new List<TantifyTrack>();
        if (doc.RootElement.TryGetProperty("recordings", out var recs) && recs.ValueKind == JsonValueKind.Array)
        {
            foreach (var rec in recs.EnumerateArray())
            {
                var id = rec.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                var title = rec.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "Unknown" : "Unknown";
                var ms = rec.TryGetProperty("length", out var lEl) && lEl.TryGetInt64(out var m) ? m : 0;

                var artistName = "Unknown Artist";
                if (rec.TryGetProperty("artist-credit", out var credits) &&
                    credits.ValueKind == JsonValueKind.Array &&
                    credits.GetArrayLength() > 0)
                {
                    artistName = credits[0].TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "Unknown Artist" : "Unknown Artist";
                }

                string? coverUrl = null;
                AlbumSummary? album = null;
                if (rec.TryGetProperty("releases", out var rels) &&
                    rels.ValueKind == JsonValueKind.Array &&
                    rels.GetArrayLength() > 0)
                {
                    var rel = rels[0];
                    var relId = rel.TryGetProperty("id", out var rId) ? rId.GetString() : null;
                    var relTitle = rel.TryGetProperty("title", out var rT) ? rT.GetString() ?? "Single" : "Single";
                    if (!string.IsNullOrEmpty(relId))
                    {
                        coverUrl = $"https://coverartarchive.org/release/{relId}/front-250";
                        album = new AlbumSummary($"mb-rel-{relId}", relTitle, artistName, coverUrl);
                    }
                }

                tracks.Add(new TantifyTrack
                {
                    Id = $"mb-{id}",
                    Title = title,
                    Artists = [new ArtistSummary($"mb-ar-{artistName.GetHashCode()}", artistName)],
                    Duration = TimeSpan.FromMilliseconds(ms),
                    Album = album,
                    ArtworkUrl = coverUrl,
                    MetadataPluginId = Id
                });
            }
        }
        return new SearchResults(trimmed, tracks, [], []);
    }

    public async Task<IReadOnlyList<TantifyTrack>> GetAlbumTracksAsync(AlbumSummary album, CancellationToken cancellationToken = default)
        => (await SearchAsync(album.Title, 20, cancellationToken)).Tracks;

    public async Task<IReadOnlyList<TantifyTrack>> GetArtistTopTracksAsync(ArtistSummary artist, CancellationToken cancellationToken = default)
        => (await SearchAsync($"artist:\"{artist.Name}\"", 20, cancellationToken)).Tracks;
}
