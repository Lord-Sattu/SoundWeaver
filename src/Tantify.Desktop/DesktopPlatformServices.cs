using Avalonia;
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
    private bool _subscribedPlatformColors;
    private bool _isMiniPlayerActive;
    private double _savedWidth = 1280;
    private double _savedHeight = 820;
    private PixelPoint _savedPosition;
    private WindowState _savedWindowState = WindowState.Normal;
    private bool _hasSavedBounds;

    public DesktopPlatformServices(Window window)
    {
        _window = window;
        EnsurePlatformSettingsSubscribed();
    }

    public bool IsDesktop => true;
    public event Action<string?>? SystemAccentChanged;

    private void EnsurePlatformSettingsSubscribed()
    {
        if (_subscribedPlatformColors) return;
        try
        {
            if (Application.Current?.PlatformSettings is { } ps)
            {
                _subscribedPlatformColors = true;
                ps.ColorValuesChanged += (_, _) => SystemAccentChanged?.Invoke(GetSystemAccentHex());
            }
        }
        catch { }
    }

    public string? GetSystemAccentHex()
    {
        try
        {
            EnsurePlatformSettingsSubscribed();
            var accent = Application.Current?.PlatformSettings?.GetColorValues().AccentColor1;
            if (accent is { A: > 0 } c)
                return $"#{c.R:X2}{c.G:X2}{c.B:X2}";
        }
        catch { }
        return null;
    }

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
    public void SetMiniPlayerMode(bool enabled)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_isMiniPlayerActive == enabled)
                return;

            _isMiniPlayerActive = enabled;
            if (enabled)
            {
                _savedWindowState = _window.WindowState;
                if (_window.WindowState != WindowState.Normal)
                    _window.WindowState = WindowState.Normal;

                _savedWidth = Math.Max(880, _window.Width);
                _savedHeight = Math.Max(620, _window.Height);
                _savedPosition = _window.Position;
                _hasSavedBounds = true;

                _window.MinWidth = 340;
                _window.MinHeight = 154;
                _window.Width = 392;
                _window.Height = 172;
                _window.Topmost = true;
            }
            else
            {
                _window.Topmost = false;
                _window.MinWidth = 880;
                _window.MinHeight = 620;
                if (_hasSavedBounds)
                {
                    _window.Width = _savedWidth;
                    _window.Height = _savedHeight;
                    _window.Position = _savedPosition;
                    if (_savedWindowState == WindowState.Maximized)
                        _window.WindowState = WindowState.Maximized;
                }
                else
                {
                    _window.Width = 1280;
                    _window.Height = 820;
                }
            }
        });
    }

    public void MinimizeWindow() => _window.WindowState = WindowState.Minimized;

    public void ToggleMaximizeWindow()
        => _window.WindowState = _window.WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    public void CloseWindow() => _window.Close();
}
