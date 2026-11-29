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
                var window = new Window
                {
                    Title = "TantiTunes",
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
            var platform = PlatformServicesFactory?.Invoke(null) ?? new NullPlatformServices();
            var vm = new MainViewModel(platform);
            singleView.MainView = new MainView { DataContext = vm };
            _ = vm.InitializeAsync();
        }

        base.OnFrameworkInitializationCompleted();
    }
}
