using CommunityToolkit.Mvvm.Messaging;
using HyPlayer.Classes;
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.Playback.Messages;
using System;
using System.Net.Http;
using System.Threading.Tasks;

namespace HyPlayer.Services.Playback;

/// <summary>
/// 播放通知服务 — 负责 SMTC 显示更新和封面下载。
/// </summary>
public sealed class PlaybackNotificationService : IPlaybackNotificationService
{
    private readonly PlaybackStateService _state;
    private readonly Setting _setting;
    private readonly HttpClient _http;
    private readonly ISystemMediaSessionService _systemMediaSession;

    public PlaybackNotificationService(
        PlaybackStateService state,
        Setting setting,
        HttpClient http,
        ISystemMediaSessionService systemMediaSession)
    {
        _state = state;
        _setting = setting;
        _http = http;
        _systemMediaSession = systemMediaSession;
    }

    /// <inheritdoc />
    public async Task OnTrackChangedAsync(HyPlayItem item)
    {
        if (item == null) return;
        if (_systemMediaSession.IsSupported)
            _systemMediaSession.UpdateMetadata(item.Name, item.ArtistString, item.AlbumString);
        
        WeakReferenceMessenger.Default.Send(new TrackChangedMessage(item));

        // 1. 刷新封面
        if (!_setting.noImage)
        {
            await RefreshCoverAsync(item);
            if (_systemMediaSession.IsSupported && _state.CoverBytes is { Length: > 0 } coverBytes)
                await _systemMediaSession.UpdateThumbnailAsync(coverBytes);
            WeakReferenceMessenger.Default.Send(new CoverChangedMessage(item));
        }
        else
        {
            _state.CoverBytes = null;
        }
    }

    /// <inheritdoc />
    public async Task RefreshCoverAsync(HyPlayItem item)
    {
        try
        {
            byte[]? coverBytes;
            if (item.ItemType is HyPlayItemType.Local or HyPlayItemType.LocalProgressive)
            {
                coverBytes = item.PlayItem?.CoverBytes;
            }
            else
            {
                var coverUrl = item.Album?.Cover;
                if (string.IsNullOrEmpty(coverUrl)) return;

                var url = coverUrl + "?param=" + StaticSource.PICSIZE_AUDIO_PLAYER_COVER;
                using var response = await _http.GetAsync(new Uri(url));
                if (!response.IsSuccessStatusCode) return;

                coverBytes = await response.Content.ReadAsByteArrayAsync();
            }

            if (coverBytes is { Length: > 0 })
                _state.CoverBytes = coverBytes;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine($"Cover load failed: {ex.Message}");
        }
    }
}
