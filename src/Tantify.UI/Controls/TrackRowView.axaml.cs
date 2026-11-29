using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Tantify.UI.ViewModels;

namespace Tantify.UI.Controls;

public partial class TrackRowView : UserControl
{
    public TrackRowView()
    {
        InitializeComponent();
    }

    private MainViewModel? FindMainVm()
        => this.FindAncestorOfType<Views.MainView>()?.DataContext as MainViewModel;

    private void OnPlayClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TrackItemViewModel item)
            _ = FindMainVm()?.PlayTrackCommand.ExecuteAsync(item);
    }

    private void OnLikeClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TrackItemViewModel item)
            _ = FindMainVm()?.ToggleLikeCommand.ExecuteAsync(item);
    }

    private void OnDownloadClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TrackItemViewModel item)
            _ = FindMainVm()?.EnqueueDownloadCommand.ExecuteAsync(item);
    }

    private void OnPlayNextClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TrackItemViewModel item)
            FindMainVm()?.PlayNextInQueueCommand.Execute(item);
    }

    private void OnAddQueueClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TrackItemViewModel item)
            FindMainVm()?.AddToQueueCommand.Execute(item);
    }

    private void OnAddPlaylistClicked(object? sender, RoutedEventArgs e)
    {
        if (DataContext is TrackItemViewModel item)
            FindMainVm()?.OpenPlaylistPickerCommand.Execute(item);
    }
}
