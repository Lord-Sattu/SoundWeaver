using Avalonia.Controls;
using Avalonia.Interactivity;
using Tantify.UI.ViewModels;

namespace Tantify.UI.Views;

public partial class QueueLyricsPanel : UserControl
{
    public QueueLyricsPanel()
    {
        InitializeComponent();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void OnQueueTabClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.SidePanelTabIndex = 0;
    }

    private void OnLyricsTabClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.SidePanelTabIndex = 1;
    }

    private void OnJumpQueueClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TrackItemViewModel item })
            _ = Vm?.JumpToQueueIndexCommand.ExecuteAsync(item);
    }

    private void OnRemoveQueueClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: TrackItemViewModel item })
            Vm?.RemoveFromQueueCommand.Execute(item);
    }

    private void OnLyricLineClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: LyricLineViewModel line })
            Vm?.SeekToLyricCommand.Execute(line);
    }
}
