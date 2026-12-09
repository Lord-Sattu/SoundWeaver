using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Tantify.Core.Models;

namespace Tantify.Core.Services.Plugins;

/// <summary>
/// First-class JioSaavn metadata catalog provider supplying Bollywood, Punjabi,
/// regional Indian charts (Tamil, Telugu, etc.), and trending global feeds with
/// direct high-bitrate 320kbps audio stream resolution.
/// </summary>
public sealed class JioSaavnMetadataPlugin : IMetadataPlugin, IPersonalizableMetadataPlugin
{
    private readonly HttpClient _http;
    private const string ApiBase = "https://www.jiosaavn.com/api.php";
    private static readonly byte[] DesKey = Encoding.UTF8.GetBytes("38346591");

    public JioSaavnMetadataPlugin(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36");
    }

    public string Id => "jiosaavn";
    public string Name => "JioSaavn (Bollywood, Regional & Trending)";
    public string Description => "Official JioSaavn trending charts, regional Indian music (Hindi, Punjabi, Tamil, etc.), and high-res feeds.";
    public string Version => "1.0.0";

    public string CountryCode { get; set; } = "in";
    public IReadOnlyList<string> SelectedLanguages { get; set; } = ["hindi", "english", "punjabi"];
    public IReadOnlyList<string> SelectedGenres { get; set; } = ["Bollywood", "Pop", "Punjabi", "Indie"];

    private IReadOnlyList<CatalogSection>? _cachedSections;
    private string? _cachedCountry;
    private DateTimeOffset _cacheExpiry = DateTimeOffset.MinValue;
    private int _refreshSeed;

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
        CountryCode = string.IsNullOrWhiteSpace(countryCode) ? "in" : countryCode.Trim().ToLowerInvariant();

        if (_cachedSections is not null && DateTimeOffset.UtcNow < _cacheExpiry && _cachedCountry == CountryCode)
        {
            return _cachedSections;
        }

        using var timeoutCts = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        var ct = linkedCts.Token;

        var liveBucket = (int)(DateTimeOffset.UtcNow.ToUnixTimeSeconds() / 300);
        var effectiveSeed = liveBucket + _refreshSeed;
        var sections = new List<CatalogSection>();

        // 1. Fetch official JioSaavn Top Charts (Hindi Top 50, Trending Today, Most Searched, etc.)
        var chartsTask = Task.Run(async () =>
        {
            var chartSections = new List<CatalogSection>();
            try
            {
                var url = $"{ApiBase}?__call=content.getCharts&_format=json&_marker=0&api_version=4";
                using var resp = await _http.GetAsync(url, ct);
                if (resp.IsSuccessStatusCode)
                {
                    await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                    using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        var allCharts = doc.RootElement.EnumerateArray()
                            .Select(chart => (
                                Id: chart.TryGetProperty("id", out var idEl) ? idEl.GetString() : null,
                                Title: chart.TryGetProperty("title", out var tEl) ? tEl.GetString() ?? "Chart" : "Chart",
                                Subtitle: chart.TryGetProperty("language", out var lEl) ? $"{lEl.GetString()} Top Chart" : "Trending Chart"))
                            .Where(c => !string.IsNullOrEmpty(c.Id))
                            .ToList();

                        var playlistTasks = new List<(string Id, string Title, string Subtitle, Task<IReadOnlyList<TantifyTrack>> Task)>();
                        if (allCharts.Count > 0)
                        {
                            var start = Math.Abs(effectiveSeed) % allCharts.Count;
                            for (int i = 0; i < Math.Min(3, allCharts.Count); i++)
                            {
                                var pick = allCharts[(start + i) % allCharts.Count];
                                playlistTasks.Add((pick.Id!, pick.Title, pick.Subtitle, FetchPlaylistTracksAsync(pick.Id!, 12, ct)));
                            }
                        }

                        foreach (var pt in playlistTasks)
                        {
                            try
                            {
                                var tracks = await pt.Task;
                                if (tracks.Count > 0)
                                {
                                    var rot = Math.Abs(effectiveSeed) % Math.Max(1, Math.Min(tracks.Count, 4));
                                    var rotated = rot > 0
                                        ? tracks.Skip(rot).Concat(tracks.Take(rot)).ToList()
                                        : tracks;
                                    chartSections.Add(new CatalogSection($"saavn-chart-{pt.Id}", WebUtility.HtmlDecode(pt.Title), rotated, pt.Subtitle));
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }
            return chartSections;
        }, ct);

        // 2. Fetch JioSaavn Featured Playlists (Viral Nation, Best Of Dance, Dumdaar Hits, etc.)
        var featuredPlaylistsTask = Task.Run(async () =>
        {
            var featSections = new List<CatalogSection>();
            try
            {
                var page = 1 + (Math.Abs(effectiveSeed) % 4);
                var url = $"{ApiBase}?__call=content.getFeaturedPlaylists&_format=json&fetch_num=10&p={page}";
                using var resp = await _http.GetAsync(url, ct);
                if (resp.IsSuccessStatusCode)
                {
                    await using var stream = await resp.Content.ReadAsStreamAsync(ct);
                    using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);
                    if (doc.RootElement.ValueKind == JsonValueKind.Array)
                    {
                        var plTasks = new List<(string Id, string Title, string Subtitle, Task<IReadOnlyList<TantifyTrack>> Task)>();
                        foreach (var item in doc.RootElement.EnumerateArray())
                        {
                            var listId = item.TryGetProperty("listid", out var idEl) ? idEl.GetString() : null;
                            var title = item.TryGetProperty("listname", out var tEl) ? tEl.GetString() : null;
                            var subtitle = item.TryGetProperty("secondary_subtitle", out var sEl) ? sEl.GetString() : null;
                            if (string.IsNullOrEmpty(listId) || string.IsNullOrEmpty(title)) continue;

                            plTasks.Add((listId, title, string.IsNullOrWhiteSpace(subtitle) ? "Curated Playlist" : subtitle, FetchPlaylistTracksAsync(listId, 10, ct)));
                            if (plTasks.Count >= 2) break;
                        }

                        foreach (var pt in plTasks)
                        {
                            try
                            {
                                var tracks = await pt.Task;
                                if (tracks.Count > 0)
                                {
                                    featSections.Add(new CatalogSection($"saavn-feat-{pt.Id}", WebUtility.HtmlDecode(pt.Title), tracks, pt.Subtitle));
                                }
                            }
                            catch { }
                        }
                    }
                }
            }
            catch { }
            return featSections;
        }, ct);

        // 3. Rotating Discovery Queries driven by user language/genre + live time bucket & refresh seed
        var lang0 = SelectedLanguages.ElementAtOrDefault(Math.Abs(effectiveSeed) % Math.Max(1, SelectedLanguages.Count)) ?? "hindi";
        var genre0 = SelectedGenres.ElementAtOrDefault(Math.Abs(effectiveSeed) % Math.Max(1, SelectedGenres.Count)) ?? "Bollywood";
        var queryPool = new (string Id, string Title, string Subtitle, string Query)[]
        {
            ("saavn-fresh-hits", "Fresh Chartbusters", "Top trending Hindi & Bollywood hits", "bollywood trending 2026"),
            ("saavn-punjabi-top", "Punjabi Wave", "High voltage Punjabi hits & urban folk", "punjabi latest hits"),
            ("saavn-chill-mix", "Chill & Lo-Fi Vibes", "Late night soothing & acoustic favorites", $"{lang0} lofi chill"),
            ("saavn-romantic-hits", "Romantic Mix", "Melodic love songs & heartfelt tracks", $"{lang0} romantic hits"),
            ("saavn-mood-picks", $"{genre0} Spotlight", $"Fresh picks in {genre0} & {lang0}", $"{lang0} {genre0} top songs"),
            ("saavn-indie-unplugged", "Indie & Unplugged", "Acoustic sessions & indie discoveries", "indian indie unplugged")
        };

        var idxA = Math.Abs(effectiveSeed * 2) % queryPool.Length;
        var idxB = (idxA + 1) % queryPool.Length;
        var dynamicQueries = new[] { queryPool[idxA], queryPool[idxB] };

        var searchTasks = dynamicQueries.Select(async m =>
        {
            try
            {
                var page = 1 + (Math.Abs(effectiveSeed) % 3);
                var res = await SearchPagedAsync(m.Query, 10, page, ct);
                if (res.Tracks.Count == 0 && page > 1)
                    res = await SearchPagedAsync(m.Query, 10, 1, ct);
                if (res.Tracks.Count > 0)
                    return new CatalogSection(m.Id, m.Title, res.Tracks, m.Subtitle);
            }
            catch { }
            return null;
        }).ToList();

        try
        {
            var chartResults = await chartsTask;
            var featResults = await featuredPlaylistsTask;
            var searchResults = await Task.WhenAll(searchTasks);

            foreach (var cr in chartResults)
            {
                if (cr is not null && !sections.Any(s => s.Id == cr.Id))
                    sections.Add(cr);
            }

            foreach (var fr in featResults)
            {
                if (fr is not null && !sections.Any(s => s.Id == fr.Id))
                    sections.Add(fr);
            }

            foreach (var sr in searchResults)
            {
                if (sr is not null && !sections.Any(s => s.Id == sr.Id))
                    sections.Add(sr);
            }
        }
        catch { }

        // 4. Apple Music RSS Fallback if JioSaavn failed completely
        if (sections.Count == 0)
        {
            try
            {
                var appleFallback = new AppleRssMetadataPlugin(_http);
                var appleSections = await appleFallback.GetHomeSectionsAsync(CountryCode, ct);
                foreach (var sec in appleSections)
                {
                    if (!sections.Any(s => s.Id == sec.Id))
                        sections.Add(sec);
                }
            }
            catch { }
        }

        if (sections.Count > 0)
        {
            _cachedSections = sections;
            _cachedCountry = CountryCode;
            _cacheExpiry = DateTimeOffset.UtcNow.AddMinutes(3);
        }

        return sections;
    }

    public Task<SearchResults> SearchAsync(string query, int limit = 25, CancellationToken cancellationToken = default)
        => SearchPagedAsync(query, limit, page: 1, cancellationToken);

    private async Task<SearchResults> SearchPagedAsync(string query, int limit, int page, CancellationToken cancellationToken)
    {
        var trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed)) return SearchResults.Empty();

        try
        {
            var encoded = Uri.EscapeDataString(trimmed);
            var cc = !string.IsNullOrWhiteSpace(CountryCode) ? CountryCode.ToLowerInvariant() : "in";
            var url = $"{ApiBase}?__call=search.getResults&_format=json&_marker=0&cc={cc}&q={encoded}&n={limit}&p={Math.Max(1, page)}";
            using var resp = await _http.GetAsync(url, cancellationToken);
            if (!resp.IsSuccessStatusCode) return SearchResults.Empty();

            await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            if (!doc.RootElement.TryGetProperty("results", out var results) || results.ValueKind != JsonValueKind.Array)
                return SearchResults.Empty();

            var tracks = new List<TantifyTrack>();
            foreach (var item in results.EnumerateArray())
            {
                var track = ParseSaavnTrack(item);
                if (track is not null) tracks.Add(track);
            }

            return new SearchResults(trimmed, tracks, [], []);
        }
        catch
        {
            return SearchResults.Empty();
        }
    }

    private async Task<IReadOnlyList<TantifyTrack>> FetchPlaylistTracksAsync(string listId, int limit, CancellationToken ct)
    {
        var url = $"{ApiBase}?__call=playlist.getDetails&_format=json&listid={listId}";
        using var resp = await _http.GetAsync(url, ct);
        if (!resp.IsSuccessStatusCode) return [];

        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: ct);

        if (!doc.RootElement.TryGetProperty("songs", out var songs) || songs.ValueKind != JsonValueKind.Array)
            return [];

        var tracks = new List<TantifyTrack>();
        foreach (var item in songs.EnumerateArray())
        {
            var track = ParseSaavnTrack(item);
            if (track is not null)
            {
                tracks.Add(track);
                if (tracks.Count >= limit) break;
            }
        }
        return tracks;
    }

    public static TantifyTrack? ParseSaavnTrack(JsonElement item)
    {
        var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() : null;
        if (string.IsNullOrWhiteSpace(id)) return null;

        var titleRaw = item.TryGetProperty("song", out var sEl) ? sEl.GetString() ?? "" : "";
        var title = WebUtility.HtmlDecode(titleRaw);

        var artistRaw = item.TryGetProperty("primary_artists", out var aEl) ? aEl.GetString() ?? "" : "";
        var artist = WebUtility.HtmlDecode(artistRaw);
        if (string.IsNullOrWhiteSpace(artist)) artist = "Unknown Artist";

        var albumRaw = item.TryGetProperty("album", out var alEl) ? alEl.GetString() ?? "" : "";
        var albumTitle = WebUtility.HtmlDecode(albumRaw);

        var durationSec = 0;
        if (item.TryGetProperty("duration", out var dEl))
        {
            if (dEl.ValueKind == JsonValueKind.Number) durationSec = dEl.GetInt32();
            else if (int.TryParse(dEl.GetString(), out var s)) durationSec = s;
        }

        var imageRaw = item.TryGetProperty("image", out var imgEl) ? imgEl.GetString() : null;
        // Upgrade image resolution from 150x150 to 500x500
        var artworkUrl = imageRaw?.Replace("150x150", "500x500").Replace("50x50", "500x500");

        var encUrl = item.TryGetProperty("encrypted_media_url", out var encEl) ? encEl.GetString() : null;
        var directUrl = DecryptMediaUrl(encUrl);
        var language = item.TryGetProperty("language", out var lEl) ? lEl.GetString() : null;

        return new TantifyTrack
        {
            Id = $"saavn_{id}",
            Title = title,
            Artists = [new ArtistSummary($"saavn-ar-{artist.GetHashCode()}", artist)],
            Album = string.IsNullOrEmpty(albumTitle) ? null : new AlbumSummary($"saavn-al-{albumTitle.GetHashCode()}", albumTitle, artist, artworkUrl),
            Duration = TimeSpan.FromSeconds(durationSec),
            ArtworkUrl = artworkUrl,
            SourceKind = TrackSourceKind.Online,
            MetadataPluginId = "jiosaavn",
            Genre = string.IsNullOrWhiteSpace(language) ? null : language.Trim(),
            ExternalAudioId = directUrl
        };
    }

    public async Task<IReadOnlyList<TantifyTrack>> GetAlbumTracksAsync(AlbumSummary album, CancellationToken cancellationToken = default)
        => (await SearchAsync($"{album.Title} {album.ArtistName}", 20, cancellationToken)).Tracks;

    public async Task<IReadOnlyList<TantifyTrack>> GetArtistTopTracksAsync(ArtistSummary artist, CancellationToken cancellationToken = default)
        => (await SearchAsync(artist.Name, 20, cancellationToken)).Tracks;

    public static string? DecryptMediaUrl(string? encryptedUrl)
    {
        if (string.IsNullOrWhiteSpace(encryptedUrl)) return null;
        try
        {
            using var des = DES.Create();
            des.Mode = CipherMode.ECB;
            des.Padding = PaddingMode.PKCS7;
            using var dec = des.CreateDecryptor(DesKey, null);
            var cipher = Convert.FromBase64String(encryptedUrl.Trim());
            var plain = dec.TransformFinalBlock(cipher, 0, cipher.Length);
            var url = Encoding.UTF8.GetString(plain);
            return url.Replace("_96.mp4", "_320.mp4");
        }
        catch
        {
            return null;
        }
    }
}
