using System.Text.Json;
using Tantify.Core.Models;

namespace Tantify.Core.Services.Plugins;

/// <summary>
/// Privacy-friendly Piped API audio source plugin with user-configurable instance URL.
/// </summary>
public sealed class PipedAudioPlugin : IAudioSourcePlugin
{
    private readonly HttpClient _http;
    private string _instanceUrl;

    public PipedAudioPlugin(string instanceUrl = "https://pipedapi.adminforge.de", HttpClient? httpClient = null)
    {
        _instanceUrl = instanceUrl.TrimEnd('/');
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
    }

    public string Id => "piped-api";
    public string Name => "Piped Audio Instance";
    public string Description => "Privacy-friendly proxy audio resolution using a configurable Piped API node.";
    public string Version => "1.0.0";
    public string InstanceUrl => _instanceUrl;

    public void UpdateInstanceUrl(string url)
    {
        if (!string.IsNullOrWhiteSpace(url))
            _instanceUrl = url.Trim().TrimEnd('/');
    }

    public async Task<IReadOnlyList<AudioMatchCandidate>> MatchTrackAsync(
        TantifyTrack track,
        CancellationToken cancellationToken = default)
    {
        var query = track.SearchQuery;
        if (string.IsNullOrWhiteSpace(query)) return [];

        using var resp = await _http.GetAsync(
            $"{_instanceUrl}/search?q={Uri.EscapeDataString(query)}&filter=music_songs",
            cancellationToken);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (!doc.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<AudioMatchCandidate>();
        foreach (var item in items.EnumerateArray().Take(8))
        {
            var rawUrl = item.TryGetProperty("url", out var uEl) ? uEl.GetString() ?? "" : "";
            var videoId = rawUrl.Replace("/watch?v=", "", StringComparison.Ordinal);
            if (string.IsNullOrWhiteSpace(videoId)) continue;

            var title = item.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "" : "";
            var uploader = item.TryGetProperty("uploaderName", out var aEl) ? aEl.GetString() ?? "" : "";
            var durSec = item.TryGetProperty("duration", out var dEl) && dEl.TryGetInt32(out var d) ? d : 0;
            var thumb = item.TryGetProperty("thumbnail", out var thEl) ? thEl.GetString() : null;

            var score = YouTubeAudioPlugin.ScoreCandidate(track, title, uploader, TimeSpan.FromSeconds(durSec));
            list.Add(new AudioMatchCandidate(videoId, title, uploader, TimeSpan.FromSeconds(durSec), Id, score, thumb));
        }

        return list.OrderByDescending(c => c.ConfidenceScore).ToList();
    }

    public async Task<IReadOnlyList<AudioStreamOption>> ResolveStreamsAsync(
        AudioMatchCandidate candidate,
        AudioQuality preferredQuality = AudioQuality.High,
        CancellationToken cancellationToken = default)
    {
        using var resp = await _http.GetAsync($"{_instanceUrl}/streams/{candidate.SourceId}", cancellationToken);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (!doc.RootElement.TryGetProperty("audioStreams", out var streamsEl) ||
            streamsEl.ValueKind != JsonValueKind.Array)
            return [];

        var options = new List<AudioStreamOption>();
        foreach (var s in streamsEl.EnumerateArray())
        {
            var url = s.TryGetProperty("url", out var uEl) ? uEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(url)) continue;

            var bitrate = s.TryGetProperty("bitrate", out var bEl) && bEl.TryGetInt32(out var b) ? b / 1000 : 128;
            var mime = (s.TryGetProperty("mimeType", out var mEl) ? mEl.GetString() ?? "audio/mp4" : "audio/mp4").ToLowerInvariant();
            var container = mime.Contains("webm", StringComparison.Ordinal) ? "webm" : "m4a";
            var codec = (s.TryGetProperty("codec", out var cEl) ? cEl.GetString() : null)?.Split('.').FirstOrDefault()
                        ?? (container == "webm" ? "opus" : "aac");

            options.Add(new AudioStreamOption
            {
                Url = url,
                Codec = codec,
                Container = container,
                BitrateKbps = bitrate,
                PluginId = Id,
                ExpiresAt = DateTimeOffset.UtcNow.AddHours(4)
            });
        }

        return preferredQuality is AudioQuality.High or AudioQuality.Lossless
            ? options.OrderByDescending(o => o.BitrateKbps).ToList()
            : options.OrderBy(o => Math.Abs(o.BitrateKbps - (int)preferredQuality)).ToList();
    }
}
