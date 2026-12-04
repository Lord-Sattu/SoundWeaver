using Tantify.Core.Models;

namespace Tantify.Core.Services.LocalLibrary;

/// <summary>
/// Cross-platform local audio scanner & tag reader using TagLibSharp.
/// </summary>
public sealed class LocalLibraryService
{
    public static readonly IReadOnlySet<string> SupportedExtensions =
        new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".mp3", ".flac", ".m4a", ".aac", ".ogg", ".opus", ".wav", ".wma"
        };

    public IReadOnlyList<string> ResolveDefaultFolders()
    {
        var list = new List<string>();
        var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
        if (!string.IsNullOrWhiteSpace(music) && Directory.Exists(music))
            list.Add(music);

        if (OperatingSystem.IsAndroid())
        {
            foreach (var dir in new[] { "/storage/emulated/0/Music", "/storage/emulated/0/Download" })
            {
                if (Directory.Exists(dir) && !list.Contains(dir, StringComparer.OrdinalIgnoreCase))
                    list.Add(dir);
            }
        }
        return list;
    }

    public Task<IReadOnlyList<TantifyTrack>> ScanFoldersAsync(
        IReadOnlyList<string> folders,
        CancellationToken cancellationToken = default)
        => ScanFoldersAsync(folders, minDurationSeconds: 0, minSizeKb: 20, cancellationToken);

    public Task<IReadOnlyList<TantifyTrack>> ScanFoldersAsync(
        IReadOnlyList<string> folders,
        int minDurationSeconds,
        int minSizeKb,
        CancellationToken cancellationToken = default)
    {
        return Task.Run<IReadOnlyList<TantifyTrack>>(() =>
        {
            // Strictly scan ONLY the user-specified folders (never scan the entire device unprompted).
            if (folders.Count == 0)
            {
                return Array.Empty<TantifyTrack>();
            }

            var minBytes = Math.Max(0L, (long)minSizeKb * 1024L);
            var minDuration = Math.Max(0, minDurationSeconds);
            var tracks = new List<TantifyTrack>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var folder in folders)
            {
                if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder)) continue;
                ScanDirectoryRecursive(folder, minDuration, minBytes, tracks, seen, cancellationToken);
            }

            return tracks.OrderBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ToList();
        }, cancellationToken);
    }

    private static void ScanDirectoryRecursive(
        string directory,
        int minDurationSeconds,
        long minBytes,
        List<TantifyTrack> tracks,
        HashSet<string> seen,
        CancellationToken cancellationToken)
    {
        try
        {
            foreach (var filePath in Directory.EnumerateFiles(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var ext = Path.GetExtension(filePath);
                if (!SupportedExtensions.Contains(ext)) continue;

                try
                {
                    var fi = new FileInfo(filePath);
                    if (!fi.Exists || fi.Length < Math.Max(1024L, minBytes)) continue;
                }
                catch { continue; }

                if (!seen.Add(filePath)) continue;
                var track = ReadTrackMetadata(filePath);
                if (minDurationSeconds > 0 && track.Duration.TotalSeconds < minDurationSeconds)
                    continue;

                tracks.Add(track);
            }

            foreach (var subDir in Directory.EnumerateDirectories(directory))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var name = Path.GetFileName(subDir);
                if (string.IsNullOrEmpty(name)) continue;
                // Skip hidden, cache, and Android system directories
                if (name.StartsWith('.') ||
                    string.Equals(name, "Android", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "cache", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(name, "thumbnails", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                ScanDirectoryRecursive(subDir, minDurationSeconds, minBytes, tracks, seen, cancellationToken);
            }
        }
        catch (OperationCanceledException) { throw; }
        catch { /* Skip restricted system subdirectories */ }
    }

    private static TantifyTrack ReadTrackMetadata(string filePath)
    {
        var fallbackTitle = Path.GetFileNameWithoutExtension(filePath);
        var stableId = $"local-{Math.Abs(filePath.GetHashCode(StringComparison.OrdinalIgnoreCase))}";

        try
        {
            using var tagFile = TagLib.File.Create(filePath);
            var tag = tagFile.Tag;
            var title = !string.IsNullOrWhiteSpace(tag.Title) ? tag.Title.Trim() : fallbackTitle;
            var artist = tag.FirstPerformer;
            if (string.IsNullOrWhiteSpace(artist)) artist = tag.FirstAlbumArtist;
            if (string.IsNullOrWhiteSpace(artist)) artist = "Local Artist";
            var album = !string.IsNullOrWhiteSpace(tag.Album) ? tag.Album.Trim() : "Local Files";

            return new TantifyTrack
            {
                Id = stableId,
                Title = title,
                Artists = [new ArtistSummary($"local-artist-{Math.Abs(artist.GetHashCode())}", artist.Trim())],
                Duration = tagFile.Properties?.Duration ?? TimeSpan.Zero,
                Album = new AlbumSummary($"local-album-{Math.Abs(album.GetHashCode())}", album, artist.Trim()),
                LocalPath = filePath,
                SourceKind = TrackSourceKind.Local,
                MetadataPluginId = "local-scanner"
            };
        }
        catch
        {
            return new TantifyTrack
            {
                Id = stableId,
                Title = fallbackTitle,
                Artists = [new ArtistSummary("local-artist-unknown", "Local Artist")],
                Duration = TimeSpan.Zero,
                LocalPath = filePath,
                SourceKind = TrackSourceKind.Local,
                MetadataPluginId = "local-scanner"
            };
        }
    }

    public Task<byte[]?> ReadEmbeddedArtworkAsync(string filePath)
    {
        return Task.Run(() =>
        {
            try
            {
                if (!File.Exists(filePath)) return null;
                using var tagFile = TagLib.File.Create(filePath);
                var pic = tagFile.Tag.Pictures.FirstOrDefault();
                return pic?.Data.Data;
            }
            catch
            {
                return null;
            }
        });
    }
}
