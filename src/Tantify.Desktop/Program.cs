using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Tantify.UI;
using Tantify.UI.ViewModels;
using Tantify.UI.Views;

namespace Tantify.Desktop;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        App.DesktopWindowFactory = _ignored =>
        {
            var window = new Window
            {
                Title = "SoundWeaver",
                Width = 1280,
                Height = 820,
                MinWidth = 880,
                MinHeight = 620,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ExtendClientAreaToDecorationsHint = true,
                WindowDecorations = WindowDecorations.BorderOnly,
                ExtendClientAreaTitleBarHeightHint = 44,
                Background = Brushes.Transparent,
                TransparencyLevelHint =
                [
                    WindowTransparencyLevel.AcrylicBlur,
                    WindowTransparencyLevel.Mica,
                    WindowTransparencyLevel.Blur,
                    WindowTransparencyLevel.None
                ]
            };

            var iconPath = System.IO.Path.Combine(AppContext.BaseDirectory, "icon.ico");
            if (System.IO.File.Exists(iconPath))
            {
                window.Icon = new WindowIcon(iconPath);
            }

            var platform = new DesktopPlatformServices(window);
            var vm = new MainViewModel(platform);
            window.Content = new MainView { DataContext = vm };
            window.Closed += (_, _) => vm.Dispose();
            _ = vm.InitializeAsync();
            return window;
        };

        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont();
#if DEBUG
        builder = builder.LogToTrace();
#endif
        return builder;
    }
}
