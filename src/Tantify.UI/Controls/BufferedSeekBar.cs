using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace Tantify.UI.Controls;

/// <summary>
/// Unified YouTube-style 3-layer media seek bar: blank track, song-loaded buffer bar,
/// and current playback progress bar with an aligned circular thumb in a single coordinate space.
/// </summary>
public sealed class BufferedSeekBar : Control
{
    public static readonly StyledProperty<double> MinimumProperty =
        AvaloniaProperty.Register<BufferedSeekBar, double>(nameof(Minimum), 0.0);

    public static readonly StyledProperty<double> MaximumProperty =
        AvaloniaProperty.Register<BufferedSeekBar, double>(nameof(Maximum), 1.0);

    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<BufferedSeekBar, double>(nameof(Value), 0.0);

    public static readonly StyledProperty<double> BufferedValueProperty =
        AvaloniaProperty.Register<BufferedSeekBar, double>(nameof(BufferedValue), 0.0);

    public static readonly StyledProperty<double> TrackHeightProperty =
        AvaloniaProperty.Register<BufferedSeekBar, double>(nameof(TrackHeight), 5.0);

    public static readonly StyledProperty<double> ThumbSizeProperty =
        AvaloniaProperty.Register<BufferedSeekBar, double>(nameof(ThumbSize), 14.0);

    public static readonly StyledProperty<bool> ShowThumbProperty =
        AvaloniaProperty.Register<BufferedSeekBar, bool>(nameof(ShowThumb), true);

    public static readonly StyledProperty<bool> IsInteractiveProperty =
        AvaloniaProperty.Register<BufferedSeekBar, bool>(nameof(IsInteractive), true);

    public static readonly StyledProperty<IBrush?> TrackBackgroundProperty =
        AvaloniaProperty.Register<BufferedSeekBar, IBrush?>(nameof(TrackBackground));

    public static readonly StyledProperty<IBrush?> BufferedBrushProperty =
        AvaloniaProperty.Register<BufferedSeekBar, IBrush?>(nameof(BufferedBrush));

    public static readonly StyledProperty<IBrush?> ProgressBrushProperty =
        AvaloniaProperty.Register<BufferedSeekBar, IBrush?>(nameof(ProgressBrush));

    public static readonly StyledProperty<IBrush?> ThumbBrushProperty =
        AvaloniaProperty.Register<BufferedSeekBar, IBrush?>(nameof(ThumbBrush));

    public static readonly StyledProperty<IBrush?> ThumbBorderBrushProperty =
        AvaloniaProperty.Register<BufferedSeekBar, IBrush?>(nameof(ThumbBorderBrush), Brushes.White);

    private bool _isDragging;
    private bool _isHovered;

    static BufferedSeekBar()
    {
        AffectsRender<BufferedSeekBar>(
            MinimumProperty,
            MaximumProperty,
            ValueProperty,
            BufferedValueProperty,
            TrackHeightProperty,
            ThumbSizeProperty,
            ShowThumbProperty,
            TrackBackgroundProperty,
            BufferedBrushProperty,
            ProgressBrushProperty,
            ThumbBrushProperty,
            ThumbBorderBrushProperty);
    }

    public event Action<double>? ScrubStarted;
    public event Action<double>? ScrubUpdated;
    public event Action<double>? ScrubCommitted;
    public event Action? ScrubCanceled;

    public double Minimum
    {
        get => GetValue(MinimumProperty);
        set => SetValue(MinimumProperty, value);
    }

    public double Maximum
    {
        get => GetValue(MaximumProperty);
        set => SetValue(MaximumProperty, value);
    }

    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, value);
    }

    public double BufferedValue
    {
        get => GetValue(BufferedValueProperty);
        set => SetValue(BufferedValueProperty, value);
    }

    public double TrackHeight
    {
        get => GetValue(TrackHeightProperty);
        set => SetValue(TrackHeightProperty, value);
    }

    public double ThumbSize
    {
        get => GetValue(ThumbSizeProperty);
        set => SetValue(ThumbSizeProperty, value);
    }

    public bool ShowThumb
    {
        get => GetValue(ShowThumbProperty);
        set => SetValue(ShowThumbProperty, value);
    }

    public bool IsInteractive
    {
        get => GetValue(IsInteractiveProperty);
        set => SetValue(IsInteractiveProperty, value);
    }

    public IBrush? TrackBackground
    {
        get => GetValue(TrackBackgroundProperty);
        set => SetValue(TrackBackgroundProperty, value);
    }

    public IBrush? BufferedBrush
    {
        get => GetValue(BufferedBrushProperty);
        set => SetValue(BufferedBrushProperty, value);
    }

    public IBrush? ProgressBrush
    {
        get => GetValue(ProgressBrushProperty);
        set => SetValue(ProgressBrushProperty, value);
    }

    public IBrush? ThumbBrush
    {
        get => GetValue(ThumbBrushProperty);
        set => SetValue(ThumbBrushProperty, value);
    }

    public IBrush? ThumbBorderBrush
    {
        get => GetValue(ThumbBorderBrushProperty);
        set => SetValue(ThumbBorderBrushProperty, value);
    }

    private double TrackPad => ShowThumb ? Math.Max(ThumbSize, 18.0) * 0.5 : 0.0;

    private double ComputeValueAtPoint(Point pt)
    {
        var pad = TrackPad;
        var usable = Math.Max(1.0, Bounds.Width - pad * 2.0);
        var ratio = Math.Clamp((pt.X - pad) / usable, 0.0, 1.0);
        var range = Math.Max(0.0, Maximum - Minimum);
        return Minimum + ratio * range;
    }

    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        if (IsInteractive && !_isHovered)
        {
            _isHovered = true;
            InvalidateVisual();
        }
    }

    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);
        if (_isHovered)
        {
            _isHovered = false;
            InvalidateVisual();
        }
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!IsInteractive || Bounds.Width <= 0 || Maximum <= Minimum)
            return;

        var pt = e.GetCurrentPoint(this);
        if (e.Pointer.Type == PointerType.Mouse && !pt.Properties.IsLeftButtonPressed)
            return;

        _isDragging = true;
        e.Pointer.Capture(this);
        e.PreventGestureRecognition();
        e.Handled = true;
        InvalidateVisual();
        ScrubStarted?.Invoke(ComputeValueAtPoint(pt.Position));
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_isDragging || Bounds.Width <= 0 || Maximum <= Minimum)
            return;

        var pt = e.GetCurrentPoint(this);
        e.PreventGestureRecognition();
        e.Handled = true;
        ScrubUpdated?.Invoke(ComputeValueAtPoint(pt.Position));
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_isDragging)
            return;

        _isDragging = false;
        e.Pointer.Capture(null);
        e.Handled = true;
        InvalidateVisual();

        var pt = e.GetCurrentPoint(this);
        if (Bounds.Width > 0 && Maximum > Minimum)
            ScrubCommitted?.Invoke(ComputeValueAtPoint(pt.Position));
        else
            ScrubCanceled?.Invoke();
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        if (_isDragging)
        {
            _isDragging = false;
            InvalidateVisual();
            ScrubCanceled?.Invoke();
        }
    }

    public override void Render(DrawingContext context)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 0 || h <= 0)
            return;

        // Invisible hit-test surface across the entire control bounds for easy touch/mouse scrubbing
        if (IsInteractive)
            context.FillRectangle(Brushes.Transparent, new Rect(0, 0, w, h));

        var pad = TrackPad;
        var trackLeft = pad;
        var trackWidth = Math.Max(0.0, w - pad * 2.0);
        if (trackWidth <= 0)
            return;

        var th = Math.Clamp(TrackHeight, 2.0, h);
        var trackTop = (h - th) * 0.5;
        var baseRadius = ShowThumb ? th * 0.5 : 0.0;

        var range = Maximum - Minimum;
        double progressRatio = range > 1e-6 ? Math.Clamp((Value - Minimum) / range, 0.0, 1.0) : 0.0;
        double bufferedRatio = range > 1e-6 ? Math.Clamp((BufferedValue - Minimum) / range, 0.0, 1.0) : 0.0;
        bufferedRatio = Math.Max(progressRatio, bufferedRatio);

        // 1. Blank progress track
        if (TrackBackground is not null)
        {
            var r = Math.Min(baseRadius, trackWidth * 0.5);
            context.DrawRectangle(TrackBackground, null, new Rect(trackLeft, trackTop, trackWidth, th), r, r);
        }

        // 2. Song loaded (preloaded/buffered) bar
        var bufWidth = trackWidth * bufferedRatio;
        if (bufWidth >= 1.0 && BufferedBrush is not null)
        {
            var r = Math.Min(baseRadius, bufWidth * 0.5);
            context.DrawRectangle(BufferedBrush, null, new Rect(trackLeft, trackTop, bufWidth, th), r, r);
        }

        // 3. Current playback progress bar
        var progWidth = trackWidth * progressRatio;
        if (progWidth >= 1.0 && ProgressBrush is not null)
        {
            var r = Math.Min(baseRadius, progWidth * 0.5);
            context.DrawRectangle(ProgressBrush, null, new Rect(trackLeft, trackTop, progWidth, th), r, r);
        }

        // 4. Draggable circular thumb aligned cleanly to progress endpoint
        if (ShowThumb && ThumbBrush is not null)
        {
            var diameter = (_isDragging || _isHovered) ? ThumbSize + 4.0 : ThumbSize;
            var radius = diameter * 0.5;
            var center = new Point(trackLeft + progWidth, h * 0.5);
            var pen = ThumbBorderBrush is not null ? new Pen(ThumbBorderBrush, 2.0) : null;
            context.DrawEllipse(ThumbBrush, pen, center, radius - 1.0, radius - 1.0);
        }
    }
}
