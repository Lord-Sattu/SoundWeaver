using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tantify.Core.Models;
using Tantify.UI.Services;
using Tantify.UI.ViewModels;

namespace Tantify.UI.Views;

public partial class HomeView : UserControl
{
    private Avalonia.Point? _touchStart;
    private DateTime _touchTime;
    private Visual? _touchSource;
    private bool _canPullToRefresh;
    private DispatcherTimer? _pullResetTimer;
    private readonly TranslateTransform _pullContentTransform = new();
    private readonly TranslateTransform _pullBannerTranslate = new();
    private readonly ScaleTransform _pullBannerScale = new(0.9, 0.9);
    private readonly RotateTransform _pullIconRotate = new();
    private MainViewModel? _boundVm;
    private int _lastTabIndex;
    private const double TriggerPullDelta = 125.0;
    private const double MaxPullVisualY = 148.0;

    public HomeView()
    {
        InitializeComponent();
        PullContentHost.RenderTransform = _pullContentTransform;
        PullRefreshBanner.RenderTransform = new TransformGroup
        {
            Children = { _pullBannerTranslate, _pullBannerScale }
        };
        PullRefreshIcon.RenderTransform = _pullIconRotate;
        DataContextChanged += OnHomeDataContextChanged;
        AddHandler(InputElement.PointerPressedEvent, OnTunnelPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(InputElement.PointerMovedEvent, OnTunnelPointerMoved, RoutingStrategies.Tunnel);
        AddHandler(InputElement.PointerReleasedEvent, OnTunnelPointerReleased, RoutingStrategies.Tunnel);
        AddHandler(InputElement.PointerCaptureLostEvent, OnTunnelPointerCaptureLost, RoutingStrategies.Tunnel);
    }

    private void OnHomeDataContextChanged(object? sender, EventArgs e)
    {
        if (_boundVm is not null)
            _boundVm.PropertyChanged -= OnMainVmPropertyChanged;

        _boundVm = MainVm;
        if (_boundVm is not null)
        {
            _lastTabIndex = _boundVm.HomeTabIndex;
            _boundVm.PropertyChanged += OnMainVmPropertyChanged;
        }
    }

    private void OnMainVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_boundVm is null) return;

        if (e.PropertyName == nameof(MainViewModel.HomeTabIndex))
        {
            var next = _boundVm.HomeTabIndex;
            var offsetX = next >= _lastTabIndex ? 18.0 : -18.0;
            _lastTabIndex = next;

            Visual? target = next switch
            {
                0 => TabHomePane,
                1 => TabPlaylistsPane,
                2 => TabDownloadedPane,
                3 => TabLocalPane,
                4 => TabSettingsPane,
                _ => null
            };
            UiAnimations.SlideFadeIn(target, offsetX: offsetX, offsetY: 0, durationMs: 180, startOpacity: 0.85);
            if (HomeScrollViewer is not null)
                HomeScrollViewer.Offset = new Vector(0, 0);
        }
        else if (e.PropertyName == nameof(MainViewModel.IsHomeSearchOpen) && _boundVm.IsHomeSearchOpen)
        {
            UiAnimations.SlideFadeIn(HomeSearchDialog, offsetX: 0, offsetY: -8, durationMs: 170, startOpacity: 0.85);
        }
        else if (e.PropertyName == nameof(MainViewModel.SelectedPlaylist))
        {
            if (_boundVm.SelectedPlaylist is not null)
                UiAnimations.SlideFadeIn(PlaylistDetailPane, offsetX: 18, offsetY: 0, durationMs: 180, startOpacity: 0.85);
            else
                UiAnimations.SlideFadeIn(PlaylistGridPane, offsetX: -18, offsetY: 0, durationMs: 180, startOpacity: 0.85);
        }
    }

    private void OnTunnelPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _pullResetTimer?.Stop();
        _pullResetTimer = null;
        _touchStart = e.GetPosition(this);
        _touchTime = DateTime.UtcNow;
        _touchSource = e.Source as Visual;
        _canPullToRefresh = HomeScrollViewer is not null &&
                            HomeScrollViewer.Offset.Y <= 2.0 &&
                            MainVm is not null &&
                            MainVm.HomeTabIndex is >= 0 and <= 4 &&
                            !MainVm.IsHomeSearchOpen;
    }

    private void OnTunnelPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_canPullToRefresh || _touchStart is null) return;
        if (HomeScrollViewer is not null && HomeScrollViewer.Offset.Y > 4.0)
        {
            _canPullToRefresh = false;
            AnimatePullReset();
            return;
        }

        var cur = e.GetPosition(this);
        var dx = cur.X - _touchStart.Value.X;
        var dy = cur.Y - _touchStart.Value.Y;

        if (dy > 14 && dy > Math.Abs(dx) * 1.25)
        {
            var progress = Math.Clamp(dy / TriggerPullDelta, 0.0, 1.0);
            // Smooth rubber-band damping for deep, fluid travel
            var visualY = MaxPullVisualY * (1.0 - Math.Exp(-dy / 165.0));

            _pullContentTransform.Y = visualY;
            _pullBannerTranslate.Y = Math.Max(0, visualY * 0.28 - 4);
            var scale = 0.86 + 0.16 * progress;
            _pullBannerScale.ScaleX = scale;
            _pullBannerScale.ScaleY = scale;
            _pullIconRotate.Angle = dy * 2.2;

            PullRefreshBanner.IsVisible = true;
            PullRefreshBanner.Opacity = progress;
            PullRefreshText.Text = GetPullLabel(MainVm?.HomeTabIndex ?? 0, dy >= TriggerPullDelta);
        }
        else if (dy <= 8)
        {
            AnimatePullReset();
        }
    }

    private static string GetPullLabel(int tabIndex, bool ready) => tabIndex switch
    {
        1 => ready ? "Release to refresh playlists" : "Pull down to refresh playlists",
        2 => ready ? "Release to sync downloads" : "Pull down to sync downloads",
        3 => ready ? "Release to rescan local files" : "Pull down to rescan local files",
        4 => ready ? "Release to reload settings" : "Pull down to reload settings",
        _ => ready ? "Release to refresh feed" : "Pull down to refresh feed"
    };

    private void OnTunnelPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _touchStart = null;
        _touchSource = null;
        _canPullToRefresh = false;
        AnimatePullReset();
    }

    private void AnimatePullReset()
    {
        if (PullRefreshBanner is null) return;

        var startY = _pullContentTransform.Y;
        var startOpacity = PullRefreshBanner.Opacity;
        if (startY < 1.0 && !PullRefreshBanner.IsVisible) return;

        _pullResetTimer?.Stop();
        var animStart = DateTime.UtcNow;
        const double durationMs = 240.0;

        _pullResetTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _pullResetTimer.Tick += (_, _) =>
        {
            var t = Math.Clamp((DateTime.UtcNow - animStart).TotalMilliseconds / durationMs, 0.0, 1.0);
            var ease = 1.0 - Math.Pow(1.0 - t, 3);
            var remaining = 1.0 - ease;

            _pullContentTransform.Y = startY * remaining;
            _pullBannerTranslate.Y = Math.Max(0, (startY * remaining) * 0.28 - 4);
            PullRefreshBanner.Opacity = startOpacity * remaining;

            if (t >= 1.0)
            {
                _pullResetTimer?.Stop();
                _pullResetTimer = null;
                _pullContentTransform.Y = 0;
                _pullBannerTranslate.Y = 0;
                PullRefreshBanner.Opacity = 0;
                PullRefreshBanner.IsVisible = false;
            }
        };
        _pullResetTimer.Start();
    }

    private void OnTunnelPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_touchStart is null)
        {
            AnimatePullReset();
            return;
        }

        var end = e.GetPosition(this);
        var dx = end.X - _touchStart.Value.X;
        var dy = end.Y - _touchStart.Value.Y;
        var ms = (DateTime.UtcNow - _touchTime).TotalMilliseconds;
        var source = _touchSource;
        var canPull = _canPullToRefresh;
        _touchStart = null;
        _touchSource = null;
        _canPullToRefresh = false;
        AnimatePullReset();

        // Pull-to-refresh / Rescan gesture across tabs (0=Home, 1=Playlists, 2=Downloads, 3=Local, 4=Settings)
        if (canPull && dy >= TriggerPullDelta && dy > Math.Abs(dx) * 1.25 && (HomeScrollViewer?.Offset.Y ?? 999) <= 4.0)
        {
            switch (MainVm?.HomeTabIndex)
            {
                case 0:
                    _ = MainVm.RefreshHomeCatalogCommand.ExecuteAsync(null);
                    return;
                case 1:
                    _ = MainVm.ReloadLibraryDataCommand.ExecuteAsync(null);
                    return;
                case 2:
                    _ = MainVm.SyncSharedDownloadsAndRefreshCommand.ExecuteAsync(null);
                    return;
                case 3:
                    _ = MainVm.RescanLocalCommand.ExecuteAsync(null);
                    return;
                case 4:
                    _ = MainVm.ReloadLibraryDataCommand.ExecuteAsync(null);
                    return;
            }
        }

        if (ms > 700) return;

        // If inside a scrollable horizontal carousel on Home tab, don't hijack swipe
        if (MainVm?.HomeTabIndex == 0 && IsInScrollableHorizontalViewer(source))
        {
            return;
        }

        // Horizontal swipe: threshold 65px and predominantly horizontal
        if (Math.Abs(dx) > 65 && Math.Abs(dx) > Math.Abs(dy) * 1.3)
        {
            if (MainVm is null) return;

            if (dx < -65)
            {
                // Swipe Left -> next tab
                if (MainVm.HomeTabIndex < 4)
                {
                    MainVm.HomeTabIndex++;
                }
            }
            else if (dx > 65)
            {
                // Swipe Right -> previous tab
                if (MainVm.HomeTabIndex > 0)
                {
                    MainVm.HomeTabIndex--;
                }
            }
        }
    }

    private static bool IsInScrollableHorizontalViewer(Visual? visual)
    {
        var sv = visual?.FindAncestorOfType<ScrollViewer>();
        return sv is not null &&
               sv.HorizontalScrollBarVisibility != ScrollBarVisibility.Disabled &&
               sv.Extent.Width > sv.Viewport.Width + 15;
    }

    private MainViewModel? MainVm =>
        DataContext as MainViewModel ?? this.FindAncestorOfType<MainView>()?.DataContext as MainViewModel;

    private void OnCardPlayClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TrackItemViewModel item })
            _ = MainVm?.PlayTrackCommand.ExecuteAsync(item);
    }

    private void OnPlaySectionClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: CatalogSectionViewModel sec })
            _ = MainVm?.PlaySectionCommand.ExecuteAsync(sec);
    }

    private void OnHomeSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && MainVm is not null)
        {
            _ = MainVm.SearchFromHomeCommand.ExecuteAsync(null);
        }
        else if (e.Key == Key.Escape && MainVm is not null)
        {
            MainVm.CloseHomeSearchCommand.Execute(null);
        }
    }

    private MenuFlyout? _sharedCardFlyout;
    private MenuItem? _sharedCardDeleteItem;
    private TrackItemViewModel? _flyoutTrack;

    private void OnCardMenuClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is not Control anchor || anchor.DataContext is not TrackItemViewModel item)
            return;

        _flyoutTrack = item;
        if (_sharedCardFlyout is null)
        {
            var playNext = new MenuItem { Header = "Play Next" };
            playNext.Click += (_, _) => { if (_flyoutTrack is not null) MainVm?.PlayNextInQueueCommand.Execute(_flyoutTrack); };

            var addQueue = new MenuItem { Header = "Add to Queue" };
            addQueue.Click += (_, _) => { if (_flyoutTrack is not null) MainVm?.AddToQueueCommand.Execute(_flyoutTrack); };

            var download = new MenuItem { Header = "Download Offline" };
            download.Click += (_, _) => { if (_flyoutTrack is not null) _ = MainVm?.EnqueueDownloadCommand.ExecuteAsync(_flyoutTrack); };

            var favorite = new MenuItem { Header = "Favorite" };
            favorite.Click += (_, _) => { if (_flyoutTrack is not null) _ = MainVm?.ToggleLikeCommand.ExecuteAsync(_flyoutTrack); };

            var addPlaylist = new MenuItem { Header = "Add to Playlist" };
            addPlaylist.Click += (_, _) => { if (_flyoutTrack is not null) MainVm?.OpenPlaylistPickerCommand.Execute(_flyoutTrack); };

            var share = new MenuItem { Header = "Share" };
            share.Click += (_, _) => { if (_flyoutTrack is not null) _ = MainVm?.ShareTrackCommand.ExecuteAsync(_flyoutTrack); };

            _sharedCardDeleteItem = new MenuItem { Header = "Delete" };
            _sharedCardDeleteItem.Click += (_, _) => { if (_flyoutTrack is not null) _ = MainVm?.DeleteTrackCommand.ExecuteAsync(_flyoutTrack); };

            _sharedCardFlyout = new MenuFlyout
            {
                Placement = PlacementMode.BottomEdgeAlignedRight,
                Items = { playNext, addQueue, download, favorite, addPlaylist, share, _sharedCardDeleteItem }
            };
        }

        if (_sharedCardDeleteItem is not null)
        {
            _sharedCardDeleteItem.IsVisible = item.IsDownloaded ||
                item.Track.SourceKind is TrackSourceKind.Downloaded or TrackSourceKind.Local;
        }

        _sharedCardFlyout.ShowAt(anchor);
    }

    private static TrackItemViewModel? GetTrackFromSender(object? sender)
    {
        if (sender is MenuItem mi && mi.DataContext is TrackItemViewModel item1) return item1;
        if (sender is Control c && c.DataContext is TrackItemViewModel item2) return item2;
        return null;
    }

    private void OnPlayNextClicked(object? sender, RoutedEventArgs e)
    {
        var item = GetTrackFromSender(sender);
        if (item is not null && MainVm is not null)
            MainVm.PlayNextInQueueCommand.Execute(item);
    }

    private void OnAddQueueClicked(object? sender, RoutedEventArgs e)
    {
        var item = GetTrackFromSender(sender);
        if (item is not null && MainVm is not null)
            MainVm.AddToQueueCommand.Execute(item);
    }

    private void OnDownloadClicked(object? sender, RoutedEventArgs e)
    {
        var item = GetTrackFromSender(sender);
        if (item is not null && MainVm is not null)
            _ = MainVm.EnqueueDownloadCommand.ExecuteAsync(item);
    }

    private void OnLikeClicked(object? sender, RoutedEventArgs e)
    {
        var item = GetTrackFromSender(sender);
        if (item is not null && MainVm is not null)
            _ = MainVm.ToggleLikeCommand.ExecuteAsync(item);
    }

    private void OnAddPlaylistClicked(object? sender, RoutedEventArgs e)
    {
        var item = GetTrackFromSender(sender);
        if (item is not null && MainVm is not null)
            MainVm.OpenPlaylistPickerCommand.Execute(item);
    }

    private void OnTabHomeClicked(object? sender, RoutedEventArgs e) => MainVm?.SelectHomeTabCommand.Execute(0);
    private void OnTabPlaylistsClicked(object? sender, RoutedEventArgs e) => MainVm?.SelectHomeTabCommand.Execute(1);
    private void OnTabDownloadedClicked(object? sender, RoutedEventArgs e) => MainVm?.SelectHomeTabCommand.Execute(2);
    private void OnTabLocalFilesClicked(object? sender, RoutedEventArgs e) => MainVm?.SelectHomeTabCommand.Execute(3);
    private void OnTabSettingsClicked(object? sender, RoutedEventArgs e) => MainVm?.SelectHomeTabCommand.Execute(4);
    private void OnTabAboutClicked(object? sender, RoutedEventArgs e) => MainVm?.SelectHomeTabCommand.Execute(5);

    private void OnOpenPlaylistClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: PlaylistViewModel pl })
            MainVm?.OpenPlaylistCommand.Execute(pl);
    }

    private void OnPlayPlaylistClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: PlaylistViewModel pl })
            _ = MainVm?.PlayPlaylistCommand.ExecuteAsync(pl);
    }

    private void OnDeletePlaylistClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: PlaylistViewModel pl })
            _ = MainVm?.DeletePlaylistCommand.ExecuteAsync(pl);
    }

    private void OnBackFromPlaylistClicked(object? sender, RoutedEventArgs e)
        => MainVm?.ClosePlaylistCommand.Execute(null);

    private void OnPlaySelectedPlaylistClicked(object? sender, RoutedEventArgs e)
    {
        if (MainVm?.SelectedPlaylist is { } pl)
            _ = MainVm.PlayPlaylistCommand.ExecuteAsync(pl);
    }

    private void OnCancelDownloadClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: DownloadTaskViewModel task })
            MainVm?.CancelDownloadCommand.Execute(task);
    }

    private void OnRetryDownloadClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: DownloadTaskViewModel task })
            _ = MainVm?.RetryDownloadCommand.ExecuteAsync(task);
    }

    private void OnCancelTrackDownloadClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TrackItemViewModel item })
            MainVm?.CancelTrackDownloadCommand.Execute(item);
    }

    private void OnRemoveFolderClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: string f })
            MainVm?.RemoveLocalFolderCommand.Execute(f);
    }

    private void OnHomeViewSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (MainVm is not null && e.NewSize.Width > 0)
        {
            MainVm.IsCompactLayout = OperatingSystem.IsAndroid() || e.NewSize.Width < 820;
        }

        var grid = this.FindControl<UniformGrid>("QuickPicksGrid");
        if (grid is null) return;
        if (e.NewSize.Width < 520)
        {
            grid.Columns = 2;
        }
        else if (e.NewSize.Width < 850)
        {
            grid.Columns = 3;
        }
        else
        {
            grid.Columns = 4;
        }
    }
}
