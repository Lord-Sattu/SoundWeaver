using System.Net;
using System.Text.Json;
using Tantify.Core.Models;

namespace Tantify.Core.Services.Plugins;

/// <summary>
/// JioSaavn direct audio source plugin supporting up to 320 kbps AAC/MP4 streams,
/// querying official JioSaavn endpoints with DES decryption.
/// </summary>
public sealed class JioSaavnAudioPlugin : IAudioSourcePlugin
{
    private readonly HttpClient _http;
    private const string ApiBase = "https://www.jiosaavn.com/api.php";

    public JioSaavnAudioPlugin(string endpoint = "https://www.jiosaavn.com", HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
    }

    public string Id => "jiosaavn-api";
    public string Name => "JioSaavn (Up to 320 kbps)";
    public string Description => "Direct 320 kbps AAC/MP4 streaming via JioSaavn API.";
    public string Version => "2.0.0";

    public async Task<IReadOnlyList<AudioMatchCandidate>> MatchTrackAsync(
        TantifyTrack track,
        CancellationToken cancellationToken = default)
    {
        if (track.Id.StartsWith("saavn_"))
        {
            var sId = !string.IsNullOrEmpty(track.ExternalAudioId) ? track.ExternalAudioId : track.Id[6..];
            return [new AudioMatchCandidate(sId, track.Title, track.ArtistDisplay, track.Duration, Id, 1.0, track.ArtworkUrl)];
        }

        var query = track.SearchQuery;
        if (string.IsNullOrWhiteSpace(query)) return [];

        try
        {
            var encoded = Uri.EscapeDataString(query);
            var url = $"{ApiBase}?__call=search.getResults&_format=json&_marker=0&cc=in&q={encoded}&n=8&p=1";
            using var resp = await _http.GetAsync(url, cancellationToken);
            if (!resp.IsSuccessStatusCode) return [];

            await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            if (!doc.RootElement.TryGetProperty("results", out var results) ||
                results.ValueKind != JsonValueKind.Array)
                return [];

            var list = new List<AudioMatchCandidate>();
            foreach (var item in results.EnumerateArray())
            {
                var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
                if (string.IsNullOrWhiteSpace(id)) continue;

                var title = WebUtility.HtmlDecode(item.TryGetProperty("song", out var nEl) ? nEl.GetString() ?? "" : "");
                var author = WebUtility.HtmlDecode(item.TryGetProperty("primary_artists", out var aEl) ? aEl.GetString() ?? "" : "");

                var sec = 0;
                if (item.TryGetProperty("duration", out var dEl))
                {
                    if (dEl.ValueKind == JsonValueKind.Number) sec = dEl.GetInt32();
                    else if (int.TryParse(dEl.GetString(), out var s)) sec = s;
                }

                var img = item.TryGetProperty("image", out var iEl) ? iEl.GetString()?.Replace("150x150", "500x500") : null;
                var score = YouTubeAudioPlugin.ScoreCandidate(track, title, author, TimeSpan.FromSeconds(sec));
                list.Add(new AudioMatchCandidate(id, title, author, TimeSpan.FromSeconds(sec), Id, score, img));
            }

            return list.OrderByDescending(c => c.ConfidenceScore).ToList();
        }
        catch
        {
            return [];
        }
    }

    public async Task<IReadOnlyList<AudioStreamOption>> ResolveStreamsAsync(
        AudioMatchCandidate candidate,
        AudioQuality preferredQuality = AudioQuality.High,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (candidate.SourceId.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                var directOptions = new List<AudioStreamOption>
                {
                    new()
                    {
                        Url = candidate.SourceId,
                        Codec = "aac",
                        Container = "mp4",
                        BitrateKbps = 320,
                        PluginId = Id,
                        ExpiresAt = DateTimeOffset.UtcNow.AddHours(12)
                    },
                    new()
                    {
                        Url = candidate.SourceId.Replace("_320.mp4", "_160.mp4"),
                        Codec = "aac",
                        Container = "mp4",
                        BitrateKbps = 160,
                        PluginId = Id,
                        ExpiresAt = DateTimeOffset.UtcNow.AddHours(12)
                    },
                    new()
                    {
                        Url = candidate.SourceId.Replace("_320.mp4", "_96.mp4").Replace("_160.mp4", "_96.mp4"),
                        Codec = "aac",
                        Container = "mp4",
                        BitrateKbps = 96,
                        PluginId = Id,
                        ExpiresAt = DateTimeOffset.UtcNow.AddHours(12)
                    }
                };
                return SortByQuality(directOptions, preferredQuality);
            }

            var url = $"{ApiBase}?__call=song.getDetails&_format=json&pids={candidate.SourceId}";
            using var resp = await _http.GetAsync(url, cancellationToken);
            if (!resp.IsSuccessStatusCode) return [];

            await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            string? encUrl = null;
            if (doc.RootElement.TryGetProperty(candidate.SourceId, out var songObj))
            {
                encUrl = songObj.TryGetProperty("encrypted_media_url", out var eu) ? eu.GetString() : null;
            }
            else if (doc.RootElement.TryGetProperty("songs", out var songsArr) &&
                     songsArr.ValueKind == JsonValueKind.Array &&
                     songsArr.GetArrayLength() > 0)
            {
                encUrl = songsArr[0].TryGetProperty("encrypted_media_url", out var eu) ? eu.GetString() : null;
            }

            var decrypted = JioSaavnMetadataPlugin.DecryptMediaUrl(encUrl);
            if (string.IsNullOrEmpty(decrypted)) return [];

            var options = new List<AudioStreamOption>
            {
                new()
                {
                    Url = decrypted,
                    Codec = "aac",
                    Container = "mp4",
                    BitrateKbps = 320,
                    PluginId = Id,
                    ExpiresAt = DateTimeOffset.UtcNow.AddHours(12)
                },
                new()
                {
                    Url = decrypted.Replace("_320.mp4", "_160.mp4"),
                    Codec = "aac",
                    Container = "mp4",
                    BitrateKbps = 160,
                    PluginId = Id,
                    ExpiresAt = DateTimeOffset.UtcNow.AddHours(12)
                },
                new()
                {
                    Url = decrypted.Replace("_320.mp4", "_96.mp4"),
                    Codec = "aac",
                    Container = "mp4",
                    BitrateKbps = 96,
                    PluginId = Id,
                    ExpiresAt = DateTimeOffset.UtcNow.AddHours(12)
                }
            };

            return SortByQuality(options, preferredQuality);
        }
        catch
        {
            return [];
        }
    }

    private static IReadOnlyList<AudioStreamOption> SortByQuality(List<AudioStreamOption> options, AudioQuality preferredQuality)
        => preferredQuality is AudioQuality.High or AudioQuality.Lossless
            ? options.OrderByDescending(o => o.BitrateKbps).ToList()
            : options.OrderBy(o => Math.Abs(o.BitrateKbps - (int)preferredQuality)).ToList();
}
