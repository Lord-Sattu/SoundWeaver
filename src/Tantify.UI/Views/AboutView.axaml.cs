using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Tantify.UI.ViewModels;

namespace Tantify.UI.Views;

public partial class AboutView : UserControl
{
    public AboutView()
    {
        InitializeComponent();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void OnBackToSettingsClicked(object? sender, RoutedEventArgs e)
        => Vm?.SelectHomeTabCommand.Execute(4);

    private async void OnOpenGitHubClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            var url = Vm?.DeveloperGitHubUrl ?? "https://github.com/Lord-Sattu/SoundWeaver";
            var launcher = TopLevel.GetTopLevel(this)?.Launcher;
            if (launcher is not null && Uri.TryCreate(url, UriKind.Absolute, out var uri))
            {
                await launcher.LaunchUriAsync(uri);
            }
        }
        catch { }
    }

    private async void OnCopyGitHubClicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            var url = Vm?.DeveloperGitHubUrl ?? "https://github.com/Lord-Sattu/SoundWeaver";
            var clipboard = TopLevel.GetTopLevel(this)?.Clipboard;
            if (clipboard is not null)
            {
                await clipboard.SetTextAsync(url);
                MainViewModel.ShowToastAction?.Invoke("GitHub repository URL copied");
            }
        }
        catch { }
    }
}
