using CommunityToolkit.Mvvm.Messaging;
using HyPlayer.Classes;
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.Playback.Messages;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using System;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Storage.Streams;

namespace HyPlayer.Services.Playback;

/// <summary>
/// 播放通知服务 — 负责 SMTC 显示更新和封面下载。
/// </summary>
public sealed class PlaybackNotificationService : IPlaybackNotificationService
{
    private readonly PlaybackStateService _state;
    private readonly Setting _setting;
    private readonly HttpClient _http;
    private readonly IPlayer _player;

    public PlaybackNotificationService(
        PlaybackStateService state,
        Setting setting,
        HttpClient http,
        IPlayer player)
    {
        _state = state;
        _setting = setting;
        _http = http;
        _player = player;
    }

    /// <inheritdoc />
    public async Task OnTrackChangedAsync(HyPlayItem item)
    {
        if (item == null) return;
        UpdateSmtcDisplayInfo(item);
        
        WeakReferenceMessenger.Default.Send(new TrackChangedMessage(item));

        // 1. 刷新封面
        if (!_setting.noImage)
        {
            await RefreshCoverAsync(item);
            UpdateSmtcThumbnail();
            WeakReferenceMessenger.Default.Send(new CoverChangedMessage(item));
        }
    }

    /// <inheritdoc />
    public async Task RefreshCoverAsync(HyPlayItem item)
    {
        try
        {
            IBuffer buffer;
            if (item.ItemType is HyPlayItemType.Local or HyPlayItemType.LocalProgressive)
            {
                buffer = item.PlayItem.CoverBuffer;
            }
            else
            {
                var coverUrl = item.Album?.Cover;
                if (string.IsNullOrEmpty(coverUrl)) return;

                var url = coverUrl + "?param=" + StaticSource.PICSIZE_AUDIO_PLAYER_COVER;
                using var response = await _http.GetAsync(new Uri(url));
                if (!response.IsSuccessStatusCode) return;

                var bytes = await response.Content.ReadAsByteArrayAsync();
                buffer = bytes.AsBuffer();
            }

            // 替换封面流
            var newStream = new InMemoryRandomAccessStream();
            await newStream.WriteAsync(buffer);
            var newRef = RandomAccessStreamReference.CreateFromStream(newStream);

            // Atomic swap
            var oldStream = _state.CoverStream;
            _state.CoverStream = newStream;
            _state.CoverStreamReference = newRef;
            oldStream?.Dispose();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine($"Cover load failed: {ex.Message}");
        }
    }


    private void UpdateSmtcDisplayInfo(HyPlayItem item)
    {
        if (_player is AudioGraphPlayer { SMTCManager: not null } graphPlayer)
        {
            graphPlayer.SMTCManager.UpdateDisplayInfo(
                item.Name,
                item.ArtistString,
                item.AlbumString);
        }
    }

    private void UpdateSmtcThumbnail()
    {
        if (_state.CoverStreamReference is null) return;

        if (_player is AudioGraphPlayer { SMTCManager: not null } graphPlayer)
        {
            graphPlayer.SMTCManager.UpdateThumbnail(_state.CoverStreamReference);
        }
    }
}
