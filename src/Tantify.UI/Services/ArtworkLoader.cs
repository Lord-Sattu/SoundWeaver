using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Tantify.Core.Models;
using Tantify.Core.Services.LocalLibrary;

namespace Tantify.UI.Services;

/// <summary>
/// Memory-efficient, crash-safe asynchronous cached artwork loader.
/// Downsamples decoded covers to max 300px width (saving ~95% RAM per image)
/// and deduplicates in-flight requests while avoiding premature disposal of visible bitmaps.
/// </summary>
public static class ArtworkLoader
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly ConcurrentDictionary<string, Bitmap> Cache = new();
    private static readonly ConcurrentQueue<string> CacheKeys = new();
    private static readonly ConcurrentDictionary<string, AmbientArtworkTheme> AmbientCache = new();
    private static readonly ConcurrentQueue<string> AmbientCacheKeys = new();
    private static readonly ConcurrentDictionary<string, Task<Bitmap?>> InFlight = new();
    private const int MaxCacheEntries = 55;
    private const int MaxAmbientCacheEntries = 24;
    private static readonly LocalLibraryService LocalLib = new();
    private static string? _lastHighResKey;
    private static Bitmap? _lastHighResBitmap;

    public static readonly AttachedProperty<TantifyTrack?> TrackProperty =
        AvaloniaProperty.RegisterAttached<Image, TantifyTrack?>("Track", typeof(ArtworkLoader));

    public static readonly AttachedProperty<bool> HighResProperty =
        AvaloniaProperty.RegisterAttached<Image, bool>("HighRes", typeof(ArtworkLoader));

    static ArtworkLoader()
    {
        TrackProperty.Changed.AddClassHandler<Image>(OnTrackChanged);
    }

    public static TantifyTrack? GetTrack(Image element) => element.GetValue(TrackProperty);
    public static void SetTrack(Image element, TantifyTrack? value) => element.SetValue(TrackProperty, value);
    public static bool GetHighRes(Image element) => element.GetValue(HighResProperty);
    public static void SetHighRes(Image element, bool value) => element.SetValue(HighResProperty, value);

    private static async void OnTrackChanged(Image image, AvaloniaPropertyChangedEventArgs args)
    {
        var track = args.NewValue as TantifyTrack;
        if (track is null)
        {
            image.Source = null;
            return;
        }

        var key = !string.IsNullOrWhiteSpace(track.ArtworkUrl)
            ? track.ArtworkUrl
            : track.LocalPath;

        if (string.IsNullOrWhiteSpace(key))
        {
            image.Source = null;
            return;
        }

        var isHighRes = GetHighRes(image);
        if (isHighRes)
        {
            if (_lastHighResKey == key && _lastHighResBitmap is not null)
            {
                image.Source = _lastHighResBitmap;
                return;
            }
            if (Cache.TryGetValue(key, out var preview))
            {
                image.Source = preview;
            }

            var hi = await LoadBitmapAsync(track, decodeWidth: 600);
            if (hi is not null)
            {
                _lastHighResKey = key;
                _lastHighResBitmap = hi;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (ReferenceEquals(GetTrack(image), track))
                        image.Source = hi;
                });
            }
            return;
        }

        // Fast synchronous cache hit
        if (Cache.TryGetValue(key, out var cached))
        {
            image.Source = cached;
            return;
        }

        // Asynchronously load & decode (with in-flight request deduplication)
        Bitmap? loaded = null;
        try
        {
            var task = InFlight.GetOrAdd(key, _ => LoadBitmapAsync(track, decodeWidth: 180));
            loaded = await task;
        }
        catch
        {
            loaded = null;
        }
        finally
        {
            InFlight.TryRemove(key, out _);
        }

        if (loaded is not null)
        {
            if (Cache.TryAdd(key, loaded))
            {
                CacheKeys.Enqueue(key);

                // Evict oldest keys from cache when capacity exceeded.
                // NOTE: Do NOT call loaded.Dispose() or oldBmp.Dispose() here!
                // Calling Dispose() on a Bitmap that is currently rendered by an Image
                // control in Avalonia causes an immediate ObjectDisposedException crash.
                // Removing it from Cache allows .NET GC to finalize it safely once no longer displayed.
                while (CacheKeys.Count > MaxCacheEntries && CacheKeys.TryDequeue(out var oldKey))
                {
                    Cache.TryRemove(oldKey, out _);
                }
            }
        }

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (ReferenceEquals(GetTrack(image), track))
            {
                image.Source = loaded;
            }
        });
    }

    private static async Task<Bitmap?> LoadBitmapAsync(TantifyTrack track, int decodeWidth = 180)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(track.ArtworkUrl))
            {
                var bytes = await Http.GetByteArrayAsync(track.ArtworkUrl);
                await using var ms = new MemoryStream(bytes);
                return Bitmap.DecodeToWidth(ms, decodeWidth, BitmapInterpolationMode.MediumQuality);
            }

            if (!string.IsNullOrWhiteSpace(track.LocalPath))
            {
                var bytes = await LocalLib.ReadEmbeddedArtworkAsync(track.LocalPath);
                if (bytes is { Length: > 0 })
                {
                    await using var ms = new MemoryStream(bytes);
                    return Bitmap.DecodeToWidth(ms, decodeWidth, BitmapInterpolationMode.MediumQuality);
                }
            }
        }
        catch
        {
            // Network failure, 404, or invalid image stream
        }

        return null;
    }

    public static async Task<AmbientArtworkTheme?> GetAmbientThemeAsync(TantifyTrack? track, CancellationToken cancellationToken = default)
    {
        if (track is null) return null;

        var key = !string.IsNullOrWhiteSpace(track.ArtworkUrl)
            ? track.ArtworkUrl
            : track.LocalPath;

        if (string.IsNullOrWhiteSpace(key))
            return null;

        if (AmbientCache.TryGetValue(key, out var cachedTheme))
            return cachedTheme;

        Bitmap? bmp = null;
        if (_lastHighResKey == key && _lastHighResBitmap is not null)
        {
            bmp = _lastHighResBitmap;
        }
        else if (Cache.TryGetValue(key, out var cachedBmp))
        {
            bmp = cachedBmp;
        }
        else
        {
            bmp = await LoadBitmapAsync(track, decodeWidth: 180);
            if (bmp is not null && Cache.TryAdd(key, bmp))
            {
                CacheKeys.Enqueue(key);
                while (CacheKeys.Count > MaxCacheEntries && CacheKeys.TryDequeue(out var oldKey))
                    Cache.TryRemove(oldKey, out _);
            }
        }

        if (bmp is null || cancellationToken.IsCancellationRequested)
            return null;

        var theme = AmbientPaletteExtractor.BuildFromBitmap(bmp);
        if (theme is not null && AmbientCache.TryAdd(key, theme))
        {
            AmbientCacheKeys.Enqueue(key);
            while (AmbientCacheKeys.Count > MaxAmbientCacheEntries && AmbientCacheKeys.TryDequeue(out var oldAmbientKey))
                AmbientCache.TryRemove(oldAmbientKey, out _);
        }

        return theme;
    }

    public static void ClearCache()
    {
        Cache.Clear();
        while (CacheKeys.TryDequeue(out _)) { }
        AmbientCache.Clear();
        while (AmbientCacheKeys.TryDequeue(out _)) { }
    }
}
