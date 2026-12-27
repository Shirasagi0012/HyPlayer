using System;
using AsyncAwaitBestPractices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Application.Loading;
using HyPlayer.Application.Notifications;
using HyPlayer.Domain.Music;
using HyPlayer.Domain.Navigation;
using HyPlayer.Features.Playlist;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.Shell.Navigation.Services;
using HyPlayer.UI.Lists;

namespace HyPlayer.Features.Home;

public sealed partial class HomePage : UserControl
{
    private readonly IContainerManagementProvidable _containerManager =
        Ioc.Default.GetRequiredService<IContainerManagementProvidable>();
    private readonly INavigationService _navigation = Ioc.Default.GetRequiredService<INavigationService>();
    private readonly IAppNavigator _navigator = Ioc.Default.GetRequiredService<IAppNavigator>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly IPlaylistCollectionChangeNotifier _playlistCollectionChangeNotifier =
        Ioc.Default.GetRequiredService<IPlaylistCollectionChangeNotifier>();

    public HomePage()
    {
        ViewModel = Ioc.Default.GetRequiredService<HomeViewModel>();
        InitializeComponent();
        DataContext = this;
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    public HomeViewModel ViewModel { get; }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        ViewModel.GetDataAsync().SafeFireAndForget();
    }

    private void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        ViewModel.Cancel();
    }

    private void RefreshButton_Click(object? sender, RoutedEventArgs e)
    {
        ViewModel.GetDataAsync(true).SafeFireAndForget();
    }

    private void ToplistCard_Tapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is HomeContainerCardViewModel playlist)
            _navigation.Navigate(typeof(SongListDetail), playlist.Container);
    }

    private async void RecommendedSongCard_Tapped(object? sender, TappedEventArgs e)
    {
        if ((sender as Control)?.DataContext is ProvidableItemRowViewModel row &&
            !string.IsNullOrEmpty(row.ItemId))
        {
            await _navigator.NavigateAsync(new AppRoute.Song(row.ItemId));
        }
    }

    private void RecommendedSongCard_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsRightButtonPressed) return;
        if (sender is Control control && control.DataContext is ProvidableItemRowViewModel row)
        {
            var flyout = SongPlaylistMenu.ForSong(row.AsPlayableSong);
            flyout?.ShowAt(control);
            e.Handled = true;
        }
    }

    private async void MenuFlyoutItem_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.CommandParameter is not HomeContainerCardViewModel playList ||
            string.IsNullOrEmpty(playList.ActualId))
            return;

        await _navigator.PlayAsync(new MusicResource.Playlist(playList.ActualId));
    }

    private async void ItemPublicPlayList_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.CommandParameter is not HomeContainerCardViewModel playList ||
            string.IsNullOrEmpty(playList.ActualId))
            return;

        try
        {
            await _containerManager.SetContainerPrivacyAsync(playList.ActualId, true);
            _notification.ShowMessage("成功公开歌单");
            _playlistCollectionChangeNotifier.NotifyChanged();
        }
        catch (Exception ex)
        {
            _notification.ShowFailure("公开歌单失败", ex);
        }
    }

    private async void ItemDelPlayList_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as MenuItem)?.CommandParameter is not HomeContainerCardViewModel playList ||
            string.IsNullOrEmpty(playList.ActualId))
            return;

        try
        {
            await _containerManager.DeleteContainerAsync(playList.ActualId);
            _notification.ShowMessage("成功删除");
            _playlistCollectionChangeNotifier.NotifyChanged();
            _navigation.NavigateRefresh();
        }
        catch (Exception ex)
        {
            _notification.ShowFailure("删除歌单失败", ex);
        }
    }
}
