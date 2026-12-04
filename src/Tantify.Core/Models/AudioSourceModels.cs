namespace Tantify.Core.Models;

/// <summary>
/// Spotube-style abstraction describing a resolved playable audio stream
/// (either an online progressive stream URL or a local file URI).
/// </summary>
public sealed record AudioStreamOption
{
    public required string Url { get; init; }
    public required string Codec { get; init; }
    public required string Container { get; init; }
    public int BitrateKbps { get; init; }
    public required string PluginId { get; init; }
    public bool IsLocalFile { get; init; }
    public DateTimeOffset? ExpiresAt { get; init; }

    public bool IsExpired => ExpiresAt.HasValue && DateTimeOffset.UtcNow >= ExpiresAt.Value;

    public string DisplayLabel => IsLocalFile
        ? $"Local File ({Container.ToUpperInvariant()})"
        : $"{Codec.ToUpperInvariant()} • {BitrateKbps} kbps ({PluginId})";

    public string CompactLabel => IsLocalFile
        ? $"Local ({Container.ToUpperInvariant()})"
        : $"{Codec.ToUpperInvariant()} • {BitrateKbps}k";
}

public sealed record AudioMatchCandidate(
    string SourceId,
    string Title,
    string Author,
    TimeSpan Duration,
    string PluginId,
    double ConfidenceScore,
    string? ThumbnailUrl = null);

public sealed record SourcedTrack(
    TantifyTrack Track,
    IReadOnlyList<AudioStreamOption> Sources,
    AudioStreamOption SelectedSource,
    AudioMatchCandidate? MatchedCandidate = null,
    DateTimeOffset? ResolvedAt = null)
{
    public string PlayableUri => SelectedSource.Url;
    public bool IsLocal => SelectedSource.IsLocalFile;

    public string QualityBadge => SelectedSource.IsLocalFile
        ? $"LOCAL • {SelectedSource.Container.ToUpperInvariant()}"
        : $"{SelectedSource.Codec.ToUpperInvariant()} • {SelectedSource.BitrateKbps} kbps";
}

/// <summary>
/// Contract for Spotube-style audio source plugins (YouTube, Piped, custom providers).
/// </summary>
public interface IAudioSourcePlugin
{
    string Id { get; }
    string Name { get; }
    string Description { get; }
    string Version { get; }

    Task<IReadOnlyList<AudioMatchCandidate>> MatchTrackAsync(
        TantifyTrack track,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<AudioStreamOption>> ResolveStreamsAsync(
        AudioMatchCandidate candidate,
        AudioQuality preferredQuality = AudioQuality.High,
        CancellationToken cancellationToken = default);
}
