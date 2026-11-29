using Avalonia.Controls;
using Avalonia.Interactivity;
using Tantify.Core.Models;
using Tantify.UI.ViewModels;

namespace Tantify.UI.Views;

public partial class SettingsView : UserControl
{
    public SettingsView()
    {
        InitializeComponent();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void OnMetadataPluginChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedItem: IMetadataPlugin plugin } && Vm is not null)
            _ = Vm.SetMetadataPluginAsync(plugin.Id);
    }

    private void OnRegionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox cb && cb.SelectedValue is string code && Vm is not null)
            _ = Vm.SetRegionCommand.ExecuteAsync(code);
    }

    private void OnAudioPluginChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedItem: IAudioSourcePlugin plugin } && Vm is not null)
            _ = Vm.SetAudioPluginAsync(plugin.Id);
    }

    private void OnStreamingQualityChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedItem: AudioQuality q } && Vm is not null)
            _ = Vm.SetStreamingQualityAsync(q);
    }

    private void OnDownloadQualityChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedItem: AudioQuality q } && Vm is not null)
            _ = Vm.SetDownloadQualityAsync(q);
    }

    private void OnPreferOfflineChanged(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch ts && Vm is not null)
            _ = Vm.SetPreferOfflineAsync(ts.IsChecked ?? true);
    }

    private void OnAmoledChanged(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch ts && Vm is not null)
            _ = Vm.SetAmoledBlackAsync(ts.IsChecked ?? false);
    }

    private void OnRemoveFolderClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: string folder })
            _ = Vm?.RemoveLocalFolderCommand.ExecuteAsync(folder);
    }

    private void OnAccentClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: string hex })
            _ = Vm?.SetAccentColorCommand.ExecuteAsync(hex);
    }
}
