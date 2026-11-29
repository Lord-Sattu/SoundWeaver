using CommunityToolkit.Mvvm.ComponentModel;
using Tantify.Core.Models;

namespace Tantify.UI.ViewModels;

public sealed partial class TrackItemViewModel : ObservableObject
{
    public TrackItemViewModel(TantifyTrack track)
    {
        Track = track;
    }

    public TantifyTrack Track { get; }
    public string Id => Track.Id;
    public string Title => Track.Title;
    public string ArtistDisplay => Track.ArtistDisplay;
    public string Subtitle => Track.Album is not null
        ? $"{Track.ArtistDisplay} • {Track.Album.Title}"
        : Track.ArtistDisplay;
    public string DurationDisplay => Track.Duration > TimeSpan.Zero ? Track.DurationDisplay : "";
    public bool IsOnline => Track.SourceKind == TrackSourceKind.Online;
    public bool IsLocal => Track.SourceKind == TrackSourceKind.Local;

    [ObservableProperty] private bool _isLiked;
    [ObservableProperty] private bool _isDownloaded;
    [ObservableProperty] private bool _isDownloading;
    [ObservableProperty] private double _downloadProgress;
    [ObservableProperty] private bool _isCurrent;
    [ObservableProperty] private bool _isPlaying;

    public string SourceBadge => IsLocal ? "LOCAL" : (IsDownloaded ? "OFFLINE" : string.Empty);
    public bool HasSourceBadge => !string.IsNullOrEmpty(SourceBadge);
    public bool CanDownload => IsOnline && !IsDownloaded && !IsDownloading;
    public string LikeIcon => IsLiked ? "♥" : "♡";

    partial void OnIsLikedChanged(bool value) => OnPropertyChanged(nameof(LikeIcon));
    partial void OnIsDownloadedChanged(bool value)
    {
        OnPropertyChanged(nameof(SourceBadge));
        OnPropertyChanged(nameof(HasSourceBadge));
        OnPropertyChanged(nameof(CanDownload));
    }
    partial void OnIsDownloadingChanged(bool value) => OnPropertyChanged(nameof(CanDownload));
}

public sealed partial class DownloadTaskViewModel : ObservableObject
{
    public DownloadTaskViewModel(DownloadTask task) => Update(task);

    public DownloadTask Task { get; private set; } = null!;
    public string Id => Task.Id;
    public string Title => Task.Track.Title;
    public string Artist => Task.Track.ArtistDisplay;

    [ObservableProperty] private DownloadStatus _status;
    [ObservableProperty] private double _progress;
    [ObservableProperty] private string _statusText = string.Empty;
    [ObservableProperty] private bool _isActive;
    [ObservableProperty] private bool _canRetry;

    public void Update(DownloadTask task)
    {
        Task = task;
        Status = task.Status;
        Progress = task.Progress * 100.0;
        IsActive = task.IsActive;
        CanRetry = task.Status == DownloadStatus.Failed;
        StatusText = task.Status switch
        {
            DownloadStatus.Queued => "Queued...",
            DownloadStatus.Resolving => "Resolving stream...",
            DownloadStatus.Downloading => $"{task.Progress * 100:F0}% • {Core.Utilities.Formatters.FormatBytes(task.BytesReceived)}",
            DownloadStatus.Completed => "Saved offline",
            DownloadStatus.Failed => $"Failed: {task.ErrorMessage}",
            DownloadStatus.Cancelled => "Cancelled",
            _ => ""
        };
    }
}

public sealed class CatalogSectionViewModel
{
    public CatalogSectionViewModel(string id, string title, string? subtitle, IReadOnlyList<TrackItemViewModel> tracks)
    {
        Id = id;
        Title = title;
        Subtitle = subtitle;
        Tracks = tracks;
    }

    public string Id { get; }
    public string Title { get; }
    public string? Subtitle { get; }
    public IReadOnlyList<TrackItemViewModel> Tracks { get; }
    public IReadOnlyList<TantifyTrack> RawTracks => Tracks.Select(t => t.Track).ToList();
}

public sealed partial class PlaylistViewModel : ObservableObject
{
    public PlaylistViewModel(TantifyPlaylist playlist, IReadOnlyList<TrackItemViewModel> tracks)
    {
        Playlist = playlist;
        Tracks = tracks;
    }

    public TantifyPlaylist Playlist { get; }
    public string Id => Playlist.Id;
    public string Name => Playlist.Name;
    public string TrackCountText => $"{Tracks.Count} track{(Tracks.Count == 1 ? "" : "s")}";
    public TantifyTrack? CoverTrack => Tracks.FirstOrDefault()?.Track;
    public IReadOnlyList<TrackItemViewModel> Tracks { get; }
    public IReadOnlyList<TantifyTrack> RawTracks => Tracks.Select(t => t.Track).ToList();
}

public sealed partial class LyricLineViewModel : ObservableObject
{
    public LyricLineViewModel(LyricLine line) => Line = line;
    public LyricLine Line { get; }
    public string Text => Line.Text;
    public TimeSpan Timestamp => Line.Timestamp;
    [ObservableProperty] private bool _isActive;
}
