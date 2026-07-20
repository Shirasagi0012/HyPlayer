#region

using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Classes;
using HyPlayer.NeteaseApi;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Cloud;
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.Playback;
using HyPlayer.Services.Playback.Messages;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Services.Messages;

#endregion

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace HyPlayer.Pages;

/// <summary>
///     可用于自身或导航至 Frame 内部的空白页。
/// </summary>
public sealed partial class MusicCloudPage : UserControl
{
    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();
    private readonly NeteaseCloudMusicApiHandler _api = Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();

    public ObservableCollection<NCSong> Items { get; } = [];
    private int page;
    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private readonly CancellationToken _cancellationToken;
    private Task? _loadResultTask;

    public MusicCloudPage()
    {
        InitializeComponent();
        _cancellationToken = _cancellationTokenSource.Token;
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    public async Task LoadMusicCloudItem()
    {
        _cancellationToken.ThrowIfCancellationRequested();
        var jv = await SimpleCacher.GetOrCreateCacheAsync(CacheType.Login, "userCloud_" + page, async () =>
        {
            var json = await _api.RequestAsync(NeteaseApis.CloudGetApi,
                new CloudGetRequest()
                {
                    Limit = 749,
                    Offset = page * 749
                }, _cancellationToken);
            if (json is { IsError: true, Error.ErrorCode: 405 })
            {
                treashold = ++cooldownTime * 10;
                page--;
                _notification.ShowMessage("贪婪加载被风控", $"渐进加载速度过于快, 将在 {cooldownTime * 10} 秒后尝试继续加载, 正在清洗请求");
            }

            return json.Value;
        });




        var idx = page * 200;
        foreach (var jToken in jv.Songs ?? [])
        {
            _cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var ret = jToken.MapNCSong();
                ret.Order = idx++;
                SongContainer.Songs!.Add(ret);
            }
            catch
            {
                //ignore
            }

            NextPage.IsVisible = jv.HasMore;
        }
    }

    private async void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);

        if (_loadResultTask is { IsCompleted: false })
        {
            try
            {
                _cancellationTokenSource.Cancel();
                await _loadResultTask;
            }
            catch
            {
                //Ignore
            }
        }

        _cancellationTokenSource.Dispose();
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        _loadResultTask = LoadMusicCloudItem();
        if (_setting.greedlyLoadPlayContainerItems)
            WeakReferenceMessenger.Default.Register<GlobalSecondTimerMessage>(this, (r, _) => ((MusicCloudPage)r).GreedlyLoad());
    }

    int treashold = 3;
    int cooldownTime = 0;

    private void GreedlyLoad()
    {
        _ = _notification.InvokeOnUIThread(() =>
        {
            if (treashold > 10)
            {
                treashold--;
                return;
            }

            if (SongContainer.Songs!.Count > 0 && NextPage.IsVisible && treashold-- <= 0)
            {
                LoadNextPage();
                treashold = 3;
            }
            else if (SongContainer.Songs.Count > 0 && !NextPage.IsVisible)
            {
                WeakReferenceMessenger.Default.Unregister<GlobalSecondTimerMessage>(this);
                OnLoadedAllSongs();
            }
        });
    }

    public void OnLoadedAllSongs()
    {
        var _playlist = Ioc.Default.GetRequiredService<IPlaylistService>();
        if (_setting.AutoAddGreedilyLoadedSongsToPlayList && _playlist.PlaySourceId == "Content")
        {
            _playlist.AppendNcSongRange(SongContainer.Songs!.ToList());
        }
    }

    private void NextPage_OnClickPage_OnClick(object? sender, RoutedEventArgs e) => LoadNextPage();

    private void LoadNextPage()
    {
        page++;
        _loadResultTask = LoadMusicCloudItem();
    }

    private async void BtnRefresh_OnClick(object? sender, RoutedEventArgs e)
    {
        await SimpleCacher.ResetCacheAsync(CacheType.Login, "userCloud_", true);
        SongContainer.Songs!.Clear();
        page = 0;
        _loadResultTask = LoadMusicCloudItem();
    }
}
