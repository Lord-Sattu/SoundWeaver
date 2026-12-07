using Avalonia;
using Avalonia.Animation;
using Avalonia.Animation.Easings;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;

namespace Tantify.UI.Services;

/// <summary>
/// Flicker-free transition helpers using FillMode.Forward + clean token cancellation
/// after restoring local values so there is zero start flash, zero end flash,
/// and zero retained offscreen Skia compositor surfaces.
/// </summary>
public static class UiAnimations
{
    public static async void SlideFadeIn(
        Visual? target,
        double offsetX = 0,
        double offsetY = 12,
        int durationMs = 190,
        double startOpacity = 0.78)
    {
        if (target is null || !Dispatcher.UIThread.CheckAccess()) return;

        using var cts = new CancellationTokenSource();
        try
        {
            var transform = new TranslateTransform(offsetX, offsetY);
            target.RenderTransform = transform;
            target.Opacity = startOpacity;

            var anim = new Animation
            {
                Duration = TimeSpan.FromMilliseconds(durationMs),
                Easing = new CubicEaseOut(),
                FillMode = FillMode.Forward,
                Children =
                {
                    new KeyFrame
                    {
                        Cue = new Cue(0.0),
                        Setters =
                        {
                            new Setter(Visual.OpacityProperty, startOpacity),
                            new Setter(TranslateTransform.XProperty, offsetX),
                            new Setter(TranslateTransform.YProperty, offsetY)
                        }
                    },
                    new KeyFrame
                    {
                        Cue = new Cue(1.0),
                        Setters =
                        {
                            new Setter(Visual.OpacityProperty, 1.0),
                            new Setter(TranslateTransform.XProperty, 0.0),
                            new Setter(TranslateTransform.YProperty, 0.0)
                        }
                    }
                }
            };

            await anim.RunAsync(target, cts.Token);
        }
        catch { }
        finally
        {
            try
            {
                target.Opacity = 1.0;
                target.RenderTransform = null;
                cts.Cancel();
            }
            catch { }
        }
    }

    public static async void ScaleFadeIn(Visual? target, double startScale = 0.94, int durationMs = 190)
    {
        if (target is null || !Dispatcher.UIThread.CheckAccess()) return;

        using var cts = new CancellationTokenSource();
        try
        {
            var transform = new ScaleTransform(startScale, startScale);
            target.RenderTransform = transform;
            target.Opacity = 0.75;

            var anim = new Animation
            {
                Duration = TimeSpan.FromMilliseconds(durationMs),
                Easing = new CubicEaseOut(),
                FillMode = FillMode.Forward,
                Children =
                {
                    new KeyFrame
                    {
                        Cue = new Cue(0.0),
                        Setters =
                        {
                            new Setter(Visual.OpacityProperty, 0.75),
                            new Setter(ScaleTransform.ScaleXProperty, startScale),
                            new Setter(ScaleTransform.ScaleYProperty, startScale)
                        }
                    },
                    new KeyFrame
                    {
                        Cue = new Cue(1.0),
                        Setters =
                        {
                            new Setter(Visual.OpacityProperty, 1.0),
                            new Setter(ScaleTransform.ScaleXProperty, 1.0),
                            new Setter(ScaleTransform.ScaleYProperty, 1.0)
                        }
                    }
                }
            };

            await anim.RunAsync(target, cts.Token);
        }
        catch { }
        finally
        {
            try
            {
                target.Opacity = 1.0;
                target.RenderTransform = null;
                cts.Cancel();
            }
            catch { }
        }
    }

    public static async void FadeIn(Visual? target, int durationMs = 170)
    {
        if (target is null || !Dispatcher.UIThread.CheckAccess()) return;

        using var cts = new CancellationTokenSource();
        try
        {
            target.Opacity = 0.75;
            var anim = new Animation
            {
                Duration = TimeSpan.FromMilliseconds(durationMs),
                Easing = new CubicEaseOut(),
                FillMode = FillMode.Forward,
                Children =
                {
                    new KeyFrame
                    {
                        Cue = new Cue(0.0),
                        Setters = { new Setter(Visual.OpacityProperty, 0.75) }
                    },
                    new KeyFrame
                    {
                        Cue = new Cue(1.0),
                        Setters = { new Setter(Visual.OpacityProperty, 1.0) }
                    }
                }
            };

            await anim.RunAsync(target, cts.Token);
        }
        catch { }
        finally
        {
            try
            {
                target.Opacity = 1.0;
                cts.Cancel();
            }
            catch { }
        }
    }
}
