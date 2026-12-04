using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace Tantify.UI.Services;

public sealed record AmbientArtworkTheme(
    Bitmap BlurredAmbientBitmap,
    Color PrimaryColor,
    Color SecondaryColor);

/// <summary>
/// Extracts YouTube Ambient Mode dominant/secondary palette colors and generates
/// a silky GPU-upscalable Gaussian-blurred ambient backdrop bitmap from album artwork.
/// </summary>
public static class AmbientPaletteExtractor
{
    private const int SampleSize = 40;
    private const int HueBins = 18;

    public static AmbientArtworkTheme? BuildFromBitmap(Bitmap? source)
    {
        if (source is null || source.PixelSize.Width <= 0 || source.PixelSize.Height <= 0)
            return null;

        try
        {
            using var scaled = source.CreateScaledBitmap(
                new PixelSize(SampleSize, SampleSize),
                BitmapInterpolationMode.LowQuality);

            var wb = new WriteableBitmap(
                new PixelSize(SampleSize, SampleSize),
                new Vector(96, 96),
                PixelFormats.Bgra8888,
                AlphaFormat.Unpremul);

            var rgba = new byte[SampleSize * SampleSize * 4];
            using (var fb = wb.Lock())
            {
                scaled.CopyPixels(fb);

                var rowBytes = fb.RowBytes;
                var tightRow = SampleSize * 4;
                if (rowBytes == tightRow)
                {
                    Marshal.Copy(fb.Address, rgba, 0, rgba.Length);
                }
                else
                {
                    for (int y = 0; y < SampleSize; y++)
                    {
                        Marshal.Copy(
                            IntPtr.Add(fb.Address, y * rowBytes),
                            rgba,
                            y * tightRow,
                            tightRow);
                    }
                }
            }

            var (primary, secondary) = ExtractPalette(rgba);

            // Force opaque alpha before blur so upscaled full-page bleed never has transparent holes
            for (int i = 3; i < rgba.Length; i += 4)
                rgba[i] = 255;

            var blurred = BoxGaussianBlurBgra(rgba, SampleSize, SampleSize, passes: 3);

            using (var fbOut = wb.Lock())
            {
                var rowBytes = fbOut.RowBytes;
                var tightRow = SampleSize * 4;
                if (rowBytes == tightRow)
                {
                    Marshal.Copy(blurred, 0, fbOut.Address, blurred.Length);
                }
                else
                {
                    for (int y = 0; y < SampleSize; y++)
                    {
                        Marshal.Copy(
                            blurred,
                            y * tightRow,
                            IntPtr.Add(fbOut.Address, y * rowBytes),
                            tightRow);
                    }
                }
            }

            return new AmbientArtworkTheme(wb, primary, secondary);
        }
        catch
        {
            return null;
        }
    }

    private static (Color Primary, Color Secondary) ExtractPalette(byte[] bgra)
    {
        var binWeight = new double[HueBins];
        var binR = new double[HueBins];
        var binG = new double[HueBins];
        var binB = new double[HueBins];

        double totalW = 0, avgR = 0, avgG = 0, avgB = 0;

        for (int i = 0; i < bgra.Length; i += 4)
        {
            byte b = bgra[i];
            byte g = bgra[i + 1];
            byte r = bgra[i + 2];
            byte a = bgra[i + 3];
            if (a < 64) continue;

            RgbToHsl(r, g, b, out var h, out var s, out var l);

            // General weighted average fallback
            var baseW = l is > 0.06 and < 0.94 ? 1.0 : 0.25;
            totalW += baseW;
            avgR += r * baseW;
            avgG += g * baseW;
            avgB += b * baseW;

            if (s < 0.14 || l < 0.08 || l > 0.90)
                continue;

            var lumScore = 1.0 - Math.Abs(l - 0.50) * 1.15;
            var w = (0.20 + s * 2.4) * Math.Max(0.2, lumScore);
            int bin = Math.Clamp((int)(h / (360.0 / HueBins)), 0, HueBins - 1);
            binWeight[bin] += w;
            binR[bin] += r * w;
            binG[bin] += g * w;
            binB[bin] += b * w;
        }

        int bestBin = -1;
        double bestScore = 0;
        for (int i = 0; i < HueBins; i++)
        {
            if (binWeight[i] > bestScore)
            {
                bestScore = binWeight[i];
                bestBin = i;
            }
        }

        Color primary;
        if (bestBin >= 0 && bestScore > 0)
        {
            primary = Color.FromRgb(
                (byte)Math.Clamp(binR[bestBin] / binWeight[bestBin], 0, 255),
                (byte)Math.Clamp(binG[bestBin] / binWeight[bestBin], 0, 255),
                (byte)Math.Clamp(binB[bestBin] / binWeight[bestBin], 0, 255));
        }
        else if (totalW > 0)
        {
            primary = Color.FromRgb(
                (byte)Math.Clamp(avgR / totalW, 0, 255),
                (byte)Math.Clamp(avgG / totalW, 0, 255),
                (byte)Math.Clamp(avgB / totalW, 0, 255));
        }
        else
        {
            primary = Color.Parse("#9366FF");
        }

        primary = NormalizeAmbientColor(primary, minSat: 0.48, minLum: 0.42, maxLum: 0.64);

        // Find distinct secondary color at least 2 bins (~40 deg) away
        int secondBin = -1;
        double secondScore = 0;
        if (bestBin >= 0)
        {
            for (int i = 0; i < HueBins; i++)
            {
                var dist = Math.Abs(i - bestBin);
                var circularDist = Math.Min(dist, HueBins - dist);
                if (circularDist < 2) continue;

                if (binWeight[i] > secondScore)
                {
                    secondScore = binWeight[i];
                    secondBin = i;
                }
            }
        }

        Color secondary;
        if (secondBin >= 0 && secondScore >= bestScore * 0.14)
        {
            var rawSecondary = Color.FromRgb(
                (byte)Math.Clamp(binR[secondBin] / binWeight[secondBin], 0, 255),
                (byte)Math.Clamp(binG[secondBin] / binWeight[secondBin], 0, 255),
                (byte)Math.Clamp(binB[secondBin] / binWeight[secondBin], 0, 255));
            secondary = NormalizeAmbientColor(rawSecondary, minSat: 0.44, minLum: 0.36, maxLum: 0.60);
        }
        else
        {
            RgbToHsl(primary.R, primary.G, primary.B, out var h, out var s, out var l);
            secondary = HslToRgb((h + 38.0) % 360.0, Math.Max(0.45, s), Math.Clamp(l - 0.08, 0.32, 0.58));
        }

        return (primary, secondary);
    }

    private static byte[] BoxGaussianBlurBgra(byte[] src, int w, int h, int passes)
    {
        var cur = (byte[])src.Clone();
        var tmp = new byte[cur.Length];

        for (int p = 0; p < passes; p++)
        {
            // Horizontal 5-tap separable kernel [1, 4, 6, 4, 1] / 16
            for (int y = 0; y < h; y++)
            {
                var row = y * w;
                for (int x = 0; x < w; x++)
                {
                    int b = 0, g = 0, r = 0;
                    ReadOnlySpan<int> offsets = [-2, -1, 0, 1, 2];
                    ReadOnlySpan<int> weights = [1, 4, 6, 4, 1];
                    for (int k = 0; k < 5; k++)
                    {
                        var sx = Math.Clamp(x + offsets[k], 0, w - 1);
                        var idx = (row + sx) * 4;
                        var wt = weights[k];
                        b += cur[idx] * wt;
                        g += cur[idx + 1] * wt;
                        r += cur[idx + 2] * wt;
                    }
                    var outIdx = (row + x) * 4;
                    tmp[outIdx] = (byte)(b >> 4);
                    tmp[outIdx + 1] = (byte)(g >> 4);
                    tmp[outIdx + 2] = (byte)(r >> 4);
                    tmp[outIdx + 3] = 255;
                }
            }

            // Vertical 5-tap separable kernel [1, 4, 6, 4, 1] / 16
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int b = 0, g = 0, r = 0;
                    ReadOnlySpan<int> offsets = [-2, -1, 0, 1, 2];
                    ReadOnlySpan<int> weights = [1, 4, 6, 4, 1];
                    for (int k = 0; k < 5; k++)
                    {
                        var sy = Math.Clamp(y + offsets[k], 0, h - 1);
                        var idx = (sy * w + x) * 4;
                        var wt = weights[k];
                        b += tmp[idx] * wt;
                        g += tmp[idx + 1] * wt;
                        r += tmp[idx + 2] * wt;
                    }
                    var outIdx = (y * w + x) * 4;
                    cur[outIdx] = (byte)(b >> 4);
                    cur[outIdx + 1] = (byte)(g >> 4);
                    cur[outIdx + 2] = (byte)(r >> 4);
                    cur[outIdx + 3] = 255;
                }
            }
        }

        return cur;
    }

    private static Color NormalizeAmbientColor(Color c, double minSat, double minLum, double maxLum)
    {
        RgbToHsl(c.R, c.G, c.B, out var h, out var s, out var l);
        if (s > 0.08)
            s = Math.Max(s, minSat);
        l = Math.Clamp(l, minLum, maxLum);
        return HslToRgb(h, s, l);
    }

    private static void RgbToHsl(byte rByte, byte gByte, byte bByte, out double h, out double s, out double l)
    {
        double r = rByte / 255.0;
        double g = gByte / 255.0;
        double b = bByte / 255.0;

        double max = Math.Max(r, Math.Max(g, b));
        double min = Math.Min(r, Math.Min(g, b));
        l = (max + min) * 0.5;

        if (Math.Abs(max - min) < 1e-5)
        {
            h = 0;
            s = 0;
            return;
        }

        double d = max - min;
        s = l > 0.5 ? d / (2.0 - max - min) : d / (max + min);

        if (max == r)
            h = (g - b) / d + (g < b ? 6.0 : 0.0);
        else if (max == g)
            h = (b - r) / d + 2.0;
        else
            h = (r - g) / d + 4.0;

        h *= 60.0;
    }

    private static Color HslToRgb(double h, double s, double l)
    {
        if (s <= 0.001)
        {
            byte v = (byte)Math.Clamp(Math.Round(l * 255.0), 0, 255);
            return Color.FromRgb(v, v, v);
        }

        double q = l < 0.5 ? l * (1.0 + s) : l + s - l * s;
        double p = 2.0 * l - q;
        double hk = (h % 360.0) / 360.0;

        return Color.FromRgb(
            HueToByte(p, q, hk + 1.0 / 3.0),
            HueToByte(p, q, hk),
            HueToByte(p, q, hk - 1.0 / 3.0));
    }

    private static byte HueToByte(double p, double q, double t)
    {
        if (t < 0) t += 1.0;
        if (t > 1) t -= 1.0;

        double c = t < 1.0 / 6.0 ? p + (q - p) * 6.0 * t
            : t < 0.5 ? q
            : t < 2.0 / 3.0 ? p + (q - p) * (2.0 / 3.0 - t) * 6.0
            : p;

        return (byte)Math.Clamp(Math.Round(c * 255.0), 0, 255);
    }
}
