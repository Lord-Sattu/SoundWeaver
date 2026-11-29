using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Tantify.UI.ViewModels;

namespace Tantify.UI.Views;

public partial class LyricsView : UserControl
{
    private MainViewModel? _vm;
    private Point? _topBarTouchStart;
    private DateTime _topBarTouchTime;

    public LyricsView()
    {
        InitializeComponent();
    }

    private void OnTopBarPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _topBarTouchStart = e.GetPosition(this);
        _topBarTouchTime = DateTime.UtcNow;
    }

    private void OnTopBarPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_topBarTouchStart is null) return;
        var end = e.GetPosition(this);
        var dy = end.Y - _topBarTouchStart.Value.Y;
        var ms = (DateTime.UtcNow - _topBarTouchTime).TotalMilliseconds;
        _topBarTouchStart = null;

        if (dy > 45 && ms < 750)
        {
            _vm?.CloseLyricsViewCommand.Execute(null);
        }
    }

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
        if (index < 0 || LyricsItemsControl is null || LyricsScrollViewer is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                var container = LyricsItemsControl.ContainerFromIndex(index) as Control;
                if (container is not null)
                {
                    var scroll = LyricsScrollViewer;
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

    private void OnLyricLineClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: LyricLineViewModel line } && _vm is not null)
        {
            _vm.SeekToLyricCommand.Execute(line);
        }
    }
}
