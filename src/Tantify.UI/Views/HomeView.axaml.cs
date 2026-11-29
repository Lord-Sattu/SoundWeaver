using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Tantify.UI.ViewModels;

namespace Tantify.UI.Views;

public partial class HomeView : UserControl
{
    public HomeView()
    {
        InitializeComponent();
    }

    private MainViewModel? MainVm =>
        DataContext as MainViewModel ?? this.FindAncestorOfType<MainView>()?.DataContext as MainViewModel;

    private void OnCardPlayClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TrackItemViewModel item })
            _ = MainVm?.PlayTrackCommand.ExecuteAsync(item);
    }

    private void OnPlaySectionClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: CatalogSectionViewModel sec })
            _ = MainVm?.PlaySectionCommand.ExecuteAsync(sec);
    }

    private void OnHomeSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter && MainVm is not null)
        {
            _ = MainVm.SearchFromHomeCommand.ExecuteAsync(null);
        }
        else if (e.Key == Key.Escape && MainVm is not null)
        {
            MainVm.CloseHomeSearchCommand.Execute(null);
        }
    }

    private static TrackItemViewModel? GetTrackFromSender(object? sender)
    {
        if (sender is MenuItem mi && mi.DataContext is TrackItemViewModel item1) return item1;
        if (sender is Control c && c.DataContext is TrackItemViewModel item2) return item2;
        return null;
    }

    private void OnPlayNextClicked(object? sender, RoutedEventArgs e)
    {
        var item = GetTrackFromSender(sender);
        if (item is not null && MainVm is not null)
            MainVm.PlayNextInQueueCommand.Execute(item);
    }

    private void OnAddQueueClicked(object? sender, RoutedEventArgs e)
    {
        var item = GetTrackFromSender(sender);
        if (item is not null && MainVm is not null)
            MainVm.AddToQueueCommand.Execute(item);
    }

    private void OnDownloadClicked(object? sender, RoutedEventArgs e)
    {
        var item = GetTrackFromSender(sender);
        if (item is not null && MainVm is not null)
            _ = MainVm.EnqueueDownloadCommand.ExecuteAsync(item);
    }

    private void OnLikeClicked(object? sender, RoutedEventArgs e)
    {
        var item = GetTrackFromSender(sender);
        if (item is not null && MainVm is not null)
            _ = MainVm.ToggleLikeCommand.ExecuteAsync(item);
    }

    private void OnAddPlaylistClicked(object? sender, RoutedEventArgs e)
    {
        var item = GetTrackFromSender(sender);
        if (item is not null && MainVm is not null)
            MainVm.OpenPlaylistPickerCommand.Execute(item);
    }
}
