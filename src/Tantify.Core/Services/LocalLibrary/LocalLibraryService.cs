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
    {
        return Task.Run<IReadOnlyList<TantifyTrack>>(() =>
        {
            var targets = folders.Count > 0 ? folders : ResolveDefaultFolders();
            var tracks = new List<TantifyTrack>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var folder in targets)
            {
                if (!Directory.Exists(folder)) continue;
                try
                {
                    var options = new EnumerationOptions
                    {
                        RecurseSubdirectories = true,
                        IgnoreInaccessible = true,
                        ReturnSpecialDirectories = false
                    };
                    foreach (var filePath in Directory.EnumerateFiles(folder, "*.*", options))
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var ext = Path.GetExtension(filePath);
                        if (!SupportedExtensions.Contains(ext)) continue;
                        if (!seen.Add(filePath)) continue;

                        tracks.Add(ReadTrackMetadata(filePath));
                    }
                }
                catch (OperationCanceledException) { throw; }
                catch { /* Skip restricted system subdirectories */ }
            }

            return tracks.OrderBy(t => t.Title, StringComparer.OrdinalIgnoreCase).ToList();
        }, cancellationToken);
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
