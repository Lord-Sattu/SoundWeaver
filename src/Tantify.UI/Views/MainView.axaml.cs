using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Tantify.UI.ViewModels;

namespace Tantify.UI.Views;

public partial class MainView : UserControl
{
    private readonly HomeView _homeView = new();
    private readonly SearchView _searchView = new();
    private readonly LibraryView _libraryView = new();
    private readonly SettingsView _settingsView = new();
    private MainViewModel? _boundVm;

    public MainView()
    {
        InitializeComponent();
        SizeChanged += OnSizeChanged;
        DataContextChanged += OnDataContextChanged;
        PageHost.Content = _homeView;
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
        if (e.PropertyName == nameof(MainViewModel.SelectedNavIndex) && _boundVm is not null)
        {
            SyncActivePage(_boundVm.SelectedNavIndex);
        }
        else if ((e.PropertyName is nameof(MainViewModel.IsNowPlayingOpen) or nameof(MainViewModel.IsLyricsViewOpen)) && _boundVm is not null)
        {
            UpdateModalBlur();
        }
    }

    private void UpdateModalBlur()
    {
        if (MainAppGrid is null) return;
        var isModalActive = (_boundVm?.IsNowPlayingOpen ?? false) || (_boundVm?.IsLyricsViewOpen ?? false);
        MainAppGrid.Effect = isModalActive ? new Avalonia.Media.BlurEffect { Radius = 28 } : null;
    }

    private void SyncActivePage(int index)
    {
        PageHost.Content = index switch
        {
            1 => _searchView,
            2 => _libraryView,
            3 => _settingsView,
            _ => _homeView
        };
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (Vm is not null)
            Vm.IsCompactLayout = e.NewSize.Width < 820;
    }

    private void OnDesktopSeekPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Slider slider && Vm is not null)
        {
            var pt = e.GetCurrentPoint(slider);
            if (slider.Bounds.Width > 0 && slider.Maximum > 0)
            {
                var ratio = Math.Clamp(pt.Position.X / slider.Bounds.Width, 0.0, 1.0);
                var seek = ratio * slider.Maximum;
                slider.Value = seek;
                Vm.SeekToSeconds(seek);
            }
        }
    }

    private void OnDesktopSeekMoved(object? sender, PointerEventArgs e)
    {
        if (sender is Slider slider && Vm is not null)
        {
            var pt = e.GetCurrentPoint(slider);
            if (pt.Properties.IsLeftButtonPressed && slider.Bounds.Width > 0 && slider.Maximum > 0)
            {
                var ratio = Math.Clamp(pt.Position.X / slider.Bounds.Width, 0.0, 1.0);
                var seek = ratio * slider.Maximum;
                slider.Value = seek;
                Vm.SeekToSeconds(seek);
            }
        }
    }

    private void OnDesktopSeekReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (sender is Slider slider && Vm is not null)
        {
            var pt = e.GetCurrentPoint(slider);
            if (slider.Bounds.Width > 0 && slider.Maximum > 0)
            {
                var ratio = Math.Clamp(pt.Position.X / slider.Bounds.Width, 0.0, 1.0);
                var seek = ratio * slider.Maximum;
                slider.Value = seek;
                Vm.SeekToSeconds(seek);
            }
            else
            {
                Vm.SeekToSeconds(slider.Value);
            }
        }
    }

    private void OnVolumeSeekPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is Slider slider && Vm is not null)
        {
            var pt = e.GetCurrentPoint(slider);
            if (slider.Bounds.Width > 0)
            {
                var ratio = Math.Clamp(pt.Position.X / slider.Bounds.Width, 0.0, 1.0);
                slider.Value = ratio;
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
                var ratio = Math.Clamp(pt.Position.X / slider.Bounds.Width, 0.0, 1.0);
                slider.Value = ratio;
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
    private void OnNavSettings(object? sender, RoutedEventArgs e) => Vm?.SelectNavCommand.Execute(3);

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
}
