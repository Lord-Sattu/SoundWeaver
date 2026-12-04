using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Tantify.Core.Models;
using Tantify.UI.ViewModels;

namespace Tantify.UI.Controls;

public partial class TrackRowView : UserControl
{
    public TrackRowView()
    {
        InitializeComponent();
    }

    private MainViewModel? FindMainVm()
        => this.FindAncestorOfType<Views.MainView>()?.DataContext as MainViewModel;

    private void OnPlayClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TrackItemViewModel item)
            _ = FindMainVm()?.PlayTrackCommand.ExecuteAsync(item);
    }

    private static MenuFlyout? _sharedFlyout;
    private static MenuItem? _sharedDeleteItem;
    private static WeakReference<TrackRowView>? _activeRow;

    private void OnMenuClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control anchor || DataContext is not TrackItemViewModel item)
            return;

        _activeRow = new WeakReference<TrackRowView>(this);
        if (_sharedFlyout is null)
        {
            static TrackRowView? CurrentRow()
                => _activeRow is not null && _activeRow.TryGetTarget(out var r) ? r : null;

            var playNext = new MenuItem { Header = "Play Next" };
            playNext.Click += (s, args) => CurrentRow()?.OnPlayNextClicked(s, args);

            var addQueue = new MenuItem { Header = "Add to Queue" };
            addQueue.Click += (s, args) => CurrentRow()?.OnAddQueueClicked(s, args);

            var download = new MenuItem { Header = "Download Offline" };
            download.Click += (s, args) => CurrentRow()?.OnDownloadClicked(s, args);

            var favorite = new MenuItem { Header = "Favorite" };
            favorite.Click += (s, args) => CurrentRow()?.OnLikeClicked(s, args);

            var addPlaylist = new MenuItem { Header = "Add to Playlist" };
            addPlaylist.Click += (s, args) => CurrentRow()?.OnAddPlaylistClicked(s, args);

            var share = new MenuItem { Header = "Share" };
            share.Click += (s, args) => CurrentRow()?.OnShareClicked(s, args);

            _sharedDeleteItem = new MenuItem { Header = "Delete" };
            _sharedDeleteItem.Click += (s, args) => CurrentRow()?.OnDeleteClicked(s, args);

            _sharedFlyout = new MenuFlyout
            {
                Placement = PlacementMode.BottomEdgeAlignedRight,
                Items = { playNext, addQueue, download, favorite, addPlaylist, share, _sharedDeleteItem }
            };
        }

        if (_sharedDeleteItem is not null)
        {
            _sharedDeleteItem.IsVisible = item.IsDownloaded ||
                item.Track.SourceKind is TrackSourceKind.Downloaded or TrackSourceKind.Local;
        }

        _sharedFlyout.ShowAt(anchor);
    }

    private void OnShareClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TrackItemViewModel item)
            _ = FindMainVm()?.ShareTrackCommand.ExecuteAsync(item);
    }

    private void OnDeleteClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TrackItemViewModel item)
            _ = FindMainVm()?.DeleteTrackCommand.ExecuteAsync(item);
    }

    private void OnLikeClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TrackItemViewModel item)
            _ = FindMainVm()?.ToggleLikeCommand.ExecuteAsync(item);
    }

    private void OnDownloadClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TrackItemViewModel item)
            _ = FindMainVm()?.EnqueueDownloadCommand.ExecuteAsync(item);
    }

    private void OnPlayNextClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TrackItemViewModel item)
            FindMainVm()?.PlayNextInQueueCommand.Execute(item);
    }

    private void OnAddQueueClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TrackItemViewModel item)
            FindMainVm()?.AddToQueueCommand.Execute(item);
    }

    private void OnAddPlaylistClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TrackItemViewModel item)
            FindMainVm()?.OpenPlaylistPickerCommand.Execute(item);
    }
}
