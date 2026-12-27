using Avalonia.Controls;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;

namespace HyPlayer.Features.Library;

public sealed partial class PageFavorite : UserControl
{
    public PageFavorite()
    {
        ViewModel = Ioc.Default.GetRequiredService<FavoriteViewModel>();
        InitializeComponent();
        DataContext = this;
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    public FavoriteViewModel ViewModel { get; }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        if (NavView.MenuItems.Count > 0)
            NavView.SelectedItem = NavView.MenuItems[0];
    }

    private void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        ItemContainer.ReleaseResources();
    }

    private void NavView_SelectionChanged(object? sender, FANavigationViewSelectionChangedEventArgs args)
    {
        ViewModel.OnSelectionChanged(args.SelectedItem as FANavigationViewItem);
    }
}
