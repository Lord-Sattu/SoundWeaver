namespace Tantify.Core.Models;

public enum DownloadStatus
{
    Queued,
    Resolving,
    Downloading,
    Completed,
    Failed,
    Cancelled
}

public sealed record DownloadTask
{
    public required string Id { get; init; }
    public required TantifyTrack Track { get; init; }
    public DownloadStatus Status { get; init; } = DownloadStatus.Queued;
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public double Progress { get; init; }
    public long BytesReceived { get; init; }
    public long TotalBytes { get; init; }
    public string? OutputPath { get; init; }
    public string? ErrorMessage { get; init; }

    public bool IsActive => Status is DownloadStatus.Queued
        or DownloadStatus.Resolving
        or DownloadStatus.Downloading;
}

public enum AppThemeMode
{
    System,
    Dark,
    Light
}

public enum AppIconPreset
{
    Adaptive,
    RoundedSquare,
    Circle,
    Square
}

public sealed record UserPreferences
{
    public AppThemeMode ThemeMode { get; init; } = AppThemeMode.System;
    public AppIconPreset IconPreset { get; init; } = AppIconPreset.Adaptive;
    public bool AmoledBlack { get; init; }
    public bool SyncAccentWithSystem { get; init; }
    public string AccentColorHex { get; init; } = "#9366FF";
    public AudioQuality StreamingQuality { get; init; } = AudioQuality.High;
    public AudioQuality DownloadQuality { get; init; } = AudioQuality.Lossless;
    public string ActiveMetadataPluginId { get; init; } = "jiosaavn";
    public string ActiveAudioPluginId { get; init; } = "youtube-explode";
    public string PipedInstanceUrl { get; init; } = "https://pipedapi.adminforge.de";
    public string InvidiousInstanceUrl { get; init; } = "https://inv.nadeko.net";
    public string? DownloadDirectory { get; init; }
    public IReadOnlyList<string> LocalMusicFolders { get; init; } = [];
    public int MinLocalAudioDurationSeconds { get; init; } = 0;
    public int MinLocalAudioSizeKb { get; init; } = 20;
    public bool PreferOfflineFiles { get; init; } = true;
    public bool AutoplaySimilarMusic { get; init; } = true;
    public bool HasCompletedInitialLocalScan { get; init; }
    public double Volume { get; init; } = 0.85;
    public AudioEffectsSettings AudioEffects { get; init; } = new();
    public string CountryCode { get; init; } = GetDefaultCountryCode();
    public IReadOnlyList<string> SelectedLanguages { get; init; } = ["hindi", "english", "punjabi"];
    public IReadOnlyList<string> SelectedGenres { get; init; } = ["Bollywood", "Pop", "Punjabi", "Indie"];

    public static string GetDefaultCountryCode()
    {
        try
        {
            var region = System.Globalization.RegionInfo.CurrentRegion;
            return !string.IsNullOrWhiteSpace(region.TwoLetterISORegionName)
                ? region.TwoLetterISORegionName.ToLowerInvariant()
                : "in";
        }
        catch
        {
            return "in";
        }
    }
}
