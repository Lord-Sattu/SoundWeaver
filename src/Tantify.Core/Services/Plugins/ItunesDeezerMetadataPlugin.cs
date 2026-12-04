using System.Text.Json;
using Tantify.Core.Models;

namespace Tantify.Core.Services.Plugins;

/// <summary>
/// Keyless public catalog metadata plugin powered by Deezer Charts/Search and iTunes Search API.
/// Mirrors Spotube's separation of metadata discovery from audio stream resolution.
/// </summary>
public sealed class ItunesDeezerMetadataPlugin : IMetadataPlugin
{
    private readonly HttpClient _http;

    public ItunesDeezerMetadataPlugin(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public string Id => "itunes-deezer";
    public string Name => "Deezer + iTunes Catalog";
    public string Description => "Keyless public catalog metadata with charts, albums, artists & high-res artwork.";
    public string Version => "1.0.0";

    public async Task<IReadOnlyList<CatalogSection>> GetHomeSectionsAsync(
        string countryCode = "in",
        CancellationToken cancellationToken = default)
    {
        var code = string.IsNullOrWhiteSpace(countryCode) ? "in" : countryCode.Trim().ToLowerInvariant();
        var countryName = AppleRssMetadataPlugin.GetCountryName(code);
        var sections = new List<CatalogSection>();

        // 1. Regional Apple Music Top Songs RSS
        try
        {
            using var rssDoc = await GetJsonAsync(
                $"https://rss.applemarketingtools.com/api/v2/{code}/music/most-played/25/songs.json",
                cancellationToken);
            if (rssDoc?.RootElement.TryGetProperty("feed", out var feed) == true &&
                feed.TryGetProperty("results", out var results) == true &&
                results.ValueKind == JsonValueKind.Array)
            {
                var tracks = new List<TantifyTrack>();
                foreach (var item in results.EnumerateArray())
                {
                    var id = item.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? "" : "";
                    var name = item.TryGetProperty("name", out var nEl) ? nEl.GetString() ?? "" : "";
                    var artist = item.TryGetProperty("artistName", out var aEl) ? aEl.GetString() ?? "Unknown" : "Unknown";
                    var art = item.TryGetProperty("artworkUrl100", out var artEl)
                        ? artEl.GetString()?.Replace("100x100bb", "600x600bb", StringComparison.Ordinal)
                        : null;
                    if (!string.IsNullOrEmpty(name))
                    {
                        tracks.Add(new TantifyTrack
                        {
                            Id = $"apple-{id}",
                            Title = name,
                            Artists = [new ArtistSummary($"apple-ar-{artist.GetHashCode()}", artist)],
                            ArtworkUrl = art,
                            MetadataPluginId = Id
                        });
                    }
                }
                if (tracks.Count > 0)
                {
                    sections.Add(new CatalogSection($"top-charts-{code}", $"Top 25 Songs - {countryName}", tracks, $"Trending right now in {countryName}"));
                }
            }
        }
        catch { }

        // 2. Global Deezer Charts Fallback
        if (sections.Count == 0)
        {
            try
            {
                using var jsonDoc = await GetJsonAsync("https://api.deezer.com/chart/0/tracks?limit=25", cancellationToken);
                if (jsonDoc?.RootElement.TryGetProperty("data", out var data) == true &&
                    data.ValueKind == JsonValueKind.Array)
                {
                    var tracks = data.EnumerateArray().Select(MapDeezerTrack).Where(t => !string.IsNullOrEmpty(t.Title)).ToList();
                    if (tracks.Count > 0)
                    {
                        sections.Add(new CatalogSection("global-charts", "Global Top Charts", tracks, "Trending worldwide right now"));
                    }
                }
            }
            catch { }
        }

        // 3. Country-tailored curated sections
        var curated = code switch
        {
            "in" => new (string Id, string Title, string Subtitle, string Query)[]
            {
                ("bollywood-hits", "Bollywood & Hindi Hits", "Top trending Hindi & Bollywood chartbusters", "bollywood hits 2026"),
                ("punjabi-hits", "Punjabi Wave", "High voltage Punjabi hits & urban folk", "punjabi top hits"),
                ("indie-india", "Indian Indie Discovery", "Fresh acoustic & indie sounds from India", "indian indie chill")
            },
            "gb" => new[]
            {
                ("uk-chart", "UK Chart Hits", "Top trending across the UK", "uk top hits"),
                ("uk-indie", "British Indie & Alt", "Essential British alternative rock", "british indie essentials"),
                ("uk-urban", "UK Rap & Drill", "Trending tracks from the UK scene", "uk drill rap")
            },
            _ => new[]
            {
                ("pop-top", "Pop Essentials", "Worldwide chart-topping pop hits", "pop essentials"),
                ("electronic-focus", "Late Night Electronic", "Ambient, synthwave & electronic grooves", "synthwave electronic"),
                ("indie-chill", "Indie & Chill Mix", "Fresh acoustic & indie favorites", "indie chill")
            }
        };

        foreach (var (id, title, subtitle, query) in curated)
        {
            try
            {
                var tracks = await SearchItunesTracksAsync(query, 14, cancellationToken);
                if (tracks.Count > 0)
                {
                    sections.Add(new CatalogSection(id, title, tracks, subtitle));
                }
            }
            catch { }
        }

        return sections;
    }

    public async Task<SearchResults> SearchAsync(string query, int limit = 25, CancellationToken cancellationToken = default)
    {
        var trimmed = query.Trim();
        if (string.IsNullOrEmpty(trimmed)) return SearchResults.Empty();

        var encoded = Uri.EscapeDataString(trimmed);
        var tracks = new List<TantifyTrack>();
        var albums = new List<AlbumSummary>();
        var artists = new List<ArtistSummary>();

        try
        {
            var tTask = GetJsonAsync($"https://api.deezer.com/search/track?q={encoded}&limit={limit}", cancellationToken);
            var alTask = GetJsonAsync($"https://api.deezer.com/search/album?q={encoded}&limit=12", cancellationToken);
            var arTask = GetJsonAsync($"https://api.deezer.com/search/artist?q={encoded}&limit=12", cancellationToken);
            await Task.WhenAll(tTask, alTask, arTask);

            if (tTask.Result?.RootElement.TryGetProperty("data", out var tData) == true)
                tracks.AddRange(tData.EnumerateArray().Select(MapDeezerTrack));
            if (alTask.Result?.RootElement.TryGetProperty("data", out var alData) == true)
                albums.AddRange(alData.EnumerateArray().Select(MapDeezerAlbum));
            if (arTask.Result?.RootElement.TryGetProperty("data", out var arData) == true)
                artists.AddRange(arData.EnumerateArray().Select(MapDeezerArtist));

            tTask.Result?.Dispose();
            alTask.Result?.Dispose();
            arTask.Result?.Dispose();
        }
        catch { }

        if (tracks.Count == 0)
        {
            tracks.AddRange(await SearchItunesTracksAsync(trimmed, limit, cancellationToken));
        }

        return new SearchResults(trimmed, tracks, albums, artists);
    }

    public async Task<IReadOnlyList<TantifyTrack>> GetAlbumTracksAsync(AlbumSummary album, CancellationToken cancellationToken = default)
    {
        if (album.Id.StartsWith("dz-album-", StringComparison.Ordinal))
        {
            var rawId = album.Id["dz-album-".Length..];
            using var doc = await GetJsonAsync($"https://api.deezer.com/album/{rawId}/tracks", cancellationToken);
            if (doc?.RootElement.TryGetProperty("data", out var data) == true)
            {
                return data.EnumerateArray()
                    .Select(el =>
                    {
                        var mapped = MapDeezerTrack(el);
                        return mapped with { Album = album, ArtworkUrl = mapped.ArtworkUrl ?? album.CoverUrl };
                    })
                    .ToList();
            }
        }
        return await SearchItunesTracksAsync($"{album.Title} {album.ArtistName}", 20, cancellationToken);
    }

    public async Task<IReadOnlyList<TantifyTrack>> GetArtistTopTracksAsync(ArtistSummary artist, CancellationToken cancellationToken = default)
    {
        if (artist.Id.StartsWith("dz-artist-", StringComparison.Ordinal))
        {
            var rawId = artist.Id["dz-artist-".Length..];
            using var doc = await GetJsonAsync($"https://api.deezer.com/artist/{rawId}/top?limit=25", cancellationToken);
            if (doc?.RootElement.TryGetProperty("data", out var data) == true)
            {
                return data.EnumerateArray().Select(MapDeezerTrack).ToList();
            }
        }
        return await SearchItunesTracksAsync(artist.Name, 20, cancellationToken);
    }

    private async Task<List<TantifyTrack>> SearchItunesTracksAsync(string term, int limit, CancellationToken ct)
    {
        var encoded = Uri.EscapeDataString(term);
        using var doc = await GetJsonAsync($"https://itunes.apple.com/search?term={encoded}&entity=song&limit={limit}", ct);
        var list = new List<TantifyTrack>();
        if (doc?.RootElement.TryGetProperty("results", out var results) != true ||
            results.ValueKind != JsonValueKind.Array)
            return list;

        foreach (var item in results.EnumerateArray())
        {
            var rawArt = GetString(item, "artworkUrl100");
            var hiResArt = rawArt?.Replace("100x100bb", "600x600bb", StringComparison.Ordinal);
            var trackId = GetRawId(item, "trackId");
            var artistId = GetRawId(item, "artistId");
            var albumId = GetRawId(item, "collectionId");
            var artistName = GetString(item, "artistName") ?? "Unknown Artist";
            var millis = item.TryGetProperty("trackTimeMillis", out var msEl) && msEl.TryGetInt64(out var ms) ? ms : 0;

            list.Add(new TantifyTrack
            {
                Id = $"itunes-{trackId}",
                Title = GetString(item, "trackName") ?? "Unknown Track",
                Artists = [new ArtistSummary($"itunes-artist-{artistId}", artistName)],
                Duration = TimeSpan.FromMilliseconds(millis),
                Album = new AlbumSummary($"itunes-album-{albumId}", GetString(item, "collectionName") ?? "Single", artistName, hiResArt),
                ArtworkUrl = hiResArt,
                SourceKind = TrackSourceKind.Online,
                MetadataPluginId = Id,
                Genre = GetString(item, "primaryGenreName"),
                Explicit = GetString(item, "trackExplicitness") == "explicit"
            });
        }
        return list;
    }

    public async Task<string?> GetDeezerArtistIdAsync(string artistName, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(artistName)) return null;
        try
        {
            var encoded = Uri.EscapeDataString(artistName.Trim());
            using var doc = await GetJsonAsync($"https://api.deezer.com/search/artist?q={encoded}&limit=1", ct);
            if (doc?.RootElement.TryGetProperty("data", out var data) == true &&
                data.ValueKind == JsonValueKind.Array &&
                data.GetArrayLength() > 0)
            {
                return GetRawId(data[0], "id");
            }
        }
        catch { }
        return null;
    }

    public async Task<IReadOnlyList<TantifyTrack>> GetArtistRadioTracksAsync(string artistName, int limit = 25, CancellationToken ct = default)
    {
        try
        {
            var rawId = await GetDeezerArtistIdAsync(artistName, ct);
            if (string.IsNullOrWhiteSpace(rawId)) return [];

            using var doc = await GetJsonAsync($"https://api.deezer.com/artist/{rawId}/radio?limit={limit}", ct);
            if (doc?.RootElement.TryGetProperty("data", out var data) == true &&
                data.ValueKind == JsonValueKind.Array)
            {
                return data.EnumerateArray().Select(MapDeezerTrack).ToList();
            }
        }
        catch { }
        return [];
    }

    public async Task<IReadOnlyList<ArtistSummary>> GetRelatedArtistsAsync(string artistName, int limit = 8, CancellationToken ct = default)
    {
        try
        {
            var rawId = await GetDeezerArtistIdAsync(artistName, ct);
            if (string.IsNullOrWhiteSpace(rawId)) return [];

            using var doc = await GetJsonAsync($"https://api.deezer.com/artist/{rawId}/related?limit={limit}", ct);
            if (doc?.RootElement.TryGetProperty("data", out var data) == true &&
                data.ValueKind == JsonValueKind.Array)
            {
                return data.EnumerateArray().Select(MapDeezerArtist).ToList();
            }
        }
        catch { }
        return [];
    }

    public async Task<string?> GetTrackGenreAsync(string trackTitle, string artistName, CancellationToken ct = default)
    {
        try
        {
            var query = $"{trackTitle} {artistName}".Trim();
            var encoded = Uri.EscapeDataString(query);
            using var doc = await GetJsonAsync($"https://itunes.apple.com/search?term={encoded}&entity=song&limit=1", ct);
            if (doc?.RootElement.TryGetProperty("results", out var results) == true &&
                results.ValueKind == JsonValueKind.Array &&
                results.GetArrayLength() > 0)
            {
                return GetString(results[0], "primaryGenreName");
            }
        }
        catch { }
        return null;
    }

    private async Task<JsonDocument?> GetJsonAsync(string url, CancellationToken ct)
    {
        using var resp = await _http.GetAsync(url, ct);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(ct);
        return await JsonDocument.ParseAsync(stream, cancellationToken: ct);
    }

    private TantifyTrack MapDeezerTrack(JsonElement el)
    {
        var artists = new List<ArtistSummary>();
        if (el.TryGetProperty("artist", out var artistEl) && artistEl.ValueKind == JsonValueKind.Object)
            artists.Add(MapDeezerArtist(artistEl));

        AlbumSummary? album = null;
        if (el.TryGetProperty("album", out var albumEl) && albumEl.ValueKind == JsonValueKind.Object)
            album = MapDeezerAlbum(albumEl);

        var sec = el.TryGetProperty("duration", out var dEl) && dEl.TryGetInt32(out var d) ? d : 0;
        return new TantifyTrack
        {
            Id = $"dz-track-{GetRawId(el, "id")}",
            Title = GetString(el, "title") ?? "Unknown Track",
            Artists = artists,
            Duration = TimeSpan.FromSeconds(sec),
            Album = album,
            ArtworkUrl = album?.CoverUrl,
            SourceKind = TrackSourceKind.Online,
            MetadataPluginId = Id,
            Isrc = GetString(el, "isrc"),
            Explicit = el.TryGetProperty("explicit_lyrics", out var expEl) && expEl.ValueKind == JsonValueKind.True
        };
    }

    private static AlbumSummary MapDeezerAlbum(JsonElement el)
    {
        string? artistName = null;
        if (el.TryGetProperty("artist", out var artistEl) && artistEl.ValueKind == JsonValueKind.Object)
            artistName = GetString(artistEl, "name");

        var cover = GetString(el, "cover_xl") ?? GetString(el, "cover_big") ?? GetString(el, "cover_medium");
        return new AlbumSummary($"dz-album-{GetRawId(el, "id")}", GetString(el, "title") ?? "Unknown Album", artistName, cover);
    }

    private static ArtistSummary MapDeezerArtist(JsonElement el)
    {
        var img = GetString(el, "picture_xl") ?? GetString(el, "picture_big") ?? GetString(el, "picture_medium");
        return new ArtistSummary($"dz-artist-{GetRawId(el, "id")}", GetString(el, "name") ?? "Unknown Artist", img);
    }

    private static string? GetString(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static string GetRawId(JsonElement el, string prop)
        => el.TryGetProperty(prop, out var v) ? v.ToString() : Guid.NewGuid().ToString("N");
}
