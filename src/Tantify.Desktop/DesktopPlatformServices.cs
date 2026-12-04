using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Tantify.Core.Models;
using Tantify.Core.Services.LocalLibrary;
using Tantify.UI.Services;

namespace Tantify.Desktop;

public sealed class DesktopPlatformServices : IPlatformServices
{
    private readonly Window _window;

    public DesktopPlatformServices(Window window)
    {
        _window = window;
    }

    public bool IsDesktop => true;

    public async Task<string?> PickFolderAsync(string title)
    {
        var folders = await _window.StorageProvider.OpenFolderPickerAsync(
            new FolderPickerOpenOptions
            {
                Title = title,
                AllowMultiple = false
            });

        var first = folders.FirstOrDefault();
        return first?.TryGetLocalPath();
    }

    public Task<string?> SaveDownloadToSharedFolderAsync(string tempFilePath, TantifyTrack track, string extension)
        => Task.FromResult<string?>(null);

    public async Task<IReadOnlyList<TantifyTrack>> DiscoverSharedDownloadsAsync()
    {
        try
        {
            var music = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);
            if (string.IsNullOrWhiteSpace(music)) return [];
            var dir = Path.Combine(music, "SoundWeaver");
            var legacyDir = Path.Combine(music, "TantiTunes");
            var scanDirs = new[] { dir, legacyDir }.Where(Directory.Exists).ToList();
            if (scanDirs.Count == 0) return [];

            var scanner = new LocalLibraryService();
            var scanned = await scanner.ScanFoldersAsync(scanDirs, minDurationSeconds: 0, minSizeKb: 10);
            return scanned.Select(t => t with
            {
                Id = $"dl-shared-{Math.Abs((t.LocalPath ?? t.Title).GetHashCode(StringComparison.OrdinalIgnoreCase))}",
                SourceKind = TrackSourceKind.Downloaded
            }).ToList();
        }
        catch
        {
            return [];
        }
    }

    public async Task ShareTrackAsync(TantifyTrack track)
    {
        try
        {
            var clipboard = TopLevel.GetTopLevel(_window)?.Clipboard;
            if (clipboard is not null)
            {
                var text = $"Listening to {track.Title} by {track.ArtistDisplay} on SoundWeaver";
                await clipboard.SetTextAsync(text);
            }
        }
        catch { }
    }

    public Task<bool> DeleteLocalAudioFileAsync(string? pathOrUri)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(pathOrUri) && File.Exists(pathOrUri))
            {
                File.Delete(pathOrUri);
                return Task.FromResult(true);
            }
        }
        catch { }
        return Task.FromResult(false);
    }

    public void ApplyAppIconPreset(AppIconPreset preset)
    {
        Dispatcher.UIThread.Post(() =>
        {
            try
            {
                var assetName = preset switch
                {
                    AppIconPreset.Circle => "icon_circle.png",
                    AppIconPreset.Square => "icon_square.png",
                    _ => "icon_rounded.png"
                };
                var uri = new Uri($"avares://Tantify.UI/Assets/{assetName}");
                if (AssetLoader.Exists(uri))
                {
                    using var stream = AssetLoader.Open(uri);
                    _window.Icon = new WindowIcon(stream);
                }
            }
            catch { }
        });
    }
    public void MinimizeWindow() => _window.WindowState = WindowState.Minimized;

    public void ToggleMaximizeWindow()
        => _window.WindowState = _window.WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    public void CloseWindow() => _window.Close();
}
