using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Tantify.Core.Models;
using Tantify.UI.ViewModels;

namespace Tantify.UI.Views;

public partial class NowPlayingView : UserControl
{
    private MainViewModel? _vm;

    public NowPlayingView()
    {
        InitializeComponent();
    }

    private Point? _touchStart;
    private DateTime _touchTime;

    private void OnTouchPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _touchStart = e.GetPosition(this);
        _touchTime = DateTime.UtcNow;
    }

    private void OnTouchPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_touchStart is null) return;
        var end = e.GetPosition(this);
        var dx = end.X - _touchStart.Value.X;
        var dy = end.Y - _touchStart.Value.Y;
        var ms = (DateTime.UtcNow - _touchTime).TotalMilliseconds;
        _touchStart = null;

        if (ms > 750) return;

        // Swipe Down (dismiss modal)
        if (dy > 55 && Math.Abs(dy) > Math.Abs(dx) * 1.2)
        {
            Vm?.CloseNowPlayingCommand.Execute(null);
            return;
        }

        // Swipe Left (next track)
        if (dx < -60 && Math.Abs(dx) > Math.Abs(dy) * 1.2)
        {
            Vm?.NextCommand.Execute(null);
            return;
        }

        // Swipe Right (previous track)
        if (dx > 60 && Math.Abs(dx) > Math.Abs(dy) * 1.2)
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
        if (index < 0 || ModalLyricsItemsControl is null || ModalLyricsScrollViewer is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                var container = ModalLyricsItemsControl.ContainerFromIndex(index) as Control;
                if (container is not null)
                {
                    var scroll = ModalLyricsScrollViewer;
                    var transform = container.TransformToVisual(scroll);
                    if (transform.HasValue)
                    {
                        var pt = transform.Value.Transform(new Point(0, 0));
                        var target = scroll.Offset.Y + pt.Y - (scroll.Bounds.Height / 2.0) + (container.Bounds.Height / 2.0);
                        scroll.Offset = new Vector(0, Math.Max(0, target));
                    }
                }
            }
            catch { }
        });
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

    private void OnStreamOptionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedItem: AudioStreamOption opt } && Vm is not null)
            _ = Vm.SwitchStreamOptionCommand.ExecuteAsync(opt);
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
            _ = Vm.PlayTrackCommand.ExecuteAsync(item);
    }

    private void OnRemoveQueueClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TrackItemViewModel item } && Vm is not null)
            Vm.RemoveFromQueueCommand.Execute(item);
    }
}
