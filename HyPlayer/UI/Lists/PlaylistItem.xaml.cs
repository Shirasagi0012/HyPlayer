using System;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Application.Loading;
using HyPlayer.Application.Navigation;
using HyPlayer.Application.Notifications;
using HyPlayer.Domain;
using HyPlayer.Domain.Music;
using HyPlayer.Domain.Navigation;
using HyPlayer.Domain.Settings;
using HyPlayer.PlayCore.Abstraction.Interfaces.ProvidableItem;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;

namespace HyPlayer.UI.Lists;

public sealed partial class PlaylistItem : UserControl
{
    private readonly IContainerManagementProvidable _containerManagement =
        Ioc.Default.GetRequiredService<IContainerManagementProvidable>();

    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();

    private readonly IPlaylistCollectionChangeNotifier _playlistCollectionChangeNotifier =
        Ioc.Default.GetRequiredService<IPlaylistCollectionChangeNotifier>();

    private readonly UISettings _setting = Ioc.Default.GetRequiredService<UISettings>();
    private readonly ContainerBase? _playList;

    public PlaylistItem()
    {
        InitializeComponent();
    }

    public PlaylistItem(ContainerBase playList)
    {
        _playList = playList;
        InitializeComponent();
    }

    private void UIElement_OnTapped(object? sender, TappedEventArgs e)
    {
        if (_playList?.ActualId is { Length: > 0 } id &&
            Ioc.Default.GetService<IAppRouteNavigator>() is { } navigator)
            _ = navigator.NavigateAsync(new AppRoute.Playlist(id));
    }

    private void UIElement_OnPointerEntered(object? sender, PointerEventArgs e)
    {
        PlayAllBtn.Opacity = 1;
    }

    private void UIElement_OnPointerExited(object? sender, PointerEventArgs e)
    {
        PlayAllBtn.Opacity = 0;
    }

    private async void PlayAllBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_playList?.ActualId is { Length: > 0 } id &&
            Ioc.Default.GetService<IAppRouteNavigator>() is { } navigator)
            await navigator.PlayAsync(new MusicResource.Playlist(id));
    }

    private async void ItemPublicPlayList_Click(object? sender, RoutedEventArgs e)
    {
        if (_playList is null) return;
        try
        {
            await _containerManagement.SetContainerPrivacyAsync(_playList.ActualId, true);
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
        if (_playList is null) return;
        try
        {
            await _containerManagement.DeleteContainerAsync(_playList.ActualId);
            _notification.ShowMessage("成功删除");
            _playlistCollectionChangeNotifier.NotifyChanged();
            Ioc.Default.GetService<IAppRouteNavigator>()?.NavigateRefresh();
        }
        catch (Exception ex)
        {
            _notification.ShowFailure("删除歌单失败", ex);
        }
    }

    private async void UserControl_Loaded(object? sender, RoutedEventArgs e)
    {
        if (_playList is null) return;
        if (_setting.NoImage)
        {
            ImageContainer.Source = null;
        }
        else
        {
            var coverUrl = await TryGetCoverUrlAsync(_playList);
            if (coverUrl is not null)
                ImageContainer.Source = new Uri(coverUrl + "?param=" + StaticSource.PicSizePlaylistItemCover);
        }

        TextBlockPLName.Text = _playList.Name;
        ToolTip.SetTip(TextBlockPLName, _playList.Name);
        TextBlockPLAuthor.Text = await TryGetCreatorNameAsync(_playList) ?? string.Empty;
    }

    private static async Task<string?> TryGetCoverUrlAsync(ContainerBase container)
    {
        if (container is not IHasCover coverProvider)
            return null;

        var result = await coverProvider.GetCoverAsync();
        return result is IResourceResultOf<Uri?> uriResult
            ? (await uriResult.GetResourceAsync())?.GetLeftPart(UriPartial.Path)
            : null;
    }

    private static async Task<string?> TryGetCreatorNameAsync(ContainerBase container)
    {
        if (container is not IHasCreators creatorsProvider)
            return null;

        var creators = await creatorsProvider.GetCreatorsAsync();
        return creators?.FirstOrDefault()?.Name;
    }
}
