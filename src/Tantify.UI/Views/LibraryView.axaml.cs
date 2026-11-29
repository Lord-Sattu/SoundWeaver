using Avalonia.Controls;
using Avalonia.Interactivity;
using Tantify.UI.ViewModels;

namespace Tantify.UI.Views;

public partial class LibraryView : UserControl
{
    public LibraryView()
    {
        InitializeComponent();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void OnTabPlaylists(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.LibraryTabIndex = 0;
    }

    private void OnTabLiked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.LibraryTabIndex = 1;
    }

    private void OnTabLocal(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.LibraryTabIndex = 2;
    }

    private void OnTabDownloads(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.LibraryTabIndex = 3;
    }

    private void OnOpenPlaylistClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: PlaylistViewModel pl })
            Vm?.OpenPlaylistCommand.Execute(pl);
    }

    private void OnPlayPlaylistClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: PlaylistViewModel pl })
            _ = Vm?.PlayPlaylistCommand.ExecuteAsync(pl);
    }

    private void OnDeletePlaylistClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: PlaylistViewModel pl })
            _ = Vm?.DeletePlaylistCommand.ExecuteAsync(pl);
    }

    private void OnBackFromPlaylistClicked(object? sender, RoutedEventArgs e)
        => Vm?.ClosePlaylistCommand.Execute(null);

    private void OnPlaySelectedPlaylistClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm?.SelectedPlaylist is { } pl)
            _ = Vm.PlayPlaylistCommand.ExecuteAsync(pl);
    }

    private void OnCancelDownloadClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: DownloadTaskViewModel task })
            Vm?.CancelDownloadCommand.Execute(task);
    }

    private void OnRetryDownloadClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: DownloadTaskViewModel task })
            _ = Vm?.RetryDownloadCommand.ExecuteAsync(task);
    }

    private void OnDeleteDownloadClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TrackItemViewModel item })
            _ = Vm?.DeleteDownloadCommand.ExecuteAsync(item);
    }
}
