using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Tantify.Core.Models;
using Tantify.UI.Services;
using Tantify.UI.ViewModels;

namespace Tantify.UI.Views;

public partial class NowPlayingView : UserControl
{
    private MainViewModel? _vm;
    private int _lastMobileTab;
    private DispatcherTimer? _scrollAnimTimer;
    private double _scrollStartY;
    private double _scrollTargetY;
    private DateTime _scrollAnimStart;
    private const double ScrollAnimDurationMs = 250.0;

    public NowPlayingView()
    {
        InitializeComponent();
        AddHandler(InputElement.PointerPressedEvent, OnTunnelPointerPressed, RoutingStrategies.Tunnel);
        AddHandler(InputElement.PointerReleasedEvent, OnTunnelPointerReleased, RoutingStrategies.Tunnel);
        AddHandler(InputElement.PointerCaptureLostEvent, OnTunnelPointerCaptureLost, RoutingStrategies.Tunnel);
        SizeChanged += (s, e) =>
        {
            if (Vm is not null && e.NewSize.Width > 0)
                Vm.IsCompactLayout = OperatingSystem.IsAndroid() || e.NewSize.Width < 820;
        };
    }

    private Point? _touchStart;
    private DateTime _touchTime;
    private bool _touchOnInteractive;

    private static bool IsInteractiveControl(object? source)
    {
        for (var cur = source as Visual; cur is not null; cur = cur.GetVisualParent())
        {
            if (cur is Slider || cur is ComboBox)
                return true;
        }
        return false;
    }

    private void OnDragHandlePressed(object? sender, PointerPressedEventArgs e)
    {
        Vm?.CloseNowPlayingCommand.Execute(null);
    }

    private void OnTunnelPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _touchOnInteractive = IsInteractiveControl(e.Source);
        _touchStart = _touchOnInteractive ? null : e.GetPosition(this);
        _touchTime = DateTime.UtcNow;
    }

    private void OnTunnelPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        _touchStart = null;
        _touchOnInteractive = false;
    }

    private void OnTunnelPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_touchStart is null || _touchOnInteractive)
        {
            _touchStart = null;
            _touchOnInteractive = false;
            return;
        }
        var end = e.GetPosition(this);
        var dx = end.X - _touchStart.Value.X;
        var dy = end.Y - _touchStart.Value.Y;
        var ms = (DateTime.UtcNow - _touchTime).TotalMilliseconds;
        _touchStart = null;

        if (ms > 850) return;

        // Swipe Down (dismiss modal only on main cover tab to avoid conflicting with lyrics/queue scrolling)
        if ((Vm?.NowPlayingMobileTab ?? 0) == 0 && dy > 70 && Math.Abs(dy) > Math.Abs(dx) * 1.25)
        {
            Vm?.CloseNowPlayingCommand.Execute(null);
            return;
        }

        // Swipe Left (next track)
        if (dx < -75 && Math.Abs(dx) > Math.Abs(dy) * 1.3)
        {
            Vm?.NextCommand.Execute(null);
            return;
        }

        // Swipe Right (previous track)
        if (dx > 75 && Math.Abs(dx) > Math.Abs(dy) * 1.3)
        {
            Vm?.PreviousCommand.Execute(null);
            return;
        }
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    protected override void OnDataContextChanged(EventArgs e)
    {
        base.OnDataContextChanged(e);
        if (_vm is not null)
        {
            _vm.PropertyChanged -= OnVmPropertyChanged;
        }
        _vm = DataContext as MainViewModel;
        if (_vm is not null)
        {
            _lastMobileTab = _vm.NowPlayingMobileTab;
            _vm.PropertyChanged += OnVmPropertyChanged;
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_vm is null) return;

        if (e.PropertyName == nameof(MainViewModel.ActiveLyricIndex))
        {
            ScrollToActiveLine(_vm.ActiveLyricIndex);
        }
        else if (e.PropertyName == nameof(MainViewModel.NowPlayingMobileTab))
        {
            var next = _vm.NowPlayingMobileTab;
            var offsetX = next >= _lastMobileTab ? 18.0 : -18.0;
            _lastMobileTab = next;

            Visual? target = next switch
            {
                0 => NpSongPane,
                1 => NpLyricsPane,
                2 => NpQueuePane,
                _ => null
            };
            UiAnimations.SlideFadeIn(target, offsetX: offsetX, offsetY: 0, durationMs: 180, startOpacity: 0.85);
        }
        else if (e.PropertyName == nameof(MainViewModel.SidePanelTabIndex))
        {
            Visual? target = _vm.SidePanelTabIndex == 1 ? ModalLyricsScrollViewer : DesktopQueuePane;
            var offsetX = _vm.SidePanelTabIndex == 1 ? -16.0 : 16.0;
            UiAnimations.SlideFadeIn(target, offsetX: offsetX, offsetY: 0, durationMs: 180, startOpacity: 0.85);
        }
    }

    private void ScrollToActiveLine(int index)
    {
        if (index < 0) return;
        Dispatcher.UIThread.Post(() =>
        {
            ScrollOne(ModalLyricsItemsControl, ModalLyricsScrollViewer, index);
            ScrollOne(MobileLyricsItemsControl, MobileLyricsScrollViewer, index);
        });
    }

    private void ScrollOne(ItemsControl? itemsControl, ScrollViewer? scroll, int index)
    {
        if (itemsControl is null || scroll is null || !scroll.IsVisible) return;
        try
        {
            var container = itemsControl.ContainerFromIndex(index) as Control;
            if (container is not null)
            {
                var transform = container.TransformToVisual(scroll);
                if (transform.HasValue)
                {
                    var pt = transform.Value.Transform(new Point(0, 0));
                    var target = scroll.Offset.Y + pt.Y - (scroll.Bounds.Height / 2.0) + (container.Bounds.Height / 2.0);
                    AnimateScrollTo(scroll, Math.Max(0, target));
                }
            }
        }
        catch { }
    }

    private void AnimateScrollTo(ScrollViewer scroll, double targetY)
    {
        _scrollAnimTimer?.Stop();
        _scrollStartY = scroll.Offset.Y;
        _scrollTargetY = targetY;
        _scrollAnimStart = DateTime.UtcNow;

        if (Math.Abs(_scrollTargetY - _scrollStartY) < 1.0) return;

        _scrollAnimTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(16) };
        _scrollAnimTimer.Tick += (s, e) =>
        {
            var elapsed = (DateTime.UtcNow - _scrollAnimStart).TotalMilliseconds;
            var progress = Math.Clamp(elapsed / ScrollAnimDurationMs, 0.0, 1.0);
            // Cubic ease out
            var ease = 1.0 - Math.Pow(1.0 - progress, 3);
            var currentY = _scrollStartY + (_scrollTargetY - _scrollStartY) * ease;
            scroll.Offset = new Vector(scroll.Offset.X, currentY);

            if (progress >= 1.0)
            {
                _scrollAnimTimer?.Stop();
                _scrollAnimTimer = null;
            }
        };
        _scrollAnimTimer.Start();
    }

    private void OnSeekSliderPointerPressed(object? sender, PointerPressedEventArgs e)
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

    private void OnSeekSliderPointerMoved(object? sender, PointerEventArgs e)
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

    private void OnSeekSliderPointerReleased(object? sender, PointerReleasedEventArgs e)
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

    private void OnLyricsTabClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.SidePanelTabIndex = 1;
    }

    private void OnQueueTabClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.SidePanelTabIndex = 0;
    }

    private void OnLyricLineClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: LyricLineViewModel line } && Vm is not null)
        {
            Vm.SeekToLyricCommand.Execute(line);
        }
    }

    private void OnJumpQueueClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TrackItemViewModel item } && Vm is not null)
            _ = Vm.JumpToQueueIndexCommand.ExecuteAsync(item);
    }

    private void OnRemoveQueueClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TrackItemViewModel item } && Vm is not null)
            Vm.RemoveFromQueueCommand.Execute(item);
    }

    private void OnMobileTabSongClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.NowPlayingMobileTab = 0;
    }

    private void OnMobileTabLyricsClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.NowPlayingMobileTab = 1;
    }

    private void OnMobileTabQueueClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.NowPlayingMobileTab = 2;
    }
}
