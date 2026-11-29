using System.Text.Json;
using Tantify.Core.Models;

namespace Tantify.Core.Services.Plugins;

/// <summary>
/// Invidious API audio source plugin with user-configurable instance URL.
/// Queries /api/v1/search and /api/v1/videos/{id} adaptiveFormats.
/// </summary>
public sealed class InvidiousAudioPlugin : IAudioSourcePlugin
{
    private readonly HttpClient _http;
    private string _instanceUrl;

    public InvidiousAudioPlugin(string instanceUrl = "https://inv.nadeko.net", HttpClient? httpClient = null)
    {
        _instanceUrl = instanceUrl.TrimEnd('/');
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
    }

    public string Id => "invidious-api";
    public string Name => "Invidious Open Node";
    public string Description => "Resolves adaptive Opus/M4A audio streams from a configurable Invidious instance.";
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
            $"{_instanceUrl}/api/v1/search?q={Uri.EscapeDataString(query)}&type=video",
            cancellationToken);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (doc.RootElement.ValueKind != JsonValueKind.Array) return [];

        var list = new List<AudioMatchCandidate>();
        foreach (var item in doc.RootElement.EnumerateArray().Take(8))
        {
            var videoId = item.TryGetProperty("videoId", out var idEl) ? idEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(videoId)) continue;

            var title = item.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "" : "";
            var author = item.TryGetProperty("author", out var aEl) ? aEl.GetString() ?? "" : "";
            var sec = item.TryGetProperty("lengthSeconds", out var dEl) && dEl.TryGetInt32(out var s) ? s : 0;
            var score = YouTubeAudioPlugin.ScoreCandidate(track, title, author, TimeSpan.FromSeconds(sec));

            list.Add(new AudioMatchCandidate(videoId, title, author, TimeSpan.FromSeconds(sec), Id, score));
        }

        return list.OrderByDescending(c => c.ConfidenceScore).ToList();
    }

    public async Task<IReadOnlyList<AudioStreamOption>> ResolveStreamsAsync(
        AudioMatchCandidate candidate,
        AudioQuality preferredQuality = AudioQuality.High,
        CancellationToken cancellationToken = default)
    {
        using var resp = await _http.GetAsync($"{_instanceUrl}/api/v1/videos/{candidate.SourceId}", cancellationToken);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (!doc.RootElement.TryGetProperty("adaptiveFormats", out var formats) ||
            formats.ValueKind != JsonValueKind.Array)
            return [];

        var options = new List<AudioStreamOption>();
        foreach (var fmt in formats.EnumerateArray())
        {
            var type = (fmt.TryGetProperty("type", out var tEl) ? tEl.GetString() ?? "" : "").ToLowerInvariant();
            if (!type.StartsWith("audio/", StringComparison.Ordinal)) continue;

            var url = fmt.TryGetProperty("url", out var uEl) ? uEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(url)) continue;

            var bitrateStr = fmt.TryGetProperty("bitrate", out var bEl) ? bEl.ToString() : "128000";
            var bitrateKbps = int.TryParse(bitrateStr, out var bps) ? bps / 1000 : 128;
            var container = type.Contains("webm", StringComparison.Ordinal) ? "webm" : "m4a";
            var codec = container == "webm" ? "opus" : "aac";

            options.Add(new AudioStreamOption
            {
                Url = url,
                Codec = codec,
                Container = container,
                BitrateKbps = bitrateKbps,
                PluginId = Id,
                ExpiresAt = DateTimeOffset.UtcNow.AddHours(4)
            });
        }

        return preferredQuality is AudioQuality.High or AudioQuality.Lossless
            ? options.OrderByDescending(o => o.BitrateKbps).ToList()
            : options.OrderBy(o => Math.Abs(o.BitrateKbps - (int)preferredQuality)).ToList();
    }
}
