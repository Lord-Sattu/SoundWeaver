using System.Collections.Concurrent;
using Tantify.Core.Models;
using Tantify.Core.Services.Plugins;
using Tantify.Core.Utilities;

namespace Tantify.Core.Services.DownloadManager;

/// <summary>
/// Concurrent audio download manager supporting direct YoutubeExplode streams
/// and HTTP progressive streams for Piped/custom audio plugins.
/// </summary>
public sealed class DownloadManagerService
{
    private readonly PluginRegistry _registry;
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _activeTokens = new();

    public DownloadManagerService(PluginRegistry registry, HttpClient? httpClient = null)
    {
        _registry = registry;
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
    }

    public string ResolveDownloadDirectory(string? customDirectory)
    {
        if (!string.IsNullOrWhiteSpace(customDirectory))
        {
            Directory.CreateDirectory(customDirectory);
            return customDirectory;
        }

        string baseDir;
        if (OperatingSystem.IsAndroid())
        {
            var extPublic = "/storage/emulated/0/Music/SoundWeaver";
            baseDir = Directory.Exists("/storage/emulated/0/Music")
                ? extPublic
                : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Personal), "SoundWeaverDownloads");
        }
        else
        {
            var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            if (string.IsNullOrWhiteSpace(music))
                music = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            baseDir = Path.Combine(music, "SoundWeaver");
        }

        try { Directory.CreateDirectory(baseDir); } catch { }
        return baseDir;
    }

    public async Task<TantifyTrack> DownloadTrackAsync(
        DownloadTask task,
        string activeAudioPluginId,
        AudioQuality quality,
        string? customDirectory,
        Action<DownloadTask> onProgress,
        Func<string, TantifyTrack, string, Task<string?>>? saveToSharedFolder = null)
    {
        using var cts = new CancellationTokenSource();
        _activeTokens[task.Id] = cts;
        var ct = cts.Token;

        try
        {
            onProgress(task with { Status = DownloadStatus.Resolving });

            var sourced = await _registry.ResolveTrackAsync(
                task.Track,
                activeAudioPluginId,
                quality,
                preferOffline: false,
                cancellationToken: ct);

            ct.ThrowIfCancellationRequested();

            var rawExt = string.IsNullOrWhiteSpace(sourced.SelectedSource.Container)
                ? "m4a"
                : sourced.SelectedSource.Container.TrimStart('.').ToLowerInvariant();
            // Android MediaStore.Audio rejects ".mp4" (expects ".m4a") and ".webm" (map audio/opus to ".opus" or ".m4a" when chosen)
            var ext = rawExt switch
            {
                "mp4" => "m4a",
                "webm" => "opus",
                _ => rawExt
            };
            var fileName = $"{Formatters.SanitizeFilename(task.Track.ArtistDisplay)} - {Formatters.SanitizeFilename(task.Track.Title)}.{ext}";

            // Download first into private staging temp file, then move/export cleanly to shared folder
            var tempDir = OperatingSystem.IsAndroid() && string.IsNullOrWhiteSpace(customDirectory)
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Personal), ".dl_stage")
                : ResolveDownloadDirectory(customDirectory);
            Directory.CreateDirectory(tempDir);
            var tempPath = Path.Combine(tempDir, $"{Guid.NewGuid():N}_{fileName}.part");

            onProgress(task with { Status = DownloadStatus.Downloading, Progress = 0.02 });

            var plugin = _registry.GetAudioPlugin(sourced.SelectedSource.PluginId);
            var videoId = sourced.MatchedCandidate?.SourceId;

            if (plugin is YouTubeAudioPlugin ytPlugin && !string.IsNullOrWhiteSpace(videoId))
            {
                ext = "m4a";
                fileName = $"{Formatters.SanitizeFilename(task.Track.ArtistDisplay)} - {Formatters.SanitizeFilename(task.Track.Title)}.{ext}";
                var progress = new Progress<double>(p =>
                {
                    onProgress(task with
                    {
                        Status = DownloadStatus.Downloading,
                        Progress = Math.Clamp(p, 0.02, 0.99)
                    });
                });
                await ytPlugin.DownloadStreamAsync(videoId, tempPath, quality, progress, ct);
            }
            else
            {
                using var resp = await _http.GetAsync(sourced.PlayableUri, HttpCompletionOption.ResponseHeadersRead, ct);
                resp.EnsureSuccessStatusCode();
                var totalBytes = resp.Content.Headers.ContentLength ?? 0;

                await using var netStream = await resp.Content.ReadAsStreamAsync(ct);
                await using var fileStream = File.Create(tempPath);
                var buffer = new byte[81920];
                long received = 0;
                int read;
                while ((read = await netStream.ReadAsync(buffer, ct)) > 0)
                {
                    await fileStream.WriteAsync(buffer.AsMemory(0, read), ct);
                    received += read;
                    var pct = totalBytes > 0 ? Math.Clamp((double)received / totalBytes, 0.02, 0.99) : 0.35;
                    onProgress(task with
                    {
                        Status = DownloadStatus.Downloading,
                        Progress = pct,
                        BytesReceived = received,
                        TotalBytes = totalBytes
                    });
                }
            }

            string finalLocation;
            if (OperatingSystem.IsAndroid() && string.IsNullOrWhiteSpace(customDirectory) && saveToSharedFolder is not null)
            {
                var exported = await saveToSharedFolder(tempPath, task.Track, ext);
                if (!string.IsNullOrWhiteSpace(exported))
                {
                    try { if (File.Exists(tempPath)) File.Delete(tempPath); } catch { }
                    finalLocation = exported;
                }
                else
                {
                    // Fallback ONLY to app-private writable directory (never direct POSIX write to /storage/emulated/0 on Android 11+)
                    var privateDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Personal), "SoundWeaverDownloads");
                    Directory.CreateDirectory(privateDir);
                    finalLocation = Path.Combine(privateDir, fileName);
                    if (File.Exists(finalLocation)) File.Delete(finalLocation);
                    File.Move(tempPath, finalLocation);
                }
            }
            else
            {
                var destDir = ResolveDownloadDirectory(customDirectory);
                finalLocation = Path.Combine(destDir, fileName);
                if (File.Exists(finalLocation)) File.Delete(finalLocation);
                File.Move(tempPath, finalLocation);
            }

            var completedTrack = task.Track with
            {
                LocalPath = finalLocation,
                SourceKind = TrackSourceKind.Downloaded,
                ExternalAudioId = videoId
            };

            onProgress(task with
            {
                Track = completedTrack,
                Status = DownloadStatus.Completed,
                Progress = 1.0,
                OutputPath = finalLocation
            });

            return completedTrack;
        }
        finally
        {
            _activeTokens.TryRemove(task.Id, out _);
        }
    }

    public void Cancel(string taskId)
    {
        if (_activeTokens.TryGetValue(taskId, out var cts))
        {
            cts.Cancel();
        }
    }
}
