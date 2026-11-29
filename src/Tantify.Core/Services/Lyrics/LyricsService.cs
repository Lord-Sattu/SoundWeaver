using System.Text.Json;
using System.Text.RegularExpressions;
using Tantify.Core.Models;

namespace Tantify.Core.Services.Lyrics;

/// <summary>
/// Fetches synchronized LRC and plain lyrics from LRCLIB (keyless open lyrics API).
/// </summary>
public sealed partial class LyricsService
{
    private readonly HttpClient _http;

    public LyricsService(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
    }

    public async Task<LyricsData?> FetchLyricsAsync(TantifyTrack track, CancellationToken cancellationToken = default)
    {
        try
        {
            var artist = track.Artists.Count > 0 ? track.Artists[0].Name : string.Empty;
            var url = $"https://lrclib.net/api/get?track_name={Uri.EscapeDataString(track.Title)}&artist_name={Uri.EscapeDataString(artist)}";
            if (track.Album is not null)
                url += $"&album_name={Uri.EscapeDataString(track.Album.Title)}";
            if (track.Duration.TotalSeconds > 0)
                url += $"&duration={(int)track.Duration.TotalSeconds}";

            using var resp = await _http.GetAsync(url, cancellationToken);
            if (resp.IsSuccessStatusCode)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                var data = FromJson(doc.RootElement, track);
                if (data.HasAny) return data;
            }
        }
        catch { }

        try
        {
            using var resp = await _http.GetAsync(
                $"https://lrclib.net/api/search?q={Uri.EscapeDataString(track.SearchQuery)}",
                cancellationToken);
            if (resp.IsSuccessStatusCode)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
                if (doc.RootElement.ValueKind == JsonValueKind.Array)
                {
                    foreach (var item in doc.RootElement.EnumerateArray())
                    {
                        var data = FromJson(item, track);
                        if (data.HasAny) return data;
                    }
                }
            }
        }
        catch { }

        return null;
    }

    private static LyricsData FromJson(JsonElement el, TantifyTrack track)
    {
        var synced = el.TryGetProperty("syncedLyrics", out var sEl) && sEl.ValueKind == JsonValueKind.String
            ? sEl.GetString()
            : null;
        var plain = el.TryGetProperty("plainLyrics", out var pEl) && pEl.ValueKind == JsonValueKind.String
            ? pEl.GetString()
            : null;

        return new LyricsData(
            track.Title,
            track.ArtistDisplay,
            string.IsNullOrWhiteSpace(synced) ? [] : ParseLrc(synced),
            plain);
    }

    public static IReadOnlyList<LyricLine> ParseLrc(string lrc)
    {
        var lines = new List<LyricLine>();
        foreach (var raw in lrc.Split('\n'))
        {
            var match = LrcLineRegex().Match(raw.Trim());
            if (!match.Success) continue;

            var min = int.Parse(match.Groups[1].Value);
            var sec = int.Parse(match.Groups[2].Value);
            var msStr = match.Groups[3].Success ? match.Groups[3].Value.PadRight(3, '0')[..3] : "000";
            var ms = int.Parse(msStr);
            var text = match.Groups[4].Value.Trim();
            if (string.IsNullOrEmpty(text)) continue;

            lines.Add(new LyricLine(new TimeSpan(0, 0, min, sec, ms), text));
        }

        return lines.OrderBy(l => l.Timestamp).ToList();
    }

    [GeneratedRegex(@"^\[(\d{1,2}):(\d{2})(?:\.(\d{1,3}))?\](.*)$")]
    private static partial Regex LrcLineRegex();
}
