namespace Tantify.Core.Models;

public enum TrackSourceKind
{
    Online,
    Local,
    Downloaded
}

public enum AudioQuality
{
    Low = 96,
    Standard = 160,
    High = 320,
    Lossless = 999
}

public sealed record ArtistSummary(
    string Id,
    string Name,
    string? ImageUrl = null);

public sealed record AlbumSummary(
    string Id,
    string Title,
    string? ArtistName = null,
    string? CoverUrl = null,
    int? ReleaseYear = null);

public sealed record TantifyTrack
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public IReadOnlyList<ArtistSummary> Artists { get; init; } = [];
    public TimeSpan Duration { get; init; }
    public AlbumSummary? Album { get; init; }
    public string? ArtworkUrl { get; init; }
    public string? LocalPath { get; init; }
    public TrackSourceKind SourceKind { get; init; } = TrackSourceKind.Online;
    public string MetadataPluginId { get; init; } = "itunes-deezer";
    public string? ExternalAudioId { get; init; }
    public string? Isrc { get; init; }
    public bool Explicit { get; init; }
    public string? Genre { get; init; }

    public string ArtistDisplay => Artists.Count == 0
        ? "Unknown Artist"
        : string.Join(", ", Artists.Select(a => a.Name));

    public string SearchQuery => Artists.Count > 0
        ? $"{Title} {Artists[0].Name}".Trim()
        : Title.Trim();

    public bool IsPlayableOffline =>
        !string.IsNullOrWhiteSpace(LocalPath) &&
        (SourceKind == TrackSourceKind.Local || SourceKind == TrackSourceKind.Downloaded);

    public string DurationDisplay => Utilities.Formatters.FormatDuration(Duration);
}

public sealed record TantifyPlaylist
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Description { get; init; } = string.Empty;
    public string? CoverUrl { get; init; }
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public IReadOnlyList<TantifyTrack> Tracks { get; init; } = [];
}
