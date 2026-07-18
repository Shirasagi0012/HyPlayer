using System;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Classes;
using HyPlayer.NeteaseApi;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Playlist;
using HyPlayer.Pages;
using HyPlayer.Services.Abstractions;

namespace HyPlayer.Controls;

public sealed partial class PlaylistItem : UserControl
{
    private readonly NCPlayList _playList = null!;
    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();
    private readonly NeteaseCloudMusicApiHandler _api =
        Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
    private readonly INotificationService _notification =
        Ioc.Default.GetRequiredService<INotificationService>();
    private readonly IPlaylistService _playlist = Ioc.Default.GetRequiredService<IPlaylistService>();
    private readonly INavigationService _navigation = Ioc.Default.GetRequiredService<INavigationService>();
    private readonly IUIStateService _uiState = Ioc.Default.GetRequiredService<IUIStateService>();

    public PlaylistItem()
    {
        InitializeComponent();
    }

    public PlaylistItem(NCPlayList playList)
    {
        _playList = playList;
        InitializeComponent();
    }

    public NCPlayList PlayList => _playList;

    private void UIElement_OnTapped(object? sender, TappedEventArgs e) =>
        _navigation.Navigate(typeof(SongListDetail), _playList);

    private void UIElement_OnPointerEntered(object? sender, PointerEventArgs e) =>
        SetPointerVisualState(true);

    private void UIElement_OnPointerExited(object? sender, PointerEventArgs e) =>
        SetPointerVisualState(false);

    private void UIElement_OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e) =>
        SetPointerVisualState(false);

    private void SetPointerVisualState(bool isPointerOver)
    {
        if (ImageContainer.RenderTransform is TranslateTransform transform)
            transform.Y = isPointerOver ? -20 : 0;
        PlayAllBtn.Opacity = isPointerOver ? 1 : 0;
    }

    private async void PlayAllBtn_Click(object? sender, RoutedEventArgs e)
    {
        _playlist.Clear();
        await _playlist.AppendPlayListAsync(_playList.PlaylistId);
        _playlist.PlaySourceId = $"pl{_playList.PlaylistId}";
        await _playlist.MoveNextAsync(true);
    }

    private async void ItemPublicPlayList_Click(object? sender, RoutedEventArgs e)
    {
        var result = await _api.RequestAsync(NeteaseApis.PlaylistPrivacyApi,
            new PlaylistPrivacyRequest
            {
                Id = _playList.PlaylistId
            });
        if (result.IsError)
        {
            _notification.ShowMessage("公开歌单失败", result.Error?.Message ?? "未知错误");
        }
        else
        {
            _notification.ShowMessage("成功公开歌单");
            _ = (_uiState.PageBase as BasePage)?.LoadSongList();
        }
    }

    private async void ItemDelPlayList_Click(object? sender, RoutedEventArgs e)
    {
        var result = await _api.RequestAsync(NeteaseApis.PlaylistDeleteApi,
            new PlaylistDeleteRequest
            {
                Id = _playList.PlaylistId
            });
        if (result.IsError)
        {
            _notification.ShowMessage("删除歌单失败", result.Error?.Message ?? "未知错误");
        }
        else
        {
            _notification.ShowMessage("成功删除");
            _ = (_uiState.PageBase as BasePage)?.LoadSongList();
            _navigation.NavigateRefresh();
        }
    }

    private void UserControl_Loaded(object? sender, RoutedEventArgs e)
    {
        ImageContainer.Source = _setting.noImage || _playList.Cover is null
            ? null
            : new Uri(_playList.Cover + "?param=" + StaticSource.PICSIZE_PLAYLIST_ITEM_COVER);
        TextBlockPLName.Text = _playList.Name;
        TextBlockPLAuthor.Text = _playList.Creator.Name ?? "网易云音乐";
        SetPointerVisualState(false);
    }
}
