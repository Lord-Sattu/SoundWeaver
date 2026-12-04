using System.Collections.Concurrent;
using Tantify.Core.Models;
using YoutubeExplode;
using YoutubeExplode.Videos.Streams;

namespace Tantify.Core.Services.Plugins;

/// <summary>
/// Spotube-style YouTube audio source plugin powered by YoutubeExplode.
/// Matches catalog track metadata to YouTube videos by title/artist/duration
/// and resolves audio-only progressive streams.
/// </summary>
public sealed class YouTubeAudioPlugin : IAudioSourcePlugin
{
    private readonly YoutubeClient _youtube;
    private readonly ConcurrentDictionary<string, (IReadOnlyList<AudioStreamOption> Options, DateTimeOffset ExpiresAt)> _streamCache = new();

    public YouTubeAudioPlugin(YoutubeClient? youtubeClient = null)
    {
        _youtube = youtubeClient ?? new YoutubeClient();
    }

    public string Id => "youtube-explode";
    public string Name => "YouTube Direct (YoutubeExplode)";
    public string Description => "Resolves high-bitrate Opus/M4A audio-only streams directly via YoutubeExplode.";
    public string Version => "1.0.0";

    public async Task<IReadOnlyList<AudioMatchCandidate>> MatchTrackAsync(
        TantifyTrack track,
        CancellationToken cancellationToken = default)
    {
        if (track.Id.StartsWith("yt_"))
        {
            var vidId = track.Id[3..];
            return [new AudioMatchCandidate(vidId, track.Title, track.ArtistDisplay, track.Duration, Id, 1.0, track.ArtworkUrl)];
        }

        var query = track.SearchQuery;
        if (string.IsNullOrWhiteSpace(query)) return [];

        var candidates = new List<AudioMatchCandidate>();
        await foreach (var video in _youtube.Search.GetVideosAsync(query, cancellationToken))
        {
            var duration = video.Duration ?? TimeSpan.Zero;
            var score = ScoreCandidate(track, video.Title, video.Author.ChannelTitle, duration);
            candidates.Add(new AudioMatchCandidate(
                video.Id.Value,
                video.Title,
                video.Author.ChannelTitle,
                duration,
                Id,
                score,
                video.Thumbnails.OrderByDescending(t => t.Resolution.Area).FirstOrDefault()?.Url));

            if (candidates.Count >= 4 || (candidates.Count >= 2 && candidates[0].ConfidenceScore >= 60)) break;
        }

        return candidates.OrderByDescending(c => c.ConfidenceScore).ToList();
    }

    public async Task<IReadOnlyList<TantifyTrack>> SearchTracksAsync(
        string query,
        int limit = 10,
        CancellationToken cancellationToken = default)
    {
        var list = new List<TantifyTrack>();
        try
        {
            await foreach (var video in _youtube.Search.GetVideosAsync(query, cancellationToken))
            {
                var artwork = video.Thumbnails.OrderByDescending(t => t.Resolution.Area).FirstOrDefault()?.Url;
                var artistName = video.Author.ChannelTitle;
                list.Add(new TantifyTrack
                {
                    Id = $"yt_{video.Id.Value}",
                    Title = video.Title,
                    Artists = [new ArtistSummary($"yt-ar-{artistName.GetHashCode()}", artistName)],
                    Duration = video.Duration ?? TimeSpan.Zero,
                    ArtworkUrl = artwork,
                    SourceKind = TrackSourceKind.Online,
                    MetadataPluginId = Id
                });
                if (list.Count >= limit) break;
            }
        }
        catch { }
        return list;
    }

    public async Task<IReadOnlyList<AudioStreamOption>> ResolveStreamsAsync(
        AudioMatchCandidate candidate,
        AudioQuality preferredQuality = AudioQuality.High,
        CancellationToken cancellationToken = default)
    {
        var cacheKey = candidate.SourceId;
        if (_streamCache.TryGetValue(cacheKey, out var cached) && cached.ExpiresAt > DateTimeOffset.UtcNow)
        {
            return SortByPreferredQuality(cached.Options.ToList(), preferredQuality);
        }

        var manifest = await _youtube.Videos.Streams.GetManifestAsync(candidate.SourceId, cancellationToken);
        var audioStreams = manifest.GetAudioOnlyStreams().ToList();
        if (audioStreams.Count == 0) return [];

        var options = audioStreams.Select(s =>
        {
            var codec = s.AudioCodec.Split('.').FirstOrDefault()?.ToLowerInvariant() ?? "aac";
            return new AudioStreamOption
            {
                Url = s.Url,
                Codec = string.IsNullOrEmpty(codec) ? "aac" : codec,
                Container = s.Container.Name,
                BitrateKbps = (int)Math.Round(s.Bitrate.KiloBitsPerSecond),
                PluginId = Id,
                ExpiresAt = DateTimeOffset.UtcNow.AddHours(4)
            };
        }).ToList();

        _streamCache[cacheKey] = (options, DateTimeOffset.UtcNow.AddHours(2));
        return SortByPreferredQuality(options, preferredQuality);
    }

    public async Task DownloadStreamAsync(
        string videoId,
        string destinationFilePath,
        AudioQuality preferredQuality,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default)
    {
        var manifest = await _youtube.Videos.Streams.GetManifestAsync(videoId, cancellationToken);
        var audioStreams = manifest.GetAudioOnlyStreams()
            .OrderByDescending(s => string.Equals(s.Container.Name, "mp4", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
            .ThenByDescending(s => s.Bitrate.BitsPerSecond)
            .ToList();

        if (audioStreams.Count == 0)
            throw new InvalidOperationException($"No audio-only stream available for {videoId}");

        // Prefer MP4/AAC streams for universal Android MediaPlayer & MediaStore compatibility
        var mp4Streams = audioStreams
            .Where(s => string.Equals(s.Container.Name, "mp4", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var pool = mp4Streams.Count > 0 ? mp4Streams : audioStreams;

        var chosen = preferredQuality switch
        {
            AudioQuality.Low => pool[^1],
            AudioQuality.Standard => pool[pool.Count / 2],
            _ => pool[0]
        };

        await _youtube.Videos.Streams.DownloadAsync(chosen, destinationFilePath, progress, cancellationToken);
    }

    private static List<AudioStreamOption> SortByPreferredQuality(
        List<AudioStreamOption> options,
        AudioQuality quality)
    {
        if (OperatingSystem.IsAndroid())
        {
            // Android native MediaPlayer buffers standard 96-160 kbps MP4/M4A (AAC) significantly faster
            // than ultra-high DRC/WebM streams while keeping all formats available as fallbacks.
            return quality is AudioQuality.High or AudioQuality.Lossless
                ? options
                    .OrderByDescending(o => string.Equals(o.Container, "mp4", StringComparison.OrdinalIgnoreCase) && o.BitrateKbps is >= 96 and <= 165 ? 2
                        : string.Equals(o.Container, "mp4", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                    .ThenBy(o => o.BitrateKbps >= 96 ? Math.Abs(o.BitrateKbps - 128) : 999 - o.BitrateKbps)
                    .ToList()
                : options
                    .OrderByDescending(o => string.Equals(o.Container, "mp4", StringComparison.OrdinalIgnoreCase) ? 1 : 0)
                    .ThenBy(o => Math.Abs(o.BitrateKbps - (int)quality))
                    .ToList();
        }

        return quality is AudioQuality.High or AudioQuality.Lossless
            ? options.OrderByDescending(o => o.BitrateKbps).ToList()
            : options.OrderBy(o => Math.Abs(o.BitrateKbps - (int)quality)).ToList();
    }

    internal static double ScoreCandidate(
        TantifyTrack track,
        string candidateTitle,
        string candidateAuthor,
        TimeSpan candidateDuration)
    {
        double score = 0;
        var lowerTitle = candidateTitle.ToLowerInvariant();
        var lowerAuthor = candidateAuthor.ToLowerInvariant();
        var targetTitle = track.Title.ToLowerInvariant();

        if (lowerTitle.Contains(targetTitle, StringComparison.Ordinal)) score += 45;
        foreach (var artist in track.Artists)
        {
            var name = artist.Name.ToLowerInvariant();
            if (lowerAuthor.Contains(name, StringComparison.Ordinal) ||
                lowerTitle.Contains(name, StringComparison.Ordinal))
            {
                score += 25;
                break;
            }
        }

        if (lowerTitle.Contains("official audio", StringComparison.Ordinal) ||
            lowerTitle.Contains("topic", StringComparison.Ordinal) ||
            lowerAuthor.Contains("topic", StringComparison.Ordinal))
            score += 15;

        if (lowerTitle.Contains("cover", StringComparison.Ordinal) ||
            lowerTitle.Contains("karaoke", StringComparison.Ordinal) ||
            lowerTitle.Contains("live", StringComparison.Ordinal) ||
            lowerTitle.Contains("slowed", StringComparison.Ordinal) ||
            lowerTitle.Contains("remix", StringComparison.Ordinal))
            score -= 20;

        if (track.Duration > TimeSpan.Zero && candidateDuration > TimeSpan.Zero)
        {
            var delta = Math.Abs((track.Duration - candidateDuration).TotalSeconds);
            if (delta <= 3) score += 20;
            else if (delta <= 10) score += 10;
            else score -= Math.Clamp(delta / 5.0, 0, 35);
        }

        return score;
    }
}
