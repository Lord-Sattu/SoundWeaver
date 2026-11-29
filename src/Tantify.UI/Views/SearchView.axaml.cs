using Avalonia.Controls;
using Avalonia.Interactivity;
using Tantify.UI.ViewModels;

namespace Tantify.UI.Views;

public partial class SearchView : UserControl
{
    public SearchView()
    {
        InitializeComponent();
    }

    private MainViewModel? Vm => DataContext as MainViewModel;

    private void OnScopeAllClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.SearchScopeIndex = 0;
    }

    private void OnScopeOnlineClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.SearchScopeIndex = 1;
    }

    private void OnScopeLocalClicked(object? sender, RoutedEventArgs e)
    {
        if (Vm is not null) Vm.SearchScopeIndex = 2;
    }

    private void OnQuickTagClicked(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: string tag })
            Vm?.QuickSearchCommand.Execute(tag);
    }
}
