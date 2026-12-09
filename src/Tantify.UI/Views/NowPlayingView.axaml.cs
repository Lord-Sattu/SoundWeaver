using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Controls.Primitives;
using Tantify.Core.Models;
using Tantify.UI.Services;
using Tantify.UI.ViewModels;

namespace Tantify.UI.Views;

public partial class NowPlayingView : UserControl
{
    private MainViewModel? _vm;
    private int _lastMobileTab;
    private int _lastSideTab = 1;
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
        AttachSeekSlider(NpDesktopSeek);
        AttachSeekSlider(NpMobilePlayerSeek);
        AttachSeekSlider(NpMobileLyricsSeek);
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
            if (cur is Slider || cur is Controls.BufferedSeekBar || cur is ComboBox || cur is ToggleSwitch || cur is ScrollBar || cur is Thumb || cur is Controls.SpatialPositionPad)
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

        // Swipe Down (dismiss modal only on main Player tab to avoid conflicting with vertical scrolling)
        if ((Vm?.NowPlayingMobileTab ?? 0) == 0 && dy > 75 && Math.Abs(dy) > Math.Abs(dx) * 1.25)
        {
            Vm?.CloseNowPlayingCommand.Execute(null);
            return;
        }

        // Swipe Left / Right transitions between tabs (never switches music tracks)
        if (Vm is null) return;
        if (Math.Abs(dx) > 55 && Math.Abs(dx) > Math.Abs(dy) * 1.25)
        {
            var forward = dx < 0;
            if (Vm.IsCompactLayout)
            {
                // Mobile tab cycle order: Player (0) <-> Lyrics (1) <-> Up Next (2) <-> Equalizer (3)
                var nextTab = Math.Clamp(Vm.NowPlayingMobileTab + (forward ? 1 : -1), 0, 3);
                Vm.NowPlayingMobileTab = nextTab;
            }
            else
            {
                // Desktop right pane tabs left-to-right: Lyrics (1) <-> Up Next (0) <-> Equalizer (2)
                int[] desktopOrder = [1, 0, 2];
                var curOrderIdx = Array.IndexOf(desktopOrder, Vm.SidePanelTabIndex);
                if (curOrderIdx < 0) curOrderIdx = 0;
                var nextOrderIdx = Math.Clamp(curOrderIdx + (forward ? 1 : -1), 0, desktopOrder.Length - 1);
                Vm.SidePanelTabIndex = desktopOrder[nextOrderIdx];
            }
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
            _lastSideTab = _vm.SidePanelTabIndex;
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
            var offsetX = next >= _lastMobileTab ? 22.0 : -22.0;
            _lastMobileTab = next;

            Visual? target = next switch
            {
                0 => NpSongPane,
                1 => NpLyricsPane,
                2 => NpQueuePane,
                3 => NpEffectsPane,
                _ => null
            };
            UiAnimations.SlideFadeIn(target, offsetX: offsetX, offsetY: 0, durationMs: 200, startOpacity: 0.80);
        }
        else if (e.PropertyName == nameof(MainViewModel.SidePanelTabIndex))
        {
            var next = _vm.SidePanelTabIndex;
            int[] order = [1, 0, 2]; // Lyrics, Up Next, Equalizer
            var prevOrd = Array.IndexOf(order, _lastSideTab);
            var nextOrd = Array.IndexOf(order, next);
            var offsetX = (nextOrd >= prevOrd ? 1 : -1) * 18.0;
            _lastSideTab = next;

            Visual? target = next switch
            {
                1 => ModalLyricsScrollViewer,
                0 => DesktopQueuePane,
                2 => DesktopEffectsPane,
                _ => null
            };
            UiAnimations.SlideFadeIn(target, offsetX: offsetX, offsetY: 0, durationMs: 200, startOpacity: 0.82);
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

    private void AttachSeekSlider(Controls.BufferedSeekBar? bar)
    {
        if (bar is null) return;
        bar.ScrubStarted += s => Vm?.BeginScrub(s);
        bar.ScrubUpdated += s => Vm?.UpdateScrub(s);
        bar.ScrubCommitted += s => Vm?.CommitScrub(s);
        bar.ScrubCanceled += () => Vm?.CancelScrub();
    }

    private void OnLyricsTabClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.SidePanelTabIndex = 1;
    }

    private void OnQueueTabClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.SidePanelTabIndex = 0;
    }

    private void OnEffectsTabClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.SidePanelTabIndex = 2;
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

    private void OnMobileTabEffectsClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.NowPlayingMobileTab = 3;
    }
}
