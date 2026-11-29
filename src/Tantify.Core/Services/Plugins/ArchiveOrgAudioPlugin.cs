using System.Text.Json;
using Tantify.Core.Models;

namespace Tantify.Core.Services.Plugins;

/// <summary>
/// Internet Archive open audio source plugin resolving MP3/FLAC/OGG streams
/// from archive.org community audio collections without API keys.
/// </summary>
public sealed class ArchiveOrgAudioPlugin : IAudioSourcePlugin
{
    private readonly HttpClient _http;

    public ArchiveOrgAudioPlugin(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
    }

    public string Id => "archive-org";
    public string Name => "Internet Archive Audio";
    public string Description => "Keyless open-source MP3/FLAC/OGG streams from Internet Archive audio collections.";
    public string Version => "1.0.0";

    public async Task<IReadOnlyList<AudioMatchCandidate>> MatchTrackAsync(
        TantifyTrack track,
        CancellationToken cancellationToken = default)
    {
        var query = track.SearchQuery;
        if (string.IsNullOrWhiteSpace(query)) return [];

        var q = Uri.EscapeDataString($"({query}) AND mediatype:audio");
        using var resp = await _http.GetAsync(
            $"https://archive.org/advancedsearch.php?q={q}&fl[]=identifier&fl[]=title&fl[]=creator&rows=6&output=json",
            cancellationToken);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (!doc.RootElement.TryGetProperty("response", out var rEl) ||
            !rEl.TryGetProperty("docs", out var docs) ||
            docs.ValueKind != JsonValueKind.Array)
            return [];

        var list = new List<AudioMatchCandidate>();
        foreach (var item in docs.EnumerateArray())
        {
            var id = item.TryGetProperty("identifier", out var idEl) ? idEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(id)) continue;

            var title = item.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? id : id;
            var creator = item.TryGetProperty("creator", out var cEl) ? cEl.ToString() : "Archive.org";
            var score = YouTubeAudioPlugin.ScoreCandidate(track, title, creator, TimeSpan.Zero);
            list.Add(new AudioMatchCandidate(id, title, creator, TimeSpan.Zero, Id, score));
        }

        return list.OrderByDescending(c => c.ConfidenceScore).ToList();
    }

    public async Task<IReadOnlyList<AudioStreamOption>> ResolveStreamsAsync(
        AudioMatchCandidate candidate,
        AudioQuality preferredQuality = AudioQuality.High,
        CancellationToken cancellationToken = default)
    {
        using var resp = await _http.GetAsync($"https://archive.org/metadata/{candidate.SourceId}", cancellationToken);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        if (!doc.RootElement.TryGetProperty("files", out var files) || files.ValueKind != JsonValueKind.Array)
            return [];

        var options = new List<AudioStreamOption>();
        foreach (var file in files.EnumerateArray())
        {
            var name = file.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
            if (string.IsNullOrWhiteSpace(name)) continue;

            var ext = Path.GetExtension(name).TrimStart('.').ToLowerInvariant();
            if (ext is not ("mp3" or "flac" or "ogg" or "m4a")) continue;

            var bitrate = ext == "flac" ? 900 : 192;
            options.Add(new AudioStreamOption
            {
                Url = $"https://archive.org/download/{candidate.SourceId}/{Uri.EscapeDataString(name)}",
                Codec = ext,
                Container = ext,
                BitrateKbps = bitrate,
                PluginId = Id
            });
            if (options.Count >= 4) break;
        }

        return options.OrderByDescending(o => o.BitrateKbps).ToList();
    }
}
