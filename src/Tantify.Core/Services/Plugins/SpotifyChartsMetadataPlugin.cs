using System.Text.Json;
using Tantify.Core.Models;

namespace Tantify.Core.Services.Plugins;

/// <summary>
/// Live real-time Spotify Charts & Discovery catalog provider using Spotify's
/// public charts feed combined with keyless track search fallback.
/// </summary>
public sealed class SpotifyChartsMetadataPlugin : IMetadataPlugin, IPersonalizableMetadataPlugin
{
    private readonly HttpClient _http;
    private readonly ItunesDeezerMetadataPlugin _searchFallback;
    private int _refreshCount;
    private DateTimeOffset _cacheExpiry = DateTimeOffset.MinValue;
    private IReadOnlyList<CatalogSection>? _cachedSections;
    private string? _cachedCountry;

    public SpotifyChartsMetadataPlugin(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(12) };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
        _searchFallback = new ItunesDeezerMetadataPlugin(_http);
    }

    public string Id => "spotify";
    public string Name => "Spotify Charts (Real-Time Feed)";
    public string Description => "Live Spotify Global charts and dynamically rotating music discovery feeds.";
    public string Version => "1.0.0";

    public string CountryCode { get; set; } = "in";
    public IReadOnlyList<string> SelectedLanguages { get; set; } = ["hindi", "english", "punjabi"];
    public IReadOnlyList<string> SelectedGenres { get; set; } = ["Bollywood", "Pop", "Punjabi", "Indie"];

    public void ClearCache()
    {
        _refreshCount++;
        _cachedSections = null;
        _cachedCountry = null;
        _cacheExpiry = DateTimeOffset.MinValue;
    }

    public async Task<IReadOnlyList<CatalogSection>> GetHomeSectionsAsync(
        string countryCode = "in",
        CancellationToken cancellationToken = default)
    {
        var cc = string.IsNullOrWhiteSpace(countryCode) ? "in" : countryCode.Trim().ToLowerInvariant();
        CountryCode = cc;
        if (_cachedSections is not null && DateTimeOffset.UtcNow < _cacheExpiry && _cachedCountry == cc)
        {
            return _cachedSections;
        }

        var sections = new List<CatalogSection>();
        var liveBucket = (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 300);
        var shift = liveBucket + _refreshCount;
        var lang0 = SelectedLanguages.ElementAtOrDefault(Math.Abs(shift) % Math.Max(1, SelectedLanguages.Count)) ?? "english";
        var genre0 = SelectedGenres.ElementAtOrDefault(Math.Abs(shift) % Math.Max(1, SelectedGenres.Count)) ?? "Pop";

        // 1. Live Spotify Global Weekly Charts
        try
        {
            using var resp = await _http.GetAsync("https://charts-spotify-com-service.spotify.com/public/v0/charts", cancellationToken);
            if (resp.IsSuccessStatusCode)
            {
                await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
                using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

                if (doc.RootElement.TryGetProperty("chartEntryViewResponses", out var responses) &&
                    responses.ValueKind == JsonValueKind.Array)
                {
                    var allChartTracks = new List<TantifyTrack>();
                    foreach (var chart in responses.EnumerateArray())
                    {
                        if (!chart.TryGetProperty("entries", out var entries) || entries.ValueKind != JsonValueKind.Array)
                            continue;

                        foreach (var entry in entries.EnumerateArray())
                        {
                            if (!entry.TryGetProperty("trackMetadata", out var tm) || tm.ValueKind != JsonValueKind.Object)
                                continue;

                            var track = ParseSpotifyChartTrack(tm);
                            if (track is not null)
                                allChartTracks.Add(track);
                        }
                    }

                    if (allChartTracks.Count > 0)
                    {
                        var topSlice = allChartTracks.Take(15).ToList();
                        if (shift > 0)
                            topSlice = RotateList(topSlice, (shift * 3) % topSlice.Count);

                        sections.Add(new CatalogSection(
                            "spotify-global-top",
                            "Spotify Top Charts",
                            topSlice,
                            "Live global chart toppers on Spotify"));

                        var risingPool = allChartTracks.Skip(15).ToList();
                        if (risingPool.Count > 0)
                        {
                            var rotatedRising = RotateList(risingPool, (shift * 5) % risingPool.Count).Take(15).ToList();
                            sections.Add(new CatalogSection(
                                "spotify-rising-viral",
                                "Spotify Viral & Rising",
                                rotatedRising,
                                "Trending tracks climbing the live chart"));
                        }
                    }
                }
            }
        }
        catch { }

        // 2. Rotating Fresh Discovery Moods / Regional Picks driven by Languages, Genres & live bucket
        var moodPools = new (string Id, string Title, string Subtitle, string Query)[]
        {
            ("spotify-mood-chill", "Spotify Chill & Late Night", "Smooth acoustic, lo-fi & evening vibes", "chill pop acoustic hits"),
            ("spotify-mood-workout", "Spotify Energy Boost", "High-tempo dance, pop & workout bangers", "dance pop workout hits"),
            ("spotify-mood-indie", "Spotify Indie Spotlight", "Fresh independent releases & alt favorites", "indie pop fresh finds"),
            ("spotify-mood-bollywood", "Desi Hits Radar", "Trending Bollywood & Punjabi favorites", "bollywood punjabi top hits"),
            ("spotify-mood-lang", $"Spotify {genre0} Mix", $"Personalized {genre0} & {lang0} picks", $"{lang0} {genre0} top hits"),
            ("spotify-mood-synth", "Electronic & Synth Mix", "Modern electronic, house & melodic grooves", "melodic house electronic hits"),
            ("spotify-mood-throwback", "Timeless Rewind", "Iconic global hits & fan favorites", "all time greatest pop hits")
        };

        for (int i = 0; i < 3; i++)
        {
            var pick = moodPools[Math.Abs(shift + i * 2) % moodPools.Length];
            try
            {
                var res = await _searchFallback.SearchAsync(pick.Query, 12, cancellationToken);
                if (res.Tracks.Count > 0)
                {
                    var tagged = res.Tracks
                        .Select(t => t with { MetadataPluginId = Id })
                        .ToList();
                    sections.Add(new CatalogSection(pick.Id, pick.Title, tagged, pick.Subtitle));
                }
            }
            catch { }
        }

        if (sections.Count > 0)
        {
            _cachedSections = sections;
            _cachedCountry = cc;
            _cacheExpiry = DateTimeOffset.UtcNow.AddMinutes(3);
        }

        return sections;
    }

    private TantifyTrack? ParseSpotifyChartTrack(JsonElement tm)
    {
        var title = tm.TryGetProperty("trackName", out var tnEl) ? tnEl.GetString() : null;
        if (string.IsNullOrWhiteSpace(title)) return null;

        var trackUri = tm.TryGetProperty("trackUri", out var uriEl) ? uriEl.GetString() ?? "" : "";
        var spId = trackUri.StartsWith("spotify:track:", StringComparison.OrdinalIgnoreCase)
            ? trackUri["spotify:track:".Length..]
            : Math.Abs(title.GetHashCode()).ToString();

        var artists = new List<ArtistSummary>();
        if (tm.TryGetProperty("artists", out var arEl) && arEl.ValueKind == JsonValueKind.Array)
        {
            foreach (var a in arEl.EnumerateArray())
            {
                var name = a.TryGetProperty("name", out var nEl) ? nEl.GetString() : null;
                if (!string.IsNullOrWhiteSpace(name))
                {
                    artists.Add(new ArtistSummary($"sp-ar-{Math.Abs(name.GetHashCode())}", name));
                }
            }
        }
        if (artists.Count == 0)
            artists.Add(new ArtistSummary("sp-ar-unknown", "Spotify Artist"));

        var artUrl = tm.TryGetProperty("displayImageUri", out var imgEl) ? imgEl.GetString() : null;

        return new TantifyTrack
        {
            Id = $"sp_{spId}",
            Title = title.Trim(),
            Artists = artists,
            ArtworkUrl = artUrl,
            SourceKind = TrackSourceKind.Online,
            MetadataPluginId = Id
        };
    }

    private static List<TantifyTrack> RotateList(List<TantifyTrack> items, int offset)
    {
        if (items.Count <= 1 || offset == 0) return items;
        var k = offset % items.Count;
        return items.Skip(k).Concat(items.Take(k)).ToList();
    }

    public async Task<SearchResults> SearchAsync(string query, int limit = 25, CancellationToken cancellationToken = default)
    {
        var res = await _searchFallback.SearchAsync(query, limit, cancellationToken);
        return res with
        {
            Tracks = res.Tracks.Select(t => t with { MetadataPluginId = Id }).ToList()
        };
    }

    public Task<IReadOnlyList<TantifyTrack>> GetAlbumTracksAsync(AlbumSummary album, CancellationToken cancellationToken = default)
        => _searchFallback.GetAlbumTracksAsync(album, cancellationToken);

    public Task<IReadOnlyList<TantifyTrack>> GetArtistTopTracksAsync(ArtistSummary artist, CancellationToken cancellationToken = default)
        => _searchFallback.GetArtistTopTracksAsync(artist, cancellationToken);
}
