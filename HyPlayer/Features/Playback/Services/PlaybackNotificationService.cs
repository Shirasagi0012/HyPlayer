using System;
using System.Diagnostics;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Domain.Settings;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.Platform.SystemServices;
using HyPlayer.PlayCore.Abstraction.Interfaces.ProvidableItem;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Features.Playback.Services;

/// <summary>
///     播放通知服务 — 负责系统媒体会话显示更新（如 Linux MPRIS）与封面下载。
/// </summary>
public sealed class PlaybackNotificationService : IPlaybackNotificationService
{
    private const int CoverPixels = 1024;
    private readonly object _coverPublishGate = new();
    private readonly HttpClient _http;
    private readonly ISystemMediaSessionService _mediaSession;
    private readonly UISettings _uiSettings;
    private readonly PlaybackStateService _state;
    private int _coverRequestVersion;
    private int _trackChangeVersion;
    private CoverPreload? _preloadedCover;

    public PlaybackNotificationService(
        PlaybackStateService state,
        UISettings uiSettings,
        HttpClient http,
        ISystemMediaSessionService mediaSession)
    {
        _state = state;
        _uiSettings = uiSettings;
        _http = http;
        _mediaSession = mediaSession;
    }

    /// <inheritdoc />
    public async Task OnTrackChangedAsync(SingleSongBase providerItem)
    {
        if (providerItem == null) return;
        var version = Interlocked.Increment(ref _trackChangeVersion);
        UpdateSystemMediaDisplayInfo(providerItem);

        if (!_uiSettings.NoImage)
        {
            await RefreshCoverAsync(providerItem).ConfigureAwait(false);
            if (version != Volatile.Read(ref _trackChangeVersion)) return;
            await UpdateSystemMediaThumbnailAsync().ConfigureAwait(false);
        }
        else
        {
            lock (_coverPublishGate)
            {
                Interlocked.Increment(ref _coverRequestVersion);
                _state.CoverBytes = null;
            }
        }
    }

    /// <inheritdoc />
    public async Task RefreshCoverAsync(SingleSongBase providerItem, bool forceRefresh = false)
    {
        int requestVersion;
        lock (_coverPublishGate)
        {
            if (_uiSettings.NoImage || !ReferenceEquals(providerItem, _state.NowPlayingProviderItem)) return;
            requestVersion = Interlocked.Increment(ref _coverRequestVersion);
        }

        try
        {
            byte[]? bytes = null;
            var preload = Volatile.Read(ref _preloadedCover);
            if (preload is not null && preload.Matches(providerItem))
            {
                Interlocked.CompareExchange(ref _preloadedCover, null, preload);
                if (!forceRefresh) bytes = await preload.Bytes.ConfigureAwait(false);
            }

            bytes ??= await DownloadCoverAsync(providerItem).ConfigureAwait(false);
            if (bytes is null || bytes.Length == 0) return;
            if (requestVersion != Volatile.Read(ref _coverRequestVersion)) return;

            lock (_coverPublishGate)
            {
                if (requestVersion != Volatile.Read(ref _coverRequestVersion) || _uiSettings.NoImage ||
                    !ReferenceEquals(providerItem, _state.NowPlayingProviderItem)) return;
                _state.CoverBytes = bytes;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"Cover load failed: {ex.Message}");
        }
    }

    public void PreloadCover(SingleSongBase providerItem)
    {
        if (providerItem is null || _uiSettings.NoImage) return;
        if (Volatile.Read(ref _preloadedCover) is { } current && current.Matches(providerItem)) return;
        Volatile.Write(ref _preloadedCover, new CoverPreload(providerItem, DownloadCoverAsync(providerItem)));
    }

    private async Task<byte[]?> DownloadCoverAsync(SingleSongBase providerItem)
    {
        try
        {
            var coverUri = await GetCoverUriAsync(providerItem).ConfigureAwait(false);
            if (coverUri is null) return null;

            using var response = await _http.GetAsync(coverUri).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            return await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    private void UpdateSystemMediaDisplayInfo(SingleSongBase providerItem)
    {
        if (!_mediaSession.IsSupported)
            return;

        var title = providerItem.Name ?? string.Empty;
        var artist = providerItem.CreatorList is { Count: > 0 } creators
            ? string.Join(" / ", creators)
            : string.Empty;
        var album = providerItem.Album?.Name ?? string.Empty;
        _mediaSession.UpdateMetadata(title, artist, album);
    }

    private async Task UpdateSystemMediaThumbnailAsync()
    {
        if (!_mediaSession.IsSupported)
            return;

        var bytes = _state.CoverBytes;
        if (bytes is { Length: > 0 })
        {
            try
            {
                await _mediaSession.UpdateThumbnailAsync(bytes).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Debug.WriteLine($"System media thumbnail update failed: {ex.Message}");
            }
        }
    }

    private static async Task<Uri?> GetCoverUriAsync(SingleSongBase providerItem)
    {
        if (providerItem is not IHasCover coverProvider) return null;

        var coverResult = await coverProvider
            .GetCoverAsync(new NeteaseImageResourceQualityTag(CoverPixels, CoverPixels))
            .ConfigureAwait(false);
        if (coverResult is IResourceResultOf<Uri?> nullableUriResult)
            return await nullableUriResult.GetResourceAsync().ConfigureAwait(false);
        if (coverResult is IResourceResultOf<Uri> uriResult)
            return await uriResult.GetResourceAsync().ConfigureAwait(false);
        return null;
    }

    private sealed record CoverPreload(SingleSongBase Song, Task<byte[]?> Bytes)
    {
        public bool Matches(SingleSongBase song)
        {
            return ReferenceEquals(Song, song)
                   || Song.ProviderId == song.ProviderId
                   && !string.IsNullOrEmpty(song.ActualId)
                   && Song.ActualId == song.ActualId;
        }
    }
}
