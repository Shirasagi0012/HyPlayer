using Avalonia.Controls;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.ViewModels;

namespace HyPlayer.Pages;

/// <summary>
/// Displays the user's subscribed albums, artists, and radio channels.
/// </summary>
public sealed partial class PageFavorite : UserControl
{
    public FavoriteViewModel ViewModel => (FavoriteViewModel)DataContext!;

    public PageFavorite()
    {
        DataContext = Ioc.Default.GetRequiredService<FavoriteViewModel>();
        InitializeComponent();
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        NavView.SelectedItem = NavView.MenuItems[0];
    }

    private void NavView_SelectionChanged(
        object? sender,
        FANavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is FANavigationViewItem { Tag: string tag })
            ViewModel.OnSelectionChanged(tag);
    }
}
