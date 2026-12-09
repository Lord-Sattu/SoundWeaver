using System.Globalization;
using Tantify.Core.Models;
using YoutubeExplode;

namespace Tantify.Core.Services.Plugins;

/// <summary>
/// Live real-time YouTube Music metadata provider fetching trending music charts,
/// regional releases, and dynamically rotating language/genre mixes via YoutubeExplode.
/// </summary>
public sealed class YouTubeMusicMetadataPlugin : IMetadataPlugin, IPersonalizableMetadataPlugin
{
    private readonly YoutubeClient _youtube;
    private int _refreshSeed;
    private DateTimeOffset _cacheExpiry = DateTimeOffset.MinValue;
    private IReadOnlyList<CatalogSection>? _cachedSections;
    private string? _cachedCountry;

    public YouTubeMusicMetadataPlugin(YoutubeClient? youtubeClient = null)
    {
        _youtube = youtubeClient ?? new YoutubeClient();
    }

    public string Id => "youtube-music";
    public string Name => "YouTube Music (Real-Time Feed)";
    public string Description => "Live YouTube Music charts, official music releases, and dynamically rotating discovery feeds.";
    public string Version => "1.0.0";

    public string CountryCode { get; set; } = "in";
    public IReadOnlyList<string> SelectedLanguages { get; set; } = ["hindi", "english", "punjabi"];
    public IReadOnlyList<string> SelectedGenres { get; set; } = ["Bollywood", "Pop", "Punjabi", "Indie"];

    public void ClearCache()
    {
        _refreshSeed++;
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
            return _cachedSections;

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(14));
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        var ct = linkedCts.Token;

        var countryName = AppleRssMetadataPlugin.GetCountryName(cc);
        var liveBucket = (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 300);
        var seed = liveBucket + _refreshSeed;

        var lang0 = SelectedLanguages.Count > 0 ? SelectedLanguages[Math.Abs(seed) % SelectedLanguages.Count] : "hindi";
        var genre0 = SelectedGenres.Count > 0 ? SelectedGenres[Math.Abs(seed) % SelectedGenres.Count] : "Pop";
        var langTitle = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(lang0);

        var queries = new List<(string Id, string Title, string Subtitle, string Query)>
        {
            ($"ytm-trending-{cc}", $"YouTube Music Trending ({countryName})", "Live trending official audio & music videos", $"trending music songs {countryName} official audio"),
            ($"ytm-lang-{lang0.ToLowerInvariant()}", $"{langTitle} Hits on YouTube Music", $"Fresh {langTitle} music streams & top uploads", $"{lang0} new songs official music video"),
            ("ytm-genre-spotlight", $"YouTube Music: {genre0}", $"Hand-picked {genre0} tracks curated in real time", $"{genre0} top music songs official audio")
        };

        var vibePool = new (string Id, string Title, string Subtitle, string Query)[]
        {
            ("ytm-lofi-late", "Late Night Lo-Fi & Acoustic", "Chill sessions & soothing acoustic performances", "lofi chill acoustic music session"),
            ("ytm-dance-energy", "High Energy Pop & Dance", "Upbeat club, electronic & workout anthems", "upbeat dance pop music hits"),
            ("ytm-indie-session", "Indie & Unplugged Sessions", "Live studio acoustics and rising indie gems", "indie acoustic unplugged live session"),
            ("ytm-global-viral", "Global Viral Music Radar", "World viral tracks climbing YouTube Music", "global viral hit songs official audio")
        };
        queries.Add(vibePool[Math.Abs(seed) % vibePool.Length]);

        var tasks = queries.Select(async q =>
        {
            try
            {
                var tracks = await FetchMusicQueryAsync(q.Query, 12, seed, ct);
                if (tracks.Count > 0)
                    return new CatalogSection(q.Id, q.Title, tracks, q.Subtitle);
            }
            catch { }
            return null;
        }).ToList();

        var results = await Task.WhenAll(tasks);
        var sections = results.OfType<CatalogSection>().ToList();

        if (sections.Count > 0)
        {
            _cachedSections = sections;
            _cachedCountry = cc;
            _cacheExpiry = DateTimeOffset.UtcNow.AddMinutes(3);
        }

        return sections;
    }

    private async Task<IReadOnlyList<TantifyTrack>> FetchMusicQueryAsync(
        string query,
        int limit,
        int seed,
        CancellationToken ct)
    {
        var raw = new List<TantifyTrack>();
        await foreach (var video in _youtube.Search.GetVideosAsync(query, ct))
        {
            if (IsNonMusicSpam(video.Title))
                continue;

            var dur = video.Duration ?? TimeSpan.Zero;
            if (dur > TimeSpan.FromMinutes(15) || (dur > TimeSpan.Zero && dur < TimeSpan.FromSeconds(45)))
                continue;

            var artwork = video.Thumbnails.OrderByDescending(t => t.Resolution.Area).FirstOrDefault()?.Url;
            var artistName = string.IsNullOrWhiteSpace(video.Author.ChannelTitle) ? "YouTube Music" : video.Author.ChannelTitle;
            raw.Add(new TantifyTrack
            {
                Id = $"yt_{video.Id.Value}",
                Title = video.Title.Trim(),
                Artists = [new ArtistSummary($"yt-ar-{Math.Abs(artistName.GetHashCode())}", artistName)],
                Duration = dur,
                ArtworkUrl = artwork,
                SourceKind = TrackSourceKind.Online,
                MetadataPluginId = Id
            });

            if (raw.Count >= limit + 4)
                break;
        }

        if (raw.Count <= 1) return raw;
        var offset = Math.Abs(seed) % Math.Min(raw.Count, 5);
        return raw.Skip(offset).Concat(raw.Take(offset)).Take(limit).ToList();
    }

    private static bool IsNonMusicSpam(string title)
        => string.IsNullOrWhiteSpace(title) ||
           title.Contains("#shorts", StringComparison.OrdinalIgnoreCase) ||
           title.Contains("tutorial", StringComparison.OrdinalIgnoreCase) ||
           title.Contains("unboxing", StringComparison.OrdinalIgnoreCase) ||
           title.Contains("full movie", StringComparison.OrdinalIgnoreCase) ||
           title.Contains("trailer", StringComparison.OrdinalIgnoreCase);

    public async Task<SearchResults> SearchAsync(
        string query,
        int limit = 25,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(query)) return SearchResults.Empty(query);
        var tracks = await FetchMusicQueryAsync($"{query.Trim()} song", limit, seed: 0, cancellationToken);
        return new SearchResults(query, tracks, [], []);
    }

    public async Task<IReadOnlyList<TantifyTrack>> GetAlbumTracksAsync(
        AlbumSummary album,
        CancellationToken cancellationToken = default)
    {
        return await FetchMusicQueryAsync($"{album.Title} album songs", 12, 0, cancellationToken);
    }

    public async Task<IReadOnlyList<TantifyTrack>> GetArtistTopTracksAsync(
        ArtistSummary artist,
        CancellationToken cancellationToken = default)
    {
        return await FetchMusicQueryAsync($"{artist.Name} top songs", 12, 0, cancellationToken);
    }
}
