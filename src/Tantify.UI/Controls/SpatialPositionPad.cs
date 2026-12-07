using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Rendering;
using Avalonia.Styling;
using Tantify.Core.Models;

namespace Tantify.UI.Controls;

/// <summary>
/// Interactive dearVR PRO–style 2D/3D acoustic positioning radar pad.
/// Theme-aware (Light/Dark) and Accent-aware, with full-bounds custom hit testing for touch screens.
/// </summary>
public sealed class SpatialPositionPad : Control, ICustomHitTest
{
    public const double MaxRangeMeters = 12.0;
    public const double MinRangeMeters = 0.5;

    public static readonly StyledProperty<double> AzimuthDegProperty =
        AvaloniaProperty.Register<SpatialPositionPad, double>(
            nameof(AzimuthDeg),
            defaultValue: 0.0,
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> ElevationDegProperty =
        AvaloniaProperty.Register<SpatialPositionPad, double>(
            nameof(ElevationDeg),
            defaultValue: 0.0,
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<double> DistanceMetersProperty =
        AvaloniaProperty.Register<SpatialPositionPad, double>(
            nameof(DistanceMeters),
            defaultValue: 2.4,
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<bool> SpatialEnabledProperty =
        AvaloniaProperty.Register<SpatialPositionPad, bool>(
            nameof(SpatialEnabled),
            defaultValue: false,
            defaultBindingMode: BindingMode.TwoWay);

    public static readonly StyledProperty<SpatialViewPlane> ViewPlaneProperty =
        AvaloniaProperty.Register<SpatialPositionPad, SpatialViewPlane>(
            nameof(ViewPlane),
            defaultValue: SpatialViewPlane.TopXZ);

    public static readonly StyledProperty<IBrush?> AccentBrushProperty =
        AvaloniaProperty.Register<SpatialPositionPad, IBrush?>(
            nameof(AccentBrush));

    private static readonly Typeface LabelFace = new("Inter, Segoe UI, sans-serif", FontStyle.Normal, FontWeight.SemiBold);

    private bool _isDragging;

    static SpatialPositionPad()
    {
        AffectsRender<SpatialPositionPad>(
            AzimuthDegProperty,
            ElevationDegProperty,
            DistanceMetersProperty,
            SpatialEnabledProperty,
            ViewPlaneProperty,
            AccentBrushProperty);
    }

    public double AzimuthDeg
    {
        get => GetValue(AzimuthDegProperty);
        set => SetValue(AzimuthDegProperty, value);
    }

    public double ElevationDeg
    {
        get => GetValue(ElevationDegProperty);
        set => SetValue(ElevationDegProperty, value);
    }

    public double DistanceMeters
    {
        get => GetValue(DistanceMetersProperty);
        set => SetValue(DistanceMetersProperty, value);
    }

    public bool SpatialEnabled
    {
        get => GetValue(SpatialEnabledProperty);
        set => SetValue(SpatialEnabledProperty, value);
    }

    public SpatialViewPlane ViewPlane
    {
        get => GetValue(ViewPlaneProperty);
        set => SetValue(ViewPlaneProperty, value);
    }

    public IBrush? AccentBrush
    {
        get => GetValue(AccentBrushProperty);
        set => SetValue(AccentBrushProperty, value);
    }

    public bool HitTest(Point point)
        => IsVisible && IsHitTestVisible && new Rect(Bounds.Size).Contains(point);

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        ActualThemeVariantChanged += OnThemeVariantChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ActualThemeVariantChanged -= OnThemeVariantChanged;
        base.OnDetachedFromVisualTree(e);
    }

    private void OnThemeVariantChanged(object? sender, EventArgs e) => InvalidateVisual();

    private Color ResolveAccentColor()
    {
        if (AccentBrush is ISolidColorBrush sb)
            return sb.Color;
        if (Application.Current?.Resources.TryGetResource("TantifyAccent", ActualThemeVariant, out var res) == true && res is Color c)
            return c;
        return Color.Parse("#9366FF");
    }

    private static Color BlendColor(Color a, Color b, double t)
    {
        t = Math.Clamp(t, 0.0, 1.0);
        return Color.FromArgb(
            (byte)Math.Round(a.A + (b.A - a.A) * t),
            (byte)Math.Round(a.R + (b.R - a.R) * t),
            (byte)Math.Round(a.G + (b.G - a.G) * t),
            (byte)Math.Round(a.B + (b.B - a.B) * t));
    }

    private static Color WithAlpha(Color c, byte alpha) => Color.FromArgb(alpha, c.R, c.G, c.B);

    public override void Render(DrawingContext ctx)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        if (w <= 8 || h <= 8) return;

        var rect = new Rect(0, 0, w, h);
        var radius = Math.Min(w, h) * 0.43;
        var cx = w * 0.5;
        var cy = h * 0.5;
        var active = SpatialEnabled;
        var isLight = ActualThemeVariant == ThemeVariant.Light;
        var accent = ResolveAccentColor();

        // Build Light/Dark + Accent-aware palette dynamically
        IBrush bgBrush = active
            ? new LinearGradientBrush
            {
                StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
                EndPoint = new RelativePoint(1, 1, RelativeUnit.Relative),
                GradientStops =
                {
                    new GradientStop(isLight
                        ? BlendColor(Colors.White, accent, 0.08)
                        : BlendColor(Color.Parse("#0B0D14"), accent, 0.16), 0.0),
                    new GradientStop(isLight
                        ? BlendColor(Color.Parse("#F5F6FA"), accent, 0.13)
                        : BlendColor(Color.Parse("#080A10"), accent, 0.10), 0.6),
                    new GradientStop(isLight
                        ? BlendColor(Color.Parse("#ECEFF6"), accent, 0.16)
                        : BlendColor(Color.Parse("#06070B"), accent, 0.06), 1.0)
                }
            }
            : new SolidColorBrush(isLight ? Color.Parse("#F4F5F8") : Color.Parse("#111319"));

        var borderPen = new Pen(
            new SolidColorBrush(active
                ? WithAlpha(accent, isLight ? (byte)155 : (byte)165)
                : (isLight ? Color.Parse("#24000000") : Color.Parse("#2BFFFFFF"))),
            active ? 1.4 : 1.0);

        var gridPen = new Pen(new SolidColorBrush(WithAlpha(accent, active
            ? (isLight ? (byte)42 : (byte)36)
            : (isLight ? (byte)22 : (byte)20))), 1.0);

        var axisPen = new Pen(new SolidColorBrush(WithAlpha(accent, active
            ? (isLight ? (byte)102 : (byte)96)
            : (isLight ? (byte)54 : (byte)48))), 1.1);

        var ringPen = new Pen(new SolidColorBrush(WithAlpha(accent, active
            ? (isLight ? (byte)70 : (byte)64)
            : (isLight ? (byte)38 : (byte)34))), 1.0, new DashStyle([4, 4], 0));

        var headStrokeColor = isLight
            ? BlendColor(Color.Parse("#1F2937"), accent, 0.35)
            : BlendColor(Colors.White, accent, 0.25);
        var headPen = new Pen(new SolidColorBrush(headStrokeColor), 1.5);
        var headFillBrush = new SolidColorBrush(WithAlpha(accent, isLight ? (byte)32 : (byte)44));

        var rayPen = new Pen(new SolidColorBrush(WithAlpha(accent, active ? (byte)160 : (byte)85)), 1.6, new DashStyle([3, 3], 0));

        var labelBrush = new SolidColorBrush(isLight ? Color.Parse("#4B5563") : Color.Parse("#CBD5E1"));

        var orbGlowBrush = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(WithAlpha(accent, active ? (byte)165 : (byte)75), 0.0),
                new GradientStop(WithAlpha(accent, active ? (byte)56 : (byte)20), 0.54),
                new GradientStop(WithAlpha(accent, 0), 1.0)
            }
        };

        var orbCoreColor = active
            ? (isLight ? BlendColor(accent, Colors.Black, 0.08) : BlendColor(accent, Colors.White, 0.24))
            : (isLight ? Color.Parse("#9CA3AF") : Color.Parse("#64748B"));
        var orbCoreBrush = new SolidColorBrush(orbCoreColor);
        var orbOuterHaloPen = new Pen(new SolidColorBrush(isLight ? Color.Parse("#36000000") : Color.Parse("#55000000")), 3.6);
        var orbStrokePen = new Pen(Brushes.White, 2.0);

        // 1. Background & Acoustic Grid
        ctx.DrawRectangle(bgBrush, borderPen, rect, 12, 12);

        const int gridSteps = 8;
        for (int i = 1; i < gridSteps; i++)
        {
            double gx = w * i / gridSteps;
            double gy = h * i / gridSteps;
            ctx.DrawLine(gridPen, new Point(gx, 6), new Point(gx, h - 6));
            ctx.DrawLine(gridPen, new Point(6, gy), new Point(w - 6, gy));
        }

        // Crosshair axes
        ctx.DrawLine(axisPen, new Point(cx, 8), new Point(cx, h - 8));
        ctx.DrawLine(axisPen, new Point(8, cy), new Point(w - 8, cy));

        // Concentric distance rings (3m, 6m, 9m, 12m)
        for (int r = 1; r <= 3; r++)
        {
            double ringR = radius * (r / 4.0);
            ctx.DrawEllipse(null, ringPen, new Point(cx, cy), ringR, ringR);
        }
        ctx.DrawEllipse(null, axisPen, new Point(cx, cy), radius, radius);

        // 2. Plane Orientation Labels & Scale Bar
        var (topLbl, botLbl, leftLbl, rightLbl) = ViewPlane switch
        {
            SpatialViewPlane.FrontXY => ("UP", "DOWN", "L", "R"),
            SpatialViewPlane.SideZY => ("UP", "DOWN", "BACK", "FRONT"),
            _ => ("FRONT", "BACK", "L", "R")
        };

        DrawTag(ctx, topLbl, new Point(cx, 13), centered: true, labelBrush);
        DrawTag(ctx, botLbl, new Point(cx, h - 13), centered: true, labelBrush);
        DrawTag(ctx, leftLbl, new Point(16, cy), centered: true, labelBrush);
        DrawTag(ctx, rightLbl, new Point(w - 16, cy), centered: true, labelBrush);
        DrawTag(ctx, "12m", new Point(w - 22, h - 14), centered: true, labelBrush);

        // 3. Listener Head + Headphones at Center
        DrawListenerHead(ctx, cx, cy, ViewPlane, headFillBrush, headPen);

        // 4. Sound Source Position Calculation & Glowing Orb
        var azRad = AzimuthDeg * Math.PI / 180.0;
        var elRad = ElevationDeg * Math.PI / 180.0;
        var horiz = DistanceMeters * Math.Cos(elRad);
        var x = horiz * Math.Sin(azRad);
        var y = DistanceMeters * Math.Sin(elRad);
        var z = horiz * Math.Cos(azRad);

        var (uNorm, vNorm) = ViewPlane switch
        {
            SpatialViewPlane.FrontXY => (x / MaxRangeMeters, -y / MaxRangeMeters),
            SpatialViewPlane.SideZY => (z / MaxRangeMeters, -y / MaxRangeMeters),
            _ => (x / MaxRangeMeters, -z / MaxRangeMeters)
        };

        double sx = Math.Clamp(cx + uNorm * radius, 14, w - 14);
        double sy = Math.Clamp(cy + vNorm * radius, 14, h - 14);
        var sourcePt = new Point(sx, sy);

        ctx.DrawLine(rayPen, new Point(cx, cy), sourcePt);
        ctx.DrawEllipse(orbGlowBrush, null, sourcePt, active ? 24 : 15, active ? 24 : 15);
        double orbR = active ? 8.5 : 6.5;
        ctx.DrawEllipse(null, orbOuterHaloPen, sourcePt, orbR, orbR);
        ctx.DrawEllipse(orbCoreBrush, orbStrokePen, sourcePt, orbR, orbR);
    }

    private static void DrawListenerHead(DrawingContext ctx, double cx, double cy, SpatialViewPlane plane, IBrush headFillBrush, IPen headPen)
    {
        // Head circle
        ctx.DrawEllipse(headFillBrush, headPen, new Point(cx, cy), 12, 13);

        if (plane == SpatialViewPlane.TopXZ)
        {
            // Nose facing forward (up) & left/right earcups
            ctx.DrawLine(headPen, new Point(cx - 4, cy - 12), new Point(cx, cy - 17));
            ctx.DrawLine(headPen, new Point(cx + 4, cy - 12), new Point(cx, cy - 17));
            ctx.DrawRectangle(headFillBrush, headPen, new Rect(cx - 16, cy - 5, 4, 10), 2, 2);
            ctx.DrawRectangle(headFillBrush, headPen, new Rect(cx + 12, cy - 5, 4, 10), 2, 2);
        }
        else if (plane == SpatialViewPlane.FrontXY)
        {
            // Headband arc + earcups
            ctx.DrawRectangle(headFillBrush, headPen, new Rect(cx - 16, cy - 5, 4, 10), 2, 2);
            ctx.DrawRectangle(headFillBrush, headPen, new Rect(cx + 12, cy - 5, 4, 10), 2, 2);
            ctx.DrawLine(headPen, new Point(cx - 14, cy - 5), new Point(cx, cy - 17));
            ctx.DrawLine(headPen, new Point(cx + 14, cy - 5), new Point(cx, cy - 17));
        }
        else
        {
            // Side profile facing right (FRONT)
            ctx.DrawLine(headPen, new Point(cx + 12, cy - 3), new Point(cx + 16, cy));
            ctx.DrawLine(headPen, new Point(cx + 16, cy), new Point(cx + 12, cy + 3));
            ctx.DrawEllipse(headFillBrush, headPen, new Point(cx - 1, cy), 4.5, 6);
        }
    }

    private static void DrawTag(DrawingContext ctx, string text, Point anchor, bool centered, IBrush labelBrush)
    {
        var ft = new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, LabelFace, 9.5, labelBrush);
        var pt = centered
            ? new Point(anchor.X - ft.Width * 0.5, anchor.Y - ft.Height * 0.5)
            : anchor;
        ctx.DrawText(ft, pt);
    }

    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if (!SpatialEnabled)
            SetCurrentValue(SpatialEnabledProperty, true);

        _isDragging = true;
        e.Pointer.Capture(this);
        e.PreventGestureRecognition();
        UpdateFromPoint(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);
        if (!_isDragging) return;
        e.PreventGestureRecognition();
        UpdateFromPoint(e.GetPosition(this));
        e.Handled = true;
    }

    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_isDragging) return;
        _isDragging = false;
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        base.OnPointerCaptureLost(e);
        _isDragging = false;
    }

    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if (!SpatialEnabled)
            SetCurrentValue(SpatialEnabledProperty, true);
        var nextDist = Math.Clamp(DistanceMeters - e.Delta.Y * 0.45, MinRangeMeters, MaxRangeMeters);
        SetCurrentValue(DistanceMetersProperty, Math.Round(nextDist, 2));
        e.Handled = true;
    }

    private void UpdateFromPoint(Point pt)
    {
        var w = Bounds.Width;
        var h = Bounds.Height;
        var radius = Math.Min(w, h) * 0.44;
        if (radius <= 1) return;

        double u = (pt.X - w * 0.5) / radius;
        double v = -(pt.Y - h * 0.5) / radius; // +v is upward in graph
        double mag = Math.Sqrt(u * u + v * v);
        if (mag > 1.0)
        {
            u /= mag;
            v /= mag;
        }

        if (ViewPlane == SpatialViewPlane.TopXZ)
        {
            // Keep existing Elevation, map (u, v) -> (x, z) -> Azimuth & Distance
            double x = u * MaxRangeMeters;
            double z = v * MaxRangeMeters;
            double elRad = ElevationDeg * Math.PI / 180.0;
            double cosEl = Math.Max(0.15, Math.Cos(elRad));
            double horizDist = Math.Sqrt(x * x + z * z);
            double dist = Math.Clamp(horizDist / cosEl, MinRangeMeters, MaxRangeMeters);
            double az = horizDist > 0.05 ? Math.Atan2(x, z) * 180.0 / Math.PI : AzimuthDeg;

            SetCurrentValue(AzimuthDegProperty, Math.Round(az, 1));
            SetCurrentValue(DistanceMetersProperty, Math.Round(dist, 2));
        }
        else if (ViewPlane == SpatialViewPlane.FrontXY)
        {
            double x = u * MaxRangeMeters;
            double y = v * MaxRangeMeters;
            double dist = Math.Clamp(Math.Sqrt(x * x + y * y), MinRangeMeters, MaxRangeMeters);
            double el = Math.Clamp(Math.Asin(Math.Clamp(y / Math.Max(0.01, dist), -1.0, 1.0)) * 180.0 / Math.PI, -90.0, 90.0);
            double az = Math.Clamp(Math.Asin(Math.Clamp(x / Math.Max(0.01, dist * Math.Cos(el * Math.PI / 180.0)), -1.0, 1.0)) * 180.0 / Math.PI, -90.0, 90.0);
            if (Math.Cos(AzimuthDeg * Math.PI / 180.0) < 0)
            {
                // Preserve rear hemisphere if already behind listener
                az = az >= 0 ? 180.0 - az : -180.0 - az;
            }

            SetCurrentValue(AzimuthDegProperty, Math.Round(az, 1));
            SetCurrentValue(ElevationDegProperty, Math.Round(el, 1));
            SetCurrentValue(DistanceMetersProperty, Math.Round(dist, 2));
        }
        else
        {
            // SideZY: u = Z (front/back), v = Y (up/down)
            double z = u * MaxRangeMeters;
            double y = v * MaxRangeMeters;
            double dist = Math.Clamp(Math.Sqrt(z * z + y * y), MinRangeMeters, MaxRangeMeters);
            double el = Math.Clamp(Math.Asin(Math.Clamp(y / Math.Max(0.01, dist), -1.0, 1.0)) * 180.0 / Math.PI, -90.0, 90.0);
            double signAz = AzimuthDeg < 0 ? -1.0 : 1.0;
            double absAz = Math.Acos(Math.Clamp(z / Math.Max(0.01, dist * Math.Max(0.15, Math.Cos(el * Math.PI / 180.0))), -1.0, 1.0)) * 180.0 / Math.PI;

            SetCurrentValue(AzimuthDegProperty, Math.Round(signAz * absAz, 1));
            SetCurrentValue(ElevationDegProperty, Math.Round(el, 1));
            SetCurrentValue(DistanceMetersProperty, Math.Round(dist, 2));
        }
    }
}
