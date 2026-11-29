using Avalonia.Controls;
using Avalonia.Platform.Storage;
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

    public void MinimizeWindow() => _window.WindowState = WindowState.Minimized;

    public void ToggleMaximizeWindow()
        => _window.WindowState = _window.WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;

    public void CloseWindow() => _window.Close();
}
