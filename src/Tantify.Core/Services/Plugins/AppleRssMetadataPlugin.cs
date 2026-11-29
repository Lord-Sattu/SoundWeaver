using System.Text.Json;
using Tantify.Core.Models;

namespace Tantify.Core.Services.Plugins;

/// <summary>
/// Apple Music Top Charts RSS + iTunes Search Metadata Catalog Plugin.
/// </summary>
public sealed class AppleRssMetadataPlugin : IMetadataPlugin
{
    private readonly HttpClient _http;

    public AppleRssMetadataPlugin(HttpClient? httpClient = null)
    {
        _http = httpClient ?? new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
    }

    public string Id => "apple-rss";
    public string Name => "Apple Charts + iTunes";
    public string Description => "Apple Music RSS Top Charts paired with iTunes Search catalog metadata.";
    public string Version => "1.0.0";

    public async Task<IReadOnlyList<CatalogSection>> GetHomeSectionsAsync(
        string countryCode = "in",
        CancellationToken cancellationToken = default)
    {
        var code = string.IsNullOrWhiteSpace(countryCode) ? "in" : countryCode.Trim().ToLowerInvariant();
        var countryName = GetCountryName(code);
        var sections = new List<CatalogSection>();

        try
        {
            using var resp = await _http.GetAsync(
                $"https://rss.applemarketingtools.com/api/v2/{code}/music/most-played/25/songs.json",
                cancellationToken);
            resp.EnsureSuccessStatusCode();
            await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
            using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

            if (doc.RootElement.TryGetProperty("feed", out var feed) &&
                feed.TryGetProperty("results", out var results) &&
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
                    sections.Add(new CatalogSection($"apple-top-{code}", $"Top 25 Songs - {countryName}", tracks, $"Trending right now in {countryName}"));
            }
        }
        catch { }

        var curated = code switch
        {
            "in" => new (string Id, string Title, string Subtitle, string Query)[]
            {
                ("apple-bollywood", "Bollywood & Hindi Hits", "Top trending Hindi & Bollywood chartbusters", "bollywood hits 2026"),
                ("apple-punjabi", "Punjabi Wave", "High voltage Punjabi hits & urban folk", "punjabi top hits"),
                ("apple-indie-in", "Indian Indie Chill", "Fresh acoustic & independent sounds from India", "indian indie chill")
            },
            "gb" => new[]
            {
                ("apple-uk-top", "UK Chart Essentials", "The biggest hits across the UK", "uk top hits"),
                ("apple-uk-indie", "British Indie & Alt", "Alternative rock and indie staples", "british indie essentials"),
                ("apple-uk-rap", "UK Rap & Grime", "Essential UK urban sounds", "uk drill rap")
            },
            _ => new[]
            {
                ("apple-pop", "Pop Essentials", "Worldwide chart-topping pop hits", "pop essentials"),
                ("apple-focus", "Focus & Study", "Calm instrumental & ambient beats", "ambient instrumental"),
                ("apple-hiphop", "Hip-Hop Heavy Rotation", "Essential hip-hop & R&B bangers", "hip hop essentials")
            }
        };

        foreach (var (id, title, sub, q) in curated)
        {
            try
            {
                var res = await SearchAsync(q, 12, cancellationToken);
                if (res.Tracks.Count > 0)
                    sections.Add(new CatalogSection(id, title, res.Tracks, sub));
            }
            catch { }
        }
        return sections;
    }

    public static string GetCountryName(string code) => code switch
    {
        "in" => "India",
        "us" => "United States",
        "gb" => "United Kingdom",
        "ca" => "Canada",
        "au" => "Australia",
        "de" => "Germany",
        "fr" => "France",
        "jp" => "Japan",
        "br" => "Brazil",
        _ => code.ToUpperInvariant()
    };

    public async Task<SearchResults> SearchAsync(string query, int limit = 25, CancellationToken cancellationToken = default)
    {
        var encoded = Uri.EscapeDataString(query.Trim());
        if (string.IsNullOrEmpty(encoded)) return SearchResults.Empty();

        using var resp = await _http.GetAsync(
            $"https://itunes.apple.com/search?term={encoded}&entity=song&limit={limit}",
            cancellationToken);
        resp.EnsureSuccessStatusCode();
        await using var stream = await resp.Content.ReadAsStreamAsync(cancellationToken);
        using var doc = await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);

        var tracks = new List<TantifyTrack>();
        if (doc.RootElement.TryGetProperty("results", out var results) && results.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in results.EnumerateArray())
            {
                var trackId = item.TryGetProperty("trackId", out var tId) ? tId.ToString() : Guid.NewGuid().ToString("N");
                var title = item.TryGetProperty("trackName", out var tn) ? tn.GetString() ?? "Track" : "Track";
                var artist = item.TryGetProperty("artistName", out var an) ? an.GetString() ?? "Artist" : "Artist";
                var album = item.TryGetProperty("collectionName", out var cn) ? cn.GetString() ?? "Single" : "Single";
                var art = item.TryGetProperty("artworkUrl100", out var ar)
                    ? ar.GetString()?.Replace("100x100bb", "600x600bb", StringComparison.Ordinal)
                    : null;
                var ms = item.TryGetProperty("trackTimeMillis", out var msEl) && msEl.TryGetInt64(out var m) ? m : 0;

                tracks.Add(new TantifyTrack
                {
                    Id = $"itunes-{trackId}",
                    Title = title,
                    Artists = [new ArtistSummary($"itunes-ar-{artist.GetHashCode()}", artist)],
                    Duration = TimeSpan.FromMilliseconds(ms),
                    Album = new AlbumSummary($"itunes-al-{album.GetHashCode()}", album, artist, art),
                    ArtworkUrl = art,
                    MetadataPluginId = Id
                });
            }
        }
        return new SearchResults(query, tracks, [], []);
    }

    public async Task<IReadOnlyList<TantifyTrack>> GetAlbumTracksAsync(AlbumSummary album, CancellationToken cancellationToken = default)
        => (await SearchAsync($"{album.Title} {album.ArtistName}", 20, cancellationToken)).Tracks;

    public async Task<IReadOnlyList<TantifyTrack>> GetArtistTopTracksAsync(ArtistSummary artist, CancellationToken cancellationToken = default)
        => (await SearchAsync(artist.Name, 20, cancellationToken)).Tracks;
}
