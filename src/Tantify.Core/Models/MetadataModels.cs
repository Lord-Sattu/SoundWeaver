namespace Tantify.Core.Models;

public sealed record CatalogSection(
    string Id,
    string Title,
    IReadOnlyList<TantifyTrack> Tracks,
    string? Subtitle = null);

public sealed record SearchResults(
    string Query,
    IReadOnlyList<TantifyTrack> Tracks,
    IReadOnlyList<AlbumSummary> Albums,
    IReadOnlyList<ArtistSummary> Artists)
{
    public static SearchResults Empty(string query = "") =>
        new(query, [], [], []);
}

public sealed record LyricLine(TimeSpan Timestamp, string Text);

public sealed record LyricsData(
    string TrackTitle,
    string ArtistName,
    IReadOnlyList<LyricLine> SyncedLines,
    string? PlainLyrics = null,
    string Source = "LRCLIB")
{
    public bool HasSynced => SyncedLines.Count > 0;
    public bool HasAny => HasSynced || !string.IsNullOrWhiteSpace(PlainLyrics);
}

public interface IMetadataPlugin
{
    string Id { get; }
    string Name { get; }
    string Description { get; }
    string Version { get; }

    Task<IReadOnlyList<CatalogSection>> GetHomeSectionsAsync(
        string countryCode = "in",
        CancellationToken cancellationToken = default);

    Task<SearchResults> SearchAsync(
        string query,
        int limit = 25,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TantifyTrack>> GetAlbumTracksAsync(
        AlbumSummary album,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<TantifyTrack>> GetArtistTopTracksAsync(
        ArtistSummary artist,
        CancellationToken cancellationToken = default);

    void ClearCache() { }
}

public interface IPersonalizableMetadataPlugin
{
    string CountryCode { get; set; }
    IReadOnlyList<string> SelectedLanguages { get; set; }
    IReadOnlyList<string> SelectedGenres { get; set; }
}
