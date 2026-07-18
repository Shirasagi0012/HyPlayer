using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Classes;
using HyPlayer.NeteaseApi;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.User;
using HyPlayer.NeteaseApi.Bases;
using HyPlayer.Services.Abstractions;

namespace HyPlayer.Pages;

/// <summary>
/// Displays local playback history and the user's remote playback rankings.
/// </summary>
public sealed partial class History : UserControl
{
    private readonly NeteaseCloudMusicApiHandler _api =
        Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
    private readonly INotificationService _notification =
        Ioc.Default.GetRequiredService<INotificationService>();
    private readonly IAuthService _auth = Ioc.Default.GetRequiredService<IAuthService>();

    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private readonly CancellationToken _cancellationToken;
    private Task? _songRankWeekLoaderTask;
    private Task? _songRankAllLoaderTask;

    public ObservableCollection<NCSong> Songs { get; } = [];

    public History()
    {
        _cancellationToken = _cancellationTokenSource.Token;
        InitializeComponent();
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
        HisModeNavView.SelectedItem = SongHis;
    }

    private async void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        if (_songRankWeekLoaderTask is { IsCompleted: false })
        {
            try
            {
                await _cancellationTokenSource.CancelAsync();
                await _songRankWeekLoaderTask;
            }
            catch (OperationCanceledException)
            {
            }
        }

        if (_songRankAllLoaderTask is { IsCompleted: false })
        {
            try
            {
                await _cancellationTokenSource.CancelAsync();
                await _songRankAllLoaderTask;
            }
            catch (OperationCanceledException)
            {
            }
        }

        _cancellationTokenSource.Dispose();
    }

    private async void NavigationView_SelectionChanged(
        object? sender,
        FANavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not FANavigationViewItem item)
            return;

        switch (item.Name)
        {
            case "SongHis":
                Songs.Clear();
                var historySongs = await HistoryManagement.GetNCSongHistory();
                var songOrder = 0;
                foreach (var song in historySongs)
                {
                    song.Order = songOrder++;
                    Songs.Add(song);
                }
                historySongs.Clear();
                break;
            case "SongRankWeek":
                _songRankWeekLoaderTask = LoadRankWeek();
                break;
            case "SongRankAll":
                _songRankAllLoaderTask = LoadRankAll();
                break;
        }
    }

    private async Task LoadRankAll()
    {
        await LoadRank(async cancellationToken =>
        {
            var response = await _api.RequestAsync<
                UserRecordAllResponse,
                UserRecordRequest,
                UserRecordResponse,
                ErrorResultBase,
                UserRecordActualRequest>(
                NeteaseApis.UserRecordApi,
                new UserRecordRequest
                {
                    UserId = _auth.CurrentUser.Id,
                    RecordType = UserRecordType.All
                },
                cancellationToken);
            return (response.IsError, response.Error?.Message, response.Value?.AllData);
        }, record => record.Song.MapNcSong());
    }

    private async Task LoadRankWeek()
    {
        await LoadRank(async cancellationToken =>
        {
            var response = await _api.RequestAsync<
                UserRecordWeekResponse,
                UserRecordRequest,
                UserRecordResponse,
                ErrorResultBase,
                UserRecordActualRequest>(
                NeteaseApis.UserRecordApi,
                new UserRecordRequest
                {
                    UserId = _auth.CurrentUser.Id,
                    RecordType = UserRecordType.WeekData
                },
                cancellationToken);
            return (response.IsError, response.Error?.Message, response.Value?.WeekData);
        }, record => record.Song.MapNcSong());
    }

    private async Task LoadRank<TRecord>(
        Func<CancellationToken, Task<(bool IsError, string? ErrorMessage, TRecord[]? Records)>> requestRank,
        Func<TRecord, NCSong> mapSong)
    {
        Songs.Clear();
        _cancellationToken.ThrowIfCancellationRequested();
        try
        {
            var result = await requestRank(_cancellationToken);
            if (result.IsError)
            {
                _notification.ShowMessage("获取播放记录失败", result.ErrorMessage);
                return;
            }

            var rankData = result.Records ?? [];
            for (var i = 0; i < rankData.Length; i++)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var song = mapSong(rankData[i]);
                song.Order = i;
                Songs.Add(song);
            }
        }
        catch (Exception ex) when (ex is not (TaskCanceledException or OperationCanceledException))
        {
            _notification.ShowMessage("获取播放记录失败", ex.Message);
        }
    }
}
