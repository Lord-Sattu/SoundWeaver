using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Tantify.Core.Models;
using Tantify.Core.Services.LocalLibrary;

namespace Tantify.UI.Services;

/// <summary>
/// Asynchronous cached artwork loader supporting network cover URLs
/// and embedded TagLibSharp album art from local files.
/// </summary>
public static class ArtworkLoader
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };
    private static readonly ConcurrentDictionary<string, Bitmap?> Cache = new();
    private static readonly LocalLibraryService LocalLib = new();

    public static readonly AttachedProperty<TantifyTrack?> TrackProperty =
        AvaloniaProperty.RegisterAttached<Image, TantifyTrack?>("Track", typeof(ArtworkLoader));

    static ArtworkLoader()
    {
        TrackProperty.Changed.AddClassHandler<Image>(OnTrackChanged);
    }

    public static TantifyTrack? GetTrack(Image element) => element.GetValue(TrackProperty);
    public static void SetTrack(Image element, TantifyTrack? value) => element.SetValue(TrackProperty, value);

    private static async void OnTrackChanged(Image image, AvaloniaPropertyChangedEventArgs args)
    {
        var track = args.NewValue as TantifyTrack;
        image.Source = null;
        if (track is null) return;

        var key = !string.IsNullOrWhiteSpace(track.ArtworkUrl)
            ? track.ArtworkUrl
            : track.LocalPath;

        if (string.IsNullOrWhiteSpace(key)) return;

        if (Cache.TryGetValue(key, out var cached))
        {
            image.Source = cached;
            return;
        }

        Bitmap? loaded = null;
        try
        {
            if (!string.IsNullOrWhiteSpace(track.ArtworkUrl))
            {
                var bytes = await Http.GetByteArrayAsync(track.ArtworkUrl);
                await using var ms = new MemoryStream(bytes);
                loaded = new Bitmap(ms);
            }
            else if (!string.IsNullOrWhiteSpace(track.LocalPath))
            {
                var bytes = await LocalLib.ReadEmbeddedArtworkAsync(track.LocalPath);
                if (bytes is { Length: > 0 })
                {
                    await using var ms = new MemoryStream(bytes);
                    loaded = new Bitmap(ms);
                }
            }
        }
        catch
        {
            loaded = null;
        }

        Cache[key] = loaded;

        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (ReferenceEquals(GetTrack(image), track))
            {
                image.Source = loaded;
            }
        });
    }
}
