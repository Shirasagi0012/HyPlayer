using CommunityToolkit.Mvvm.Messaging;
using HyPlayer.Classes;
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.Playback.Messages;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Threading;
using System.Threading.Tasks;

namespace HyPlayer.Services.Playback;

/// <summary>
/// 播放控制服务 — 封装底层 <see cref="IPlayer"/> 操作，协调播放状态更新。
/// <para>
/// 通过 <see cref="WeakReferenceMessenger"/> 发送事件消息，避免与 PlaylistService 产生循环依赖：
/// <list type="bullet">
///   <item><see cref="TrackEndedMessage"/> — 曲目自然播放结束</item>
///   <item><see cref="TrackChangedMessage"/> — 当前播放曲目切换</item>
///   <item><see cref="PlaybackStateChangedMessage"/> — 播放/暂停状态变化</item>
///   <item><see cref="PositionTickMessage"/> — 播放位置更新</item>
///   <item><see cref="SeekRequestedMessage"/> — 用户手动拖动进度条</item>
/// </list>
/// </para>
/// </summary>
public sealed partial class PlaybackControlService : IPlaybackControlService, IDisposable
{
    private readonly IPlayer _player;
    private readonly IMediaSourceService _mediaSourceService;
    private readonly PlaybackStateService _state;
    private readonly Setting _setting;
    private readonly ILyricService _lyricService;
    private readonly INotificationService _notification;
    private readonly IPlaybackNotificationService _playbackNotification;
    private readonly IBackgroundTaskRunner _taskRunner;
    private readonly ISystemMediaSessionService _systemMediaSession;
    private readonly ISystemNotificationService _systemNotification;
    private readonly IServiceProvider _serviceProvider;
    private readonly SemaphoreSlim _initializationLock = new(1, 1);
    private bool _resolvingPlaylistService;
    private IPlaylistService? _playlistService;
    private readonly SemaphoreSlim _seekerLock = new(1, 1);
    private CancellationTokenSource? _mediaSourceCts;
    private CancellationTokenSource? _lyricCts;
    private bool _disposed;
    private bool _initialized;

    /// <summary>
    /// 创建 <see cref="PlaybackControlService"/> 实例。
    /// </summary>
    /// <param name="player">当前平台的底层音频播放器</param>
    /// <param name="mediaSourceService">媒体源路由服务</param>
    /// <param name="state">播放状态中心</param>
    /// <param name="setting">应用设置</param>
    public PlaybackControlService(
        IPlayer player,
        IMediaSourceService mediaSourceService,
        PlaybackStateService state,
        Setting setting,
        ILyricService lyricService,
        INotificationService notification,
        IPlaybackNotificationService playbackNotification,
        IBackgroundTaskRunner taskRunner,
        ISystemMediaSessionService systemMediaSession,
        ISystemNotificationService systemNotification,
        IServiceProvider serviceProvider)
    {
        _player = player ?? throw new ArgumentNullException(nameof(player));
        _mediaSourceService = mediaSourceService ?? throw new ArgumentNullException(nameof(mediaSourceService));
        _state = state ?? throw new ArgumentNullException(nameof(state));
        _setting = setting ?? throw new ArgumentNullException(nameof(setting));
        _lyricService = lyricService ?? throw new ArgumentNullException(nameof(lyricService));
        _notification = notification ?? throw new ArgumentNullException(nameof(notification));
        _playbackNotification = playbackNotification ?? throw new ArgumentNullException(nameof(playbackNotification));
        _taskRunner = taskRunner ?? throw new ArgumentNullException(nameof(taskRunner));
        _systemMediaSession = systemMediaSession ?? throw new ArgumentNullException(nameof(systemMediaSession));
        _systemNotification = systemNotification ?? throw new ArgumentNullException(nameof(systemNotification));
        _serviceProvider = serviceProvider ?? throw new ArgumentNullException(nameof(serviceProvider));
    }

    #region IPlaybackControlService

    /// <inheritdoc />
    public bool IsPlaying => _state.IsPlaying;

    /// <inheritdoc />
    public TimeSpan Position => _state.Position;

    /// <inheritdoc />
    public double Volume
    {
        get => _state.Volume;
        set
        {
            var clamped = Math.Clamp(value, 0.0, 1.0);
            _player.SetOutputVolume(clamped);
            _setting.Volume = (int)(clamped * 100);
            _state.Volume = clamped;
        }
    }

    /// <inheritdoc />
    public async Task InitializeAsync()
    {
        if (_initialized && _player.IsInitialized) return;

        await _initializationLock.WaitAsync();
        try
        {
            if (_initialized && _player.IsInitialized) return;

            if (!_player.IsInitialized)
            {
                await _player.InitializePlayer(new AudioPlayerSettings
                {
                    DefaultDeviceId = string.Empty,
                    OutputVolume = _setting.Volume / 100d,
                    AutoFallback = true
                });
            }

            if (_systemMediaSession.IsSupported)
            {
                _systemMediaSession.Initialize();
                _systemMediaSession.CommandRequested += OnSystemMediaCommandRequested;
                _systemMediaSession.PlaybackPositionChangeRequested += OnSystemMediaPlaybackPositionChangeRequested;
            }

            _player.OnTrackReachesEnd += OnTrackReachesEnd;
            _player.OnGlobalPlaybackStatusChanged += OnGlobalPlaybackStatusChanged;
            _player.OnPositionChanged += OnPositionChanged;
            _player.OnPrimaryPlaybackSourceChanged += OnPrimaryPlaybackSourceChanged;

            _state.Volume = _setting.Volume / 100d;
            _initialized = true;
        }
        finally
        {
            _initializationLock.Release();
        }
    }

    private void OnSystemMediaPlaybackPositionChangeRequested(TimeSpan position)
    {
        _taskRunner.Forget(SeekAsync(position), "seek from system media controls");
    }

    private void OnSystemMediaCommandRequested(SystemMediaCommand command)
    {
        switch (command)
        {
            case SystemMediaCommand.Play:
                Play();
                break;

            case SystemMediaCommand.Pause:
                Pause();
                break;

            case SystemMediaCommand.Next:
                if (GetPlaylistService() is { } nextPlaylist)
                    _taskRunner.Forget(nextPlaylist.MoveNextAsync(), "move next from system media controls");
                break;

            case SystemMediaCommand.Previous:
                if (GetPlaylistService() is { } previousPlaylist)
                    _taskRunner.Forget(previousPlaylist.MovePreviousAsync(), "move previous from system media controls");
                break;
        }
    }

    /// <inheritdoc />
    public void Play()
    {
        if (!_player.IsInitialized)
        {
            ReportPlaybackFailure(
                "音频尚未初始化",
                "请确认应用目录中存在与当前架构匹配的 BASS 原生库后重试。");
            return;
        }

        try
        {
            _player.PlayAll();
            if (_player.PrimaryPlaybackSource is { PlaybackStatus: not PlaybackStatus.Playing } source)
                _player.PlayPlaybackSource(source);
            _state.IsPlaying = true;
        }
        catch (Exception ex)
        {
            ReportPlaybackFailure("播放失败", ex.Message);
        }
    }

    /// <inheritdoc />
    public void Pause()
    {
        if (!_player.IsInitialized)
            return;

        try
        {
            _player.PauseAll();
            _state.IsPlaying = false;
        }
        catch (Exception ex)
        {
            ReportPlaybackFailure("暂停失败", ex.Message);
        }
    }

    /// <inheritdoc />
    public void TogglePlayPause()
    {
        if (IsPlaying)
            Pause();
        else
            Play();
    }

    /// <inheritdoc />
    public async Task SeekAsync(TimeSpan target)
    {
        try
        {
            await _seekerLock.WaitAsync();

            if (_player.PrimaryPlaybackSource is not { } source)
                return;

            _player.SeekPlaybackSource(target, source);

            WeakReferenceMessenger.Default.Send(new SeekRequestedMessage(target));

            // 与原始实现一致，等待 seek 稳定
            await Task.Delay(500);
        }
        finally
        {
            _seekerLock.Release();
        }
    }

    /// <inheritdoc />
    public async Task LoadAndPlayAsync(HyPlayItem item, bool setAsPrimary = true, bool autoPlay = true, bool removeCurrentSongs = true)
    {
        if (!await EnsureInitializedForPlaybackAsync())
            return;

        // 取消上一次加载
        _mediaSourceCts?.Cancel();
        _mediaSourceCts?.Dispose();
        _mediaSourceCts = new CancellationTokenSource();
        var ct = _mediaSourceCts.Token;

        try
        {
            if (removeCurrentSongs)
            {
                var oldItem = _state.NowPlayingItem;
                _player.RemoveAllPlaybackSource();
                oldItem?.PlayItem?.Dispose();
                oldItem?.PlayItem = null;
            }
            item.PlayItem?.Dispose();
            item.PlayItem = null;

            var mediaSource = await _mediaSourceService.CreateMediaSourceAsync(item, ct);
            if (mediaSource is null) return;

            ct.ThrowIfCancellationRequested();
            item.PlayItem ??= new PlayItem();
            mediaSource.Tag = item;

            var playbackSource = _player.CreatePlaybackSource(mediaSource);
            item.PlayItem.PlaybackSource = playbackSource;

            var options = new PlaybackOptions
            {
                SetAsPrimarySource = setAsPrimary,
                AutoPlay = autoPlay,
                Volume = 1d
            };

            await _player.ConnectPlaybackSourceAsync(playbackSource, options);
        }
        catch (OperationCanceledException)
        {
            // 加载被取消，静默忽略
        }
        catch (Exception ex)
        {
            item.PlayItem?.Dispose();
            item.PlayItem = null;
            ReportPlaybackFailure("播放失败", ex.Message);
        }
    }

    private async Task<bool> EnsureInitializedForPlaybackAsync()
    {
        if (_player.IsInitialized)
            return true;

        try
        {
            await InitializeAsync();
            return _player.IsInitialized;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            ReportPlaybackFailure("音频初始化失败", ex.Message);
            return false;
        }
    }

    private void ReportPlaybackFailure(string title, string message)
    {
        _notification.ShowMessage(title, message);
        if (_systemNotification.IsSupported)
        {
            _taskRunner.Forget(
                _systemNotification.ShowAsync(title, message, SystemNotificationUrgency.Critical),
                "show playback failure system notification");
        }
    }

    #endregion

    #region Player Event Handlers

    /// <summary>
    /// 播放位置更新回调
    /// </summary>
    private void OnPositionChanged(TimeSpan position)
    {
        _state.Position = position;
        if (_player.PrimaryPlaybackSource is { } source && source.Duration > TimeSpan.Zero)
            _state.Duration = source.Duration;
        if (_systemMediaSession.IsSupported)
            _systemMediaSession.UpdateTimeline(position, _state.Duration);
        _lyricService.Tick(position);
        GetPlaylistService()?.OnPositionTick(position, _state.Duration);
        WeakReferenceMessenger.Default.Send(new PositionTickMessage(position));
    }

    /// <summary>
    /// 全局播放状态变化回调
    /// </summary>
    private void OnGlobalPlaybackStatusChanged(PlaybackStatus status)
    {
        var playing = status == PlaybackStatus.Playing;
        if (_systemMediaSession.IsSupported)
        {
            _systemMediaSession.UpdatePlaybackState(
                playing ? SystemMediaPlaybackState.Playing : SystemMediaPlaybackState.Paused);
        }
        _taskRunner.Forget(_notification.InvokeOnUIThread(() =>
        {
            _state.IsPlaying = playing;
            WeakReferenceMessenger.Default.Send(new PlaybackStateChangedMessage(playing));
        }), "publish playback status changed");
    }

    /// <summary>
    /// 曲目自然播放结束回调
    /// </summary>
    private void OnTrackReachesEnd(IPlaybackSource source)
    {
        if (!ReferenceEquals(source, _player.PrimaryPlaybackSource)) return;

        var item = source.MediaSource.Tag as HyPlayItem;
        if (item is null) return;

        WeakReferenceMessenger.Default.Send(new TrackEndedMessage(item!));
        _taskRunner.Forget(HandleTrackEndedSafeAsync(), "handle track ended");
    }

    /// <summary>
    /// 主播放源切换回调
    /// </summary>
    private void OnPrimaryPlaybackSourceChanged(IPlaybackSource? source)
    {
        if (source?.MediaSource.Tag is HyPlayItem item)
        {
            _state.Duration = source.Duration;
            _lyricCts?.Cancel();
            _lyricCts?.Dispose();
            _lyricCts = new CancellationTokenSource();
            _taskRunner.Forget(LoadLyricsSafeAsync(item, _lyricCts.Token), "load lyrics for primary source");

            _taskRunner.Forget(_playbackNotification.OnTrackChangedAsync(item), "update playback notification on track changed");
        }
    }

    private async Task LoadLyricsSafeAsync(HyPlayItem item, CancellationToken ct)
    {
        try
        {
            await _lyricService.LoadLyricsAsync(item, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine($"Load lyrics failed: {ex.Message}");
        }
    }

    private async Task HandleTrackEndedSafeAsync()
    {
        try
        {
            var playlistService = GetPlaylistService();
            if (playlistService is not null)
                await playlistService.OnTrackEndedAsync();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            System.Diagnostics.Debug.WriteLine($"Track end handling failed: {ex.Message}");
        }
    }

    #endregion

    private IPlaylistService? GetPlaylistService()
    {
        if (_playlistService is not null)
            return _playlistService;

        if (_resolvingPlaylistService)
            return null;

        try
        {
            _resolvingPlaylistService = true;
            _playlistService = _serviceProvider.GetRequiredService<IPlaylistService>();
            return _playlistService;
        }
        finally
        {
            _resolvingPlaylistService = false;
        }
    }

    #region IDisposable

    /// <summary>
    /// 释放资源，取消订阅播放器事件
    /// </summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _player.OnTrackReachesEnd -= OnTrackReachesEnd;
        _player.OnGlobalPlaybackStatusChanged -= OnGlobalPlaybackStatusChanged;
        _player.OnPositionChanged -= OnPositionChanged;
        _player.OnPrimaryPlaybackSourceChanged -= OnPrimaryPlaybackSourceChanged;
        if (_systemMediaSession.IsSupported)
        {
            _systemMediaSession.CommandRequested -= OnSystemMediaCommandRequested;
            _systemMediaSession.PlaybackPositionChangeRequested -= OnSystemMediaPlaybackPositionChangeRequested;
        }
        _systemMediaSession.Dispose();
        _mediaSourceCts?.Cancel();
        _mediaSourceCts?.Dispose();
        _lyricCts?.Cancel();
        _lyricCts?.Dispose();
        _seekerLock.Dispose();
        _initializationLock.Dispose();
    }

    #endregion
}
