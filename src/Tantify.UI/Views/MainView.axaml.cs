using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Tantify.UI.Services;
using Tantify.UI.ViewModels;

namespace Tantify.UI.Views;

public partial class MainView : UserControl
{
    private readonly HomeView _homeView = new();
    private SearchView? _searchView;
    private LibraryView? _libraryView;
    private SettingsView? _settingsView;
    private MainViewModel? _boundVm;
    private TopLevel? _attachedTopLevel;

    public MainView()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
        DataContextChanged += OnDataContextChanged;
        AttachedToVisualTree += OnAttachedToVisualTree;
        DetachedFromVisualTree += OnDetachedFromVisualTree;
        PageHost.Content = _homeView;
        AttachDesktopSeekSlider(DesktopBottomSeek);
    }

    private void OnAttachedToVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        _attachedTopLevel = TopLevel.GetTopLevel(this);
        if (_attachedTopLevel is not null)
        {
            _attachedTopLevel.BackRequested += OnBackRequested;
        }
    }

    private void OnDetachedFromVisualTree(object? sender, VisualTreeAttachmentEventArgs e)
    {
        if (_attachedTopLevel is not null)
        {
            _attachedTopLevel.BackRequested -= OnBackRequested;
            _attachedTopLevel = null;
        }
    }

    private void OnBackRequested(object? sender, RoutedEventArgs e)
    {
        // Android routes hardware/gesture Back through MainActivity's OnBackPressedDispatcher callback.
        if (OperatingSystem.IsAndroid())
            return;

        if (Vm is not null)
        {
            e.Handled = Vm.TryHandleBackNavigation();
        }
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void OnDataContextChanged(object? sender, EventArgs e)
    {
        if (_boundVm is not null)
            _boundVm.PropertyChanged -= OnVmPropertyChanged;

        _boundVm = Vm;
        if (_boundVm is not null)
        {
            _boundVm.PropertyChanged += OnVmPropertyChanged;
            SyncActivePage(_boundVm.SelectedNavIndex);
            UpdateModalBlur();
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_boundVm is null) return;

        if (e.PropertyName == nameof(MainViewModel.SelectedNavIndex))
        {
            SyncActivePage(_boundVm.SelectedNavIndex);
        }
        else if (e.PropertyName == nameof(MainViewModel.IsLyricsViewOpen))
        {
            UpdateModalBlur();
            if (_boundVm.IsLyricsViewOpen)
                UiAnimations.SlideFadeIn(LyricsOverlayHost, offsetX: 0, offsetY: 20, durationMs: 200, startOpacity: 0.85);
        }
        else if (e.PropertyName == nameof(MainViewModel.IsNowPlayingOpen))
        {
            UpdateModalBlur();
        }
        else if (e.PropertyName == nameof(MainViewModel.IsPlaylistPickerOpen) && _boundVm.IsPlaylistPickerOpen)
        {
            UiAnimations.FadeIn(PlaylistPickerBackdrop, 160);
            UiAnimations.ScaleFadeIn(PlaylistPickerCard, startScale: 0.94, durationMs: 190);
        }
        else if (e.PropertyName == nameof(MainViewModel.IsFolderPickerOpen) && _boundVm.IsFolderPickerOpen)
        {
            UiAnimations.FadeIn(FolderPickerBackdrop, 160);
            UiAnimations.ScaleFadeIn(FolderPickerCard, startScale: 0.94, durationMs: 190);
        }
        else if (e.PropertyName == nameof(MainViewModel.HasCurrentTrack) && _boundVm.HasCurrentTrack)
        {
            UiAnimations.SlideFadeIn(MobileMiniPlayerBar, offsetX: 0, offsetY: 16, durationMs: 200, startOpacity: 0.85);
        }
        else if (e.PropertyName == nameof(MainViewModel.IsSidePanelOpen) && _boundVm.IsSidePanelOpen)
        {
            UiAnimations.SlideFadeIn(DesktopSideDrawer, offsetX: 20, offsetY: 0, durationMs: 190, startOpacity: 0.85);
        }
    }

    private void UpdateModalBlur()
    {
        if (MainAppGrid is null) return;
        MainAppGrid.Effect = null;
    }

    private void SyncActivePage(int index)
    {
        PageHost.Content = index switch
        {
            1 => _searchView ??= new SearchView(),
            2 => _libraryView ??= new LibraryView(),
            3 => new ScrollViewer { Padding = new Thickness(16, 14, 16, 36), Content = (_settingsView ??= new SettingsView()) },
            _ => _homeView
        };
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (Vm is not null && e.NewSize.Width > 0)
            Vm.IsCompactLayout = OperatingSystem.IsAndroid() || e.NewSize.Width < 820;
    }

    private Slider? _activeDesktopSeekSlider;

    private void AttachDesktopSeekSlider(Slider? slider)
    {
        if (slider is null) return;
        slider.AddHandler(InputElement.PointerPressedEvent, OnDesktopSeekPressed, RoutingStrategies.Tunnel);
        slider.AddHandler(InputElement.PointerMovedEvent, OnDesktopSeekMoved, RoutingStrategies.Tunnel);
        slider.AddHandler(InputElement.PointerReleasedEvent, OnDesktopSeekReleased, RoutingStrategies.Tunnel);
        slider.AddHandler(InputElement.PointerCaptureLostEvent, OnDesktopSeekCaptureLost, RoutingStrategies.Tunnel);
    }

    private static double ComputeDesktopSeekSeconds(Slider slider, Point pos)
    {
        const double thumbPad = 7.0;
        var usable = Math.Max(1.0, slider.Bounds.Width - thumbPad * 2.0);
        var ratio = Math.Clamp((pos.X - thumbPad) / usable, 0.0, 1.0);
        return ratio * Math.Max(1.0, slider.Maximum);
    }

    private void OnDesktopSeekPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Slider slider && Vm is not null)
        {
            var pt = e.GetCurrentPoint(slider);
            if (!pt.Properties.IsLeftButtonPressed && e.Pointer.Type == PointerType.Mouse) return;
            if (slider.Bounds.Width > 0 && slider.Maximum > 0)
            {
                _activeDesktopSeekSlider = slider;
                e.Pointer.Capture(slider);
                e.PreventGestureRecognition();
                e.Handled = true;
                Vm.BeginScrub(ComputeDesktopSeekSeconds(slider, pt.Position));
            }
        }
    }

    private void OnDesktopSeekMoved(object? sender, PointerEventArgs e)
    {
        if (sender is Slider slider && ReferenceEquals(_activeDesktopSeekSlider, slider) && Vm is not null)
        {
            var pt = e.GetCurrentPoint(slider);
            if (slider.Bounds.Width > 0 && slider.Maximum > 0)
            {
                e.PreventGestureRecognition();
                e.Handled = true;
                Vm.UpdateScrub(ComputeDesktopSeekSeconds(slider, pt.Position));
            }
        }
    }

    private void OnDesktopSeekReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is Slider slider && ReferenceEquals(_activeDesktopSeekSlider, slider) && Vm is not null)
        {
            _activeDesktopSeekSlider = null;
            e.Pointer.Capture(null);
            e.Handled = true;
            var pt = e.GetCurrentPoint(slider);
            if (slider.Bounds.Width > 0 && slider.Maximum > 0)
            {
                Vm.CommitScrub(ComputeDesktopSeekSeconds(slider, pt.Position));
            }
            else
            {
                Vm.CancelScrub();
            }
        }
    }

    private void OnDesktopSeekCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (sender is Slider slider && ReferenceEquals(_activeDesktopSeekSlider, slider))
        {
            _activeDesktopSeekSlider = null;
            Vm?.CancelScrub();
        }
    }

    private void OnVolumeSeekPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Slider slider && Vm is not null)
        {
            var pt = e.GetCurrentPoint(slider);
            if (slider.Bounds.Width > 0)
            {
                var ratio = Math.Clamp((pt.Position.X - 7.0) / Math.Max(1.0, slider.Bounds.Width - 14.0), 0.0, 1.0);
                Vm.Volume = ratio;
            }
        }
    }

    private void OnVolumeSeekMoved(object? sender, PointerEventArgs e)
    {
        if (sender is Slider slider && Vm is not null)
        {
            var pt = e.GetCurrentPoint(slider);
            if (pt.Properties.IsLeftButtonPressed && slider.Bounds.Width > 0)
            {
                var ratio = Math.Clamp((pt.Position.X - 7.0) / Math.Max(1.0, slider.Bounds.Width - 14.0), 0.0, 1.0);
                Vm.Volume = ratio;
            }
        }
    }

    private Point? _miniTouchStart;
    private DateTime _miniTouchTime;

    private void OnMiniPlayerPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _miniTouchStart = e.GetPosition(this);
        _miniTouchTime = DateTime.UtcNow;
    }

    private void OnMiniPlayerPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_miniTouchStart is null) return;
        var end = e.GetPosition(this);
        var dx = end.X - _miniTouchStart.Value.X;
        var dy = end.Y - _miniTouchStart.Value.Y;
        var ms = (DateTime.UtcNow - _miniTouchTime).TotalMilliseconds;
        _miniTouchStart = null;

        if (ms > 850) return;

        // Swipe Up -> Open full-screen Now Playing
        if (dy < -35 && Math.Abs(dy) > Math.Abs(dx))
        {
            Vm?.OpenNowPlayingCommand.Execute(null);
            return;
        }

        // Swipe Left -> Next Track
        if (dx < -45 && Math.Abs(dx) > Math.Abs(dy))
        {
            Vm?.NextCommand.Execute(null);
            return;
        }

        // Swipe Right -> Previous Track
        if (dx > 45 && Math.Abs(dx) > Math.Abs(dy))
        {
            Vm?.PreviousCommand.Execute(null);
            return;
        }

        // Tap -> Open Now Playing
        if (Math.Abs(dx) < 14 && Math.Abs(dy) < 14)
        {
            Vm?.OpenNowPlayingCommand.Execute(null);
        }
    }

    private void OnMinimizeClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window window)
            window.WindowState = WindowState.Minimized;
        else
            Vm?.MinimizeWindowCommand.Execute(null);
    }

    private void OnMaximizeClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window window)
        {
            window.WindowState = window.WindowState == WindowState.Maximized
                ? WindowState.Normal
                : WindowState.Maximized;
        }
        else
        {
            Vm?.ToggleMaximizeWindowCommand.Execute(null);
        }
    }

    private void OnCloseClicked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window window)
            window.Close();
        else
            Vm?.CloseWindowCommand.Execute(null);
    }

    private void OnNavHome(object? sender, RoutedEventArgs e) => Vm?.SelectNavCommand.Execute(0);
    private void OnNavSearch(object? sender, RoutedEventArgs e) => Vm?.SelectNavCommand.Execute(1);
    private void OnNavLibrary(object? sender, RoutedEventArgs e) => Vm?.SelectNavCommand.Execute(2);

    private void OnQuickLiked(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        Vm.LibraryTabIndex = 1;
        Vm.SelectNavCommand.Execute(2);
    }

    private void OnQuickLocal(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        Vm.LibraryTabIndex = 2;
        Vm.SelectNavCommand.Execute(2);
    }

    private void OnQuickDownloads(object? sender, RoutedEventArgs e)
    {
        if (Vm is null) return;
        Vm.LibraryTabIndex = 3;
        Vm.SelectNavCommand.Execute(2);
    }

    private void OnPickPlaylistClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: PlaylistViewModel pl })
            _ = Vm?.AddPickerTrackToPlaylistCommand.ExecuteAsync(pl);
    }

    private void OnQuickFolderAddClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: FolderEntryOption entry })
            _ = Vm?.SelectFolderEntryCommand.ExecuteAsync(entry);
    }

    private void OnOpenFolderEntryClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: FolderEntryOption entry })
            Vm?.NavigateFolderPickerCommand.Execute(entry);
    }

    private void OnAddFolderEntryClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: FolderEntryOption entry })
            _ = Vm?.SelectFolderEntryCommand.ExecuteAsync(entry);
    }

    private void OnBottomTabHomeClicked(object? sender, RoutedEventArgs e) => Vm?.SelectHomeTabCommand.Execute(0);
    private void OnBottomTabPlaylistsClicked(object? sender, RoutedEventArgs e) => Vm?.SelectHomeTabCommand.Execute(1);
    private void OnBottomTabDownloadedClicked(object? sender, RoutedEventArgs e) => Vm?.SelectHomeTabCommand.Execute(2);
    private void OnBottomTabLocalClicked(object? sender, RoutedEventArgs e) => Vm?.SelectHomeTabCommand.Execute(3);
    private void OnBottomTabSettingsClicked(object? sender, RoutedEventArgs e) => Vm?.SelectHomeTabCommand.Execute(4);
}
