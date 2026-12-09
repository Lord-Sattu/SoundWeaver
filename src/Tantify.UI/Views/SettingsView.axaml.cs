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

    private void OnBackToMusicClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null)
            Vm.BackToMusicCommand.Execute(null);
    }

    private void OnMetadataPluginChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedItem: IMetadataPlugin plugin } &&
            Vm is not null &&
            !string.Equals(Vm.Preferences.ActiveMetadataPluginId, plugin.Id, StringComparison.Ordinal))
        {
            _ = Vm.SetMetadataPluginAsync(plugin.Id);
        }
    }

    private void OnRegionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox cb &&
            cb.SelectedValue is string code &&
            Vm is not null &&
            !string.Equals(Vm.Preferences.CountryCode, code, StringComparison.OrdinalIgnoreCase))
        {
            _ = Vm.SetRegionCommand.ExecuteAsync(code);
        }
    }

    private void OnAudioPluginChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedItem: IAudioSourcePlugin plugin } &&
            Vm is not null &&
            !string.Equals(Vm.Preferences.ActiveAudioPluginId, plugin.Id, StringComparison.Ordinal))
        {
            _ = Vm.SetAudioPluginAsync(plugin.Id);
        }
    }

    private void OnStreamingQualityChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedItem: AudioQuality q } &&
            Vm is not null &&
            Vm.Preferences.StreamingQuality != q)
        {
            _ = Vm.SetStreamingQualityAsync(q);
        }
    }

    private void OnDownloadQualityChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (sender is ComboBox { SelectedItem: AudioQuality q } &&
            Vm is not null &&
            Vm.Preferences.DownloadQuality != q)
        {
            _ = Vm.SetDownloadQualityAsync(q);
        }
    }

    private void OnPreferOfflineChanged(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch ts && Vm is not null)
        {
            var next = ts.IsChecked ?? true;
            if (Vm.Preferences.PreferOfflineFiles != next)
                _ = Vm.SetPreferOfflineAsync(next);
        }
    }

    private void OnSystemAccentSyncChanged(object? sender, RoutedEventArgs e)
    {
        if (sender is ToggleSwitch ts && Vm is not null)
        {
            var next = ts.IsChecked ?? false;
            if (Vm.Preferences.SyncAccentWithSystem != next)
                _ = Vm.SetSystemAccentSyncAsync(next);
        }
    }

    private void OnRemoveFolderClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: string folder })
            _ = Vm?.RemoveLocalFolderCommand.ExecuteAsync(folder);
    }
}
