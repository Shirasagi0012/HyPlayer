using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using AsyncAwaitBestPractices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Application.Loading;
using HyPlayer.Application.Notifications;
using HyPlayer.Domain.Settings;
using HyPlayer.Platform.SystemServices;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.UI.Lists;

namespace HyPlayer.Features.Playlist;

public sealed partial class SongListDetail : UserControl
{
    private const string DailyRecommendPlaylistId = "daily_recommend";

    private readonly IContainerItemManagementProvidable _containerItemManagement =
        Ioc.Default.GetRequiredService<IContainerItemManagementProvidable>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly UISettings _uiSettings = Ioc.Default.GetRequiredService<UISettings>();

    public SongListDetail()
    {
        ViewModel = Ioc.Default.GetRequiredService<SongListViewModel>();
        ItemActions =
        [
            new ProvidableItemAction
            {
                Text = "从歌单移除",
                CanExecute = _ => ViewModel.IsMySongList && ViewModel.PlayList is not null,
                ExecuteAsync = RemoveItemFromPlaylistAsync
            }
        ];
        InitializeComponent();
        DataContext = this;
        SizeChanged += OnSongListSizeChanged;
        Unloaded += SongListDetail_Unloaded;
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    public SongListViewModel ViewModel { get; }
    public List<ProvidableItemAction> ItemActions { get; }
    public bool ShowHeaderAccent => _uiSettings.ListHeaderAcrylicBlur;

    private void OnSongListSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        RectangleImage.IsVisible = e.NewSize.Width >= 720;
    }

    private async Task RemoveItemFromPlaylistAsync(ProvidableItemRowViewModel row)
    {
        if (ViewModel.PlayList is null || string.IsNullOrWhiteSpace(row.ItemId))
            return;

        try
        {
            await _containerItemManagement.RemoveItemFromContainerAsync(ViewModel.PlayList.ActualId, row.ItemId);
        }
        catch (Exception ex)
        {
            _notification.ShowFailure("移除失败", ex);
            return;
        }

        _notification.ShowMessage("已从歌单移除", row.Title);
        try
        {
            if (!await ViewModel.ReloadFromProviderAsync())
                _notification.ShowMessage("刷新歌单失败", "服务端未返回歌单信息");
        }
        catch (Exception ex)
        {
            _notification.ShowFailure("歌曲已移除，但刷新歌单失败", ex);
        }
    }

    private void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        ContainerSongs.ReleaseResources();
    }

    private void SongListDetail_Unloaded(object? sender, RoutedEventArgs e)
    {
        ViewModel.Dispose();
        Unloaded -= SongListDetail_Unloaded;
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        if (e.Parameter is ContainerBase playList)
        {
            ViewModel.IsDailyRecommend = playList.ActualId == DailyRecommendPlaylistId;
            ViewModel.LoadPageData(playList).SafeFireAndForget();
        }
        else if (e.Parameter is not null)
        {
            var pid = e.Parameter.ToString();
            if (!string.IsNullOrWhiteSpace(pid))
            {
                ViewModel.IsDailyRecommend = false;
                ViewModel.LoadPageData(pid, true).SafeFireAndForget();
            }
        }
    }

    private async void BtnShare_Clicked(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.PlayList?.ActualId is not { Length: > 0 } id) return;
        var link = $"https://music.163.com/#/playlist?id={id}";
        if (await AvaloniaPlatformBridge.TryCopyTextAsync(link))
            _notification.ShowMessage("已复制分享链接", link);
    }

    private async void PlayAll_Click(object? sender, RoutedEventArgs e)
    {
        await ContainerSongs.PlayAllAsync();
    }

    private async void AddAll_Click(object? sender, RoutedEventArgs e)
    {
        await ContainerSongs.AddAllToPlaylistAsync();
    }

    private void DownloadAll_Click(object? sender, RoutedEventArgs e)
    {
        ContainerSongs.DownloadAllLoaded();
    }

    private async void ResetCache_Click(object? sender, RoutedEventArgs e)
    {
        await ViewModel.ResetCacheAsync();
    }
}
