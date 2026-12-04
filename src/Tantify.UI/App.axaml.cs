using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Tantify.UI.Services;
using Tantify.UI.ViewModels;
using Tantify.UI.Views;

namespace Tantify.UI;

public partial class App : Application
{
    public static Func<Window?, IPlatformServices>? PlatformServicesFactory { get; set; }
    public static Func<MainViewModel, Window>? DesktopWindowFactory { get; set; }
    public static MainViewModel? CurrentMainViewModel { get; private set; }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            if (DesktopWindowFactory is not null)
            {
                var window = DesktopWindowFactory(null!);
                desktop.MainWindow = window;
            }
            else
            {
                var vm = new MainViewModel();
                CurrentMainViewModel = vm;
                var window = new Window
                {
                    Title = "SoundWeaver",
                    Width = 1280,
                    Height = 820,
                    Content = new MainView { DataContext = vm }
                };
                desktop.MainWindow = window;
                _ = vm.InitializeAsync();
            }
        }
        else if (ApplicationLifetime is ISingleViewApplicationLifetime singleView)
        {
            try
            {
                var platform = PlatformServicesFactory?.Invoke(null) ?? new NullPlatformServices();
                var vm = new MainViewModel(platform);
                CurrentMainViewModel = vm;
                singleView.MainView = new MainView { DataContext = vm };
                _ = vm.InitializeAsync();
            }
            catch (Exception ex)
            {
                singleView.MainView = new ContentControl
                {
                    Content = new TextBlock
                    {
                        Text = $"Startup error: {ex.Message}\n{ex.StackTrace}",
                        Margin = new Thickness(24),
                        Foreground = Avalonia.Media.Brushes.White,
                        TextWrapping = Avalonia.Media.TextWrapping.Wrap
                    }
                };
            }
        }

        base.OnFrameworkInitializationCompleted();
    }
}
