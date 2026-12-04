using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Tantify.UI.ViewModels;

namespace Tantify.UI.Views;

public partial class QueueLyricsPanel : UserControl
{
    private MainViewModel? _vm;
    private DispatcherTimer? _scrollAnimTimer;
    private double _scrollStartY;
    private double _scrollTargetY;
    private DateTime _scrollAnimStart;
    private const double ScrollAnimDurationMs = 250.0;

    public QueueLyricsPanel()
    {
        InitializeComponent();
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
            _vm.PropertyChanged += OnVmPropertyChanged;
        }
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(MainViewModel.ActiveLyricIndex) && _vm is not null)
        {
            ScrollToActiveLine(_vm.ActiveLyricIndex);
        }
    }

    private void ScrollToActiveLine(int index)
    {
        if (index < 0 || SmallLyricsItemsControl is null || SmallLyricsScrollViewer is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                var container = SmallLyricsItemsControl.ContainerFromIndex(index) as Control;
                if (container is not null)
                {
                    var scroll = SmallLyricsScrollViewer;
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
        });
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

    private void OnQueueTabClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.SidePanelTabIndex = 0;
    }

    private void OnLyricsTabClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.SidePanelTabIndex = 1;
    }

    private void OnJumpQueueClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TrackItemViewModel item })
            _ = Vm?.JumpToQueueIndexCommand.ExecuteAsync(item);
    }

    private void OnRemoveQueueClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TrackItemViewModel item })
            Vm?.RemoveFromQueueCommand.Execute(item);
    }

    private void OnLyricLineClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: LyricLineViewModel line })
            Vm?.SeekToLyricCommand.Execute(line);
    }
}
