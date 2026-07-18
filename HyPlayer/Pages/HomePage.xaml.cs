using AsyncAwaitBestPractices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Classes;
using HyPlayer.NeteaseApi;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Playlist;
using HyPlayer.Services.Abstractions;
using HyPlayer.ViewModels;

namespace HyPlayer.Pages;

/// <summary>
/// An empty page that can be used on its own or navigated to within a Frame.
/// </summary>
public sealed partial class HomePage : UserControl
{
    private readonly NeteaseCloudMusicApiHandler _api = Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly INavigationService _navigation = Ioc.Default.GetRequiredService<INavigationService>();

    private HomeViewModel ViewModel => (HomeViewModel)DataContext!;

    public HomePage()
    {
        InitializeComponent();
        DataContext = Ioc.Default.GetRequiredService<HomeViewModel>();
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
    }

    private void RefreshRequested(object? sender, RefreshRequestedEventArgs args)
    {
        var deferral = args.GetDeferral();
        ViewModel.GetDataAsync()
            .ContinueWith(_ => deferral.Complete())
            .SafeFireAndForget();
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        ViewModel.GetDataAsync().SafeFireAndForget();
    }

    private async void MenuFlyoutItem_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { CommandParameter: NCPlayList playList })
            return;

        var playlist = Ioc.Default.GetRequiredService<IPlaylistService>();
        playlist.Clear();
        await playlist.AppendPlayListAsync(playList.PlaylistId);
        playlist.PlaySourceId = $"pl{playList.PlaylistId}";
        await playlist.MoveNextAsync(true);
    }

    private async void ItemPublicPlayList_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { CommandParameter: NCPlayList playList })
            return;

        var result = await _api.RequestAsync(NeteaseApis.PlaylistPrivacyApi,
            new PlaylistPrivacyRequest
            {
                Id = playList.PlaylistId
            });
        if (result.IsError)
        {
            _notification.ShowMessage("公开歌单失败", result.Error?.Message ?? "未知错误");
        }
        else
        {
            _notification.ShowMessage("成功公开歌单");
            _ = (Ioc.Default.GetRequiredService<IUIStateService>().PageBase as BasePage)?.LoadSongList();
        }
    }

    private async void ItemDelPlayList_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { CommandParameter: NCPlayList playList })
            return;

        var result = await _api.RequestAsync(NeteaseApis.PlaylistDeleteApi,
            new PlaylistDeleteRequest
            {
                Id = playList.PlaylistId
            });
        if (result.IsError)
        {
            _notification.ShowMessage("删除歌单失败", result.Error?.Message ?? "未知错误");
        }
        else
        {
            _notification.ShowMessage("成功删除");
            _ = (Ioc.Default.GetRequiredService<IUIStateService>().PageBase as BasePage)?.LoadSongList();
            _navigation.NavigateRefresh();
        }
    }

    private void Card_Tapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control control)
            return;

        var playlist = control.DataContext as NCPlayList;
        _navigation.Navigate(typeof(SongListDetail), playlist);
    }
}
