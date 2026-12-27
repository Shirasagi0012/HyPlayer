#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using HyPlayer.Application.Notifications;
using HyPlayer.Application.State;
using HyPlayer.Domain;
using HyPlayer.Domain.Lyrics;
using HyPlayer.Domain.Navigation;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Album;
using HyPlayer.Features.Artist;
using HyPlayer.Features.Lyrics.Effects;
using HyPlayer.Features.Lyrics.Services;
using HyPlayer.Features.Playback.DynamicCover;
using HyPlayer.Features.Playback.Services;
using HyPlayer.LyricRenderer;
using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.Abstraction.Render;
using HyPlayer.LyricRenderer.LyricLineRenderers;
using HyPlayer.LyricRenderer.RollingCalculators;
using HyPlayer.LyricRenderer.Skia;
using HyPlayer.Platform.Imaging;
using HyPlayer.Platform.Playback;
using HyPlayer.Platform.Playback.LocalProvider;
using HyPlayer.Platform.Runtime;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Platform.SystemServices;
using HyPlayer.Platform.Xaml;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.PlayCore.Abstraction.Interfaces.ProvidableItem;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.Shell.ExpandedPlayer.ExpandedCanvas;
using HyPlayer.Shell.Navigation.Services;
using HyPlayer.Shell.Playback;
using HyPlayer.UI.Dialogs;
using HyPlayer.UI.Playback.PlayBar;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using LrcConverter = HyPlayer.Domain.Lyrics.LrcConverter;

namespace HyPlayer.Shell.ExpandedPlayer;

public sealed partial class ExpandedPlayer : UserControl
{
    private const float LyricBoxRightPadding = 32;
    private const double ResponsiveBreakpointWidth = 800;
    private const double PlaybarReservedHeight = 80;
    private const double CollapseButtonRevealHeight = 120;
    private const double LyricFadeMilliseconds = 300;
    private const float MaxBackgroundDim = 0.38f;
    private const double LyricCanvasIdlePauseMs = 1000;
    private const float LikeAppleCanvasOverscan = 128;
    private const int CoverRefreshPendingSeconds = 5;
    private const double MoreButtonBottomMargin = 50;
    private const double MoreButtonClearance = 8;

    private readonly DebugOverlayLayer _debugOverlayLayer;
    private readonly IsolationBackgroundLayer _isolationBackgroundLayer;
    private readonly LikeAppleBackgroundLayer _likeAppleBackgroundLayer;
    private readonly SpectrumLayer _spectrumLayer;
    private readonly LyricsLayer _lyricsLayer;
    private readonly ExpandedCanvasState _canvasState = new();
    private readonly ExpandedCanvasHost _expandedCanvasHost = new();
    private readonly IGlobalTimerService _globalTimer = Ioc.Default.GetRequiredService<IGlobalTimerService>();
    private readonly HttpClient _httpClient = Ioc.Default.GetRequiredService<HttpClient>();
    private readonly IAppLifecycleStateService _lifecycle = Ioc.Default.GetRequiredService<IAppLifecycleStateService>();
    private readonly LyricRenderView _lyricBox = new();
    private readonly ILyricRenderSettingsService _lyricRenderSettings = Ioc.Default.GetRequiredService<ILyricRenderSettingsService>();
    private readonly INavigationService _navigation = Ioc.Default.GetRequiredService<INavigationService>();
    private readonly IAppNavigator _navigator = Ioc.Default.GetRequiredService<IAppNavigator>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly IPlaybackNotificationService _coverNotifications = Ioc.Default.GetRequiredService<IPlaybackNotificationService>();
    private readonly IPlayBarAutoHideService _playBarAutoHide = Ioc.Default.GetRequiredService<IPlayBarAutoHideService>();
    private readonly IPlayer _player = Ioc.Default.GetRequiredService<IPlayer>();
    private readonly FFTProcessor _fft = Ioc.Default.GetRequiredService<FFTProcessor>();
    private readonly ExpandedPlayerShareSaveController _shareSave;
    private readonly ExpandedPlayerDynamicCover _dynamicCover;
    private readonly IPlaybackSurfaceCoordinator _surfaceCoordinator = Ioc.Default.GetRequiredService<IPlaybackSurfaceCoordinator>();
    private readonly PlaybackSurfaceStore _surfaceStore = Ioc.Default.GetRequiredService<PlaybackSurfaceStore>();
    private readonly IBackgroundTaskRunner _taskRunner = Ioc.Default.GetRequiredService<IBackgroundTaskRunner>();
    private readonly LyricClock _lyricClock = new();
    private readonly LyricTrackGuard _lyricTrackGuard = new();
    private readonly CoverColorRefreshGate _coverColorGate = new(Stopwatch.Frequency * CoverRefreshPendingSeconds);
    private readonly float[] _pcmScratch = new float[FFTProcessor.FftSize];
    private readonly DispatcherTimer _rotateTimer = new() { Interval = TimeSpan.FromMilliseconds(33) };

    private List<Color> _albumColors = [];
    private List<Vector3> _albumColorVectors = [];
    private volatile bool _isCleanedUp;
    private bool _appleControlsActive;
    private bool _canvasResourcesReleased;
    private bool _chromeStateApplied;
    private bool _collapseButtonShown;
    private bool _isImmersive;
    private bool _lyricsSuppressed;
    private bool _restoreLyricOnly;
    private bool _lyricAvailabilityApplied;
    private int _lyricPanelVersion;
    private float _lyricFadeFrom = 1;
    private float _lyricFadeTo = 1;
    private long _lyricFadeStart;
    private long _lyricActivityTimestamp = Stopwatch.GetTimestamp();
    private int _lyricCanvasPausePending;
    private bool _isManualChangeMode;
    private bool _isRealClick = true;
    private double _coverLuminance;
    private int _lastHeight;
    private int _lastRedesignHeight;
    private int _lastWidth;
    private bool _lyricHasBeenLoaded;
    private int _lyricApplyQueued;
    private bool _needsRedesign = true;
    private int _nowHeight;
    private int _nowWidth;
    private bool _positionChangedBySeeking;
    private ExpandedWindowMode _windowMode = ExpandedWindowMode.Both;
    private Color? _albumMainColor;
    private double _lastChangedLyricWidth;
    private double _lastAppliedFontSize;
    private float _lastAppliedDpi;
    private TopLevel? _attachedTopLevel;
    private Window? _attachedWindow;
    private SingleSongBase? _lyricEventSong;
    private CancellationTokenSource? _lyricSourceCts;

    public ExpandedPlayer()
    {
        InitializeComponent();
        InitializeBoundlessControls();
        _lyricBox.EnableRenderThreadUpdates();
        ViewModel = Ioc.Default.GetRequiredService<ExpandedPlayerViewModel>();
        DataContext = ViewModel;
        ApplePlaybackControls.ViewModel = ViewModel;

        _dynamicCover = new ExpandedPlayerDynamicCover(
            DynamicCoverHost,
            DynamicCoverImage,
            Ioc.Default.GetRequiredService<IDynamicCoverService>(),
            _playbackSettings,
            _taskRunner,
            ReconcileAlbumCover);
        _dynamicCover.Load(_state.NowPlayingProviderItem);

        _lyricBox.SetRenderSettings(_lyricRenderSettings.Current);
        _lyricRenderSettings.SettingsChanged += OnLyricEffectSettingsChanged;

        _canvasState.LyricBox = _lyricBox;
        SyncCanvasState();
        _canvasState.BackgroundType = EffectiveBackgroundType;
        _canvasState.ShowSpectrum = _playbackSettings.ShowSpectrum;
        _canvasState.ShowDebugOverlay = _uiSettings.ExpandedPlayerDebugMode;

        _isolationBackgroundLayer = new IsolationBackgroundLayer(_canvasState, _lyricSettings);
        _likeAppleBackgroundLayer = new LikeAppleBackgroundLayer(_canvasState, _fft);
        _spectrumLayer = new SpectrumLayer(_canvasState, _player, _fft);
        _lyricsLayer = new LyricsLayer(_canvasState);
        _debugOverlayLayer = new DebugOverlayLayer(_canvasState);

        _expandedCanvasHost.AddLayer(_isolationBackgroundLayer);
        _expandedCanvasHost.AddLayer(_likeAppleBackgroundLayer);
        _expandedCanvasHost.AddLayer(_spectrumLayer);
        _expandedCanvasHost.AddLayer(_lyricsLayer);
        _expandedCanvasHost.AddLayer(_debugOverlayLayer);

        _globalTimer.SecondTick += OnSecondTick;
        _lifecycle.EnteredForeground += OnEnteringForeground;
        _playBarAutoHide.VisibilityChanged += OnPlaybarVisibilityChanged;
        _state.PropertyChanged += OnPlaybackStatePropertyChanged;
        _surfaceStore.PropertyChanged += OnSurfaceStorePropertyChanged;
        _surfaceStore.EscapeRequested += OnEscapeRequested;
        _control.SeekRequested += OnSeekRequested;
        _lyricSettings.PropertyChanged += OnLyricSettingsPropertyChanged;
        _uiSettings.PropertyChanged += OnUISettingsChanged;
        _playbackSettings.PropertyChanged += OnPlaybackSettingsChanged;

        PageContainer.PointerMoved += PageContainer_PointerMoved;
        PageContainer.PointerExited += PageContainer_PointerExited;
        ApplePlaybackControls.SizeChanged += (_, _) => UpdateMoreButtonPlacement();
        MainGrid.SizeChanged += (_, _) => UpdateMoreButtonPlacement();

        _lyricBox.OnBeforeRender += LyricBox_OnBeforeRender;
        _lyricBox.ScrollPreviewChanged += LyricBox_ScrollPreviewChanged;
        _lyricBox.OnChanged += WakeLyricCanvas;
        _lyricBox.OnLyricLineClicked += LyricBoxOnOnRequestSeek;

        ConfigureLyricBox();

        _shareSave = new ExpandedPlayerShareSaveController(
            _state, _httpClient, _playCore, _notification,
            () => TextBlockSongTitle.Text ?? string.Empty);

        _rotateTimer.Tick += OnRotateTimerTick;
    }

    public ExpandedPlayerViewModel ViewModel { get; }
    public double LyricShowSize { get; set; } = 36;
    public double LyricWidth { get; set; }

    private byte[]? EffectiveCoverBytes => _dynamicCover.Poster ?? _state.CoverBytes;
    private PlayCoreBase _playCore => ViewModel.PlayCore;
    private IPlaybackControlService _control => ViewModel.Control;
    private PlaybackStateService _state => ViewModel.State;
    private ILyricService _lyricService => ViewModel.LyricService;
    private PlaybackSettings _playbackSettings => ViewModel.PlaybackSettings;
    private UISettings _uiSettings => ViewModel.UISettings;
    private LyricSettings _lyricSettings => ViewModel.LyricSettings;

    private BackgroundType EffectiveBackgroundType => BoundlessLayout.ResolveBackground(
        _uiSettings.ExpandedPlayerBackgroundType, _uiSettings.ExpandedBoundlessMode);

    private void ConfigureLyricBox()
    {
        _lyricBox.Context.LyricWidthRatio = _lyricSettings.LyricRenderWidthRatio / 100f;
        _lyricBox.Context.LyricPaddingTopRatio = _lyricSettings.LyricPaddingTopRatio / 100f;
        _lyricBox.Context.CurrentLyricTime = 0;
        _lyricBox.Context.Debug = _lyricSettings.LyricRendererDebugMode;
        _lyricBox.Context.Effects.CacheRenderTarget = _lyricSettings.LyricCacheRenderTarget;
        _lyricBox.Context.LineRollingEaseCalculator = _lyricSettings.LineRollingCalculator switch
        {
            RollingCalculator.SinRollingCalculator => new SinRollingCalculator(),
            RollingCalculator.LyricifyRollingCalculator => new LyricifyRollingCalculator(),
            RollingCalculator.SyncRollingCalculator => new SyncRollingCalculator(),
            RollingCalculator.CircleEaseRollingCalculator => new CircleEaseRollingCalculator(),
            RollingCalculator.PerLineSpringRollingCalculator => new PerLineSpringRollingCalculator(),
            _ => new ElasticEaseRollingCalculator()
        };
        _lyricBox.Context.Effects.TransliterationScanning = _lyricSettings.LyricRenderTransliterationScanning;
        _lyricBox.Context.Effects.SimpleLineScanning = _lyricSettings.LyricRenderSimpleLineScanning;
        _lyricBox.Context.Effects.ScanStyle = _lyricSettings.LyricRenderScanStyle;
        _lyricBox.Context.PreferTypography.Font = _lyricSettings.LyricFontFamily;
        _lyricBox.Context.LineSpacing = LyricLineSpacingRule.Resolve(_lyricSettings.LyricLineSpacing, (float)LyricShowSize);
    }

    private void OnRotateTimerTick(object? sender, EventArgs e)
    {
        if (_isCleanedUp || !_state.IsPlaying) return;
        if (!_canvasState.BoundlessMode && _uiSettings.AlbumRotate &&
            ImageAlbumHost.RenderTransform is RotateTransform rt)
        {
            rt.Angle = (rt.Angle + 0.6) % 360.0;
        }
        if (EffectiveBackgroundType == BackgroundType.Animated &&
            LuminousBackgroundContainer.RenderTransform is TransformGroup tg &&
            tg.Children.OfType<RotateTransform>().FirstOrDefault() is { } bgRt)
        {
            bgRt.Angle = (bgRt.Angle + 1.0) % 360.0;
        }
    }

    private void OnPlaybackSettingsChanged(object? sender, PropertyChangedEventArgs e) => SyncCanvasSettings();

    private void OnUISettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        var previousBackground = _canvasState.BackgroundType;
        SyncCanvasSettings();
        if (e.PropertyName is nameof(UISettings.ExpandedPlayerBackgroundType) or nameof(UISettings.ExpandedBoundlessMode) or nameof(UISettings.ExpandedControlStyle))
        {
            Dispatcher.UIThread.Post(() =>
            {
                if (_isCleanedUp || !IsLoaded) return;
                ApplyBackgroundVisibility();
                if (e.PropertyName == nameof(UISettings.ExpandedBoundlessMode) && _uiSettings.ExpandedBoundlessMode)
                {
                    _isManualChangeMode = false;
                    _restoreLyricOnly = false;
                    _windowMode = _nowWidth > ResponsiveBreakpointWidth && !_lyricsSuppressed
                        ? ExpandedWindowMode.Both : ExpandedWindowMode.CoverOnly;
                }
                ChangeWindowMode();
                if (previousBackground != _canvasState.BackgroundType)
                    _taskRunner.Forget(RefreshAlbumCoverAsync(), "refresh expanded background");
            });
        }
    }

    private void SyncCanvasSettings()
    {
        if (_isCleanedUp) return;
        var showSpectrum = _playbackSettings.ShowSpectrum;
        _canvasState.BackgroundType = EffectiveBackgroundType;
        _canvasState.ShowSpectrum = showSpectrum;
        _canvasState.ShowDebugOverlay = _uiSettings.ExpandedPlayerDebugMode;
        _player.EnableFFTProcessing = _playbackSettings.EnableFFT || showSpectrum ||
            _canvasState.BackgroundType == BackgroundType.LikeApple;
        Dispatcher.UIThread.Post(ApplyCanvasOverscan);
        WakeLyricCanvas();
    }

    private void ApplyCanvasOverscan()
    {
        if (_isCleanedUp) return;
        var overscan = _canvasState.BackgroundType == BackgroundType.LikeApple ? LikeAppleCanvasOverscan : 0;
        LuminousBackground.Margin = new Thickness(0, 0, -overscan, -overscan);
        _canvasState.Overscan = overscan;
    }

    private void SyncCanvasState()
    {
        _canvasState.IsPlaying = _state.IsPlaying;
        _canvasState.IsTransitioning = _state.IsTransitioning;
        _canvasState.WindowMode = _windowMode;
        _canvasState.AlbumColorVectors = _albumColorVectors;
        _canvasState.LyricOpacity = GetLyricOpacity();
    }

    private void OnPlaybackStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlaybackStateService.IsPlaying):
                WakeLyricCanvas();
                Dispatcher.UIThread.Post(UpdateRotationTimer);
                break;
            case nameof(PlaybackStateService.NowPlayingProviderItem):
            case nameof(PlaybackStateService.NowPlayingSnapshot):
                _canvasState.TrackChangeTimestamp = Stopwatch.GetTimestamp();
                WakeLyricCanvas();
                OnSongChange();
                _dynamicCover.Load(_state.NowPlayingProviderItem);
                ReconcileAlbumCover();
                break;
            case nameof(PlaybackStateService.IsTransitioning):
                if (!_state.IsTransitioning) ReconcileAlbumCover();
                break;
            case nameof(PlaybackStateService.CoverBytes):
                WakeLyricCanvas();
                _taskRunner.Forget(RefreshAlbumCoverAsync(), "refresh expanded player cover");
                break;
            case nameof(PlaybackStateService.LyricInfo):
            case nameof(PlaybackStateService.IsLyricPending):
                WakeLyricCanvas();
                HyPlayList_OnLyricLoaded();
                break;
        }
    }

    private void UpdateRotationTimer()
    {
        if (_isCleanedUp) return;
        var shouldRotate = _state.IsPlaying &&
            ((!_canvasState.BoundlessMode && _uiSettings.AlbumRotate) ||
             EffectiveBackgroundType == BackgroundType.Animated);
        if (shouldRotate && !_rotateTimer.IsEnabled) _rotateTimer.Start();
        else if (!shouldRotate && _rotateTimer.IsEnabled) _rotateTimer.Stop();
    }

    private void OnLyricSettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LyricSettings.LyricLineSpacing)) ApplyLyricLineSpacing();
        if (e.PropertyName is nameof(LyricSettings.OptimizeLyric) or nameof(LyricSettings.InterludeBarSeconds))
            LoadLyricsBox();
        if (e.PropertyName is nameof(LyricSettings.IsolationFullThrottle) or nameof(LyricSettings.IsolationFPS))
            ConfigureFramePacing();
    }

    private void ApplyLyricLineSpacing() =>
        _lyricBox.ChangeLineSpacing(LyricLineSpacingRule.Resolve(_lyricSettings.LyricLineSpacing, (float)LyricShowSize));

    private void OnSurfaceStorePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaybackSurfaceStore.SurfaceMode))
        {
            WakeLyricCanvas();
            Dispatcher.UIThread.Post(() =>
            {
                if (_surfaceStore.IsExpanded) ApplyChromeState();
                else ExitImmersive();
            });
        }
    }

    private void OnSeekRequested(object? sender, SeekRequestedEventArgs e)
    {
        WakeLyricCanvas();
        _positionChangedBySeeking = true;
    }

    private void LyricBoxOnOnRequestSeek(RenderingLyricLine line)
    {
        if (line is ActionLyricLine actionLyricLine)
        {
            var action = actionLyricLine.ActionUri;
            if (!string.IsNullOrEmpty(action) && action.StartsWith("hyplayer://", StringComparison.OrdinalIgnoreCase))
            {
                if (AppRoute.TryParseExternalResource(action[11..], out var route))
                    _taskRunner.Forget(_navigator.NavigateAsync(route), "navigate from lyric action");
                _surfaceCoordinator.Collapse();
            }
            else if (!string.IsNullOrEmpty(action) && Uri.TryCreate(action, UriKind.Absolute, out var uri))
            {
                _ = AvaloniaPlatformBridge.TryLaunchUriAsync(uri);
            }
        }
        else
        {
            _taskRunner.Forget(_control.SeekAsync(TimeSpan.FromMilliseconds(line.StartTime)), "seek from lyric click");
        }
    }

    private void LyricBox_OnBeforeRender(LyricRenderView view)
    {
        view.Context.IsPlaying = _state.IsPlaying;
        if (_lyricTrackGuard.Holds(_state.NowPlayingProviderItem, Stopwatch.GetTimestamp()))
            return;

        if (!_player.TryGetPrimaryClock(out var clock, out var position, out var speed))
            return;

        var seek = _positionChangedBySeeking;
        var precisePosition = Math.Max(0, _lyricClock.NextPrecise(clock, position.TotalMilliseconds,
            _player.GlobalPlaybackStatus == PlaybackStatus.Playing, speed, seek));
        var positionMilliseconds = (long)precisePosition;
        if (positionMilliseconds < view.Context.CurrentLyricTime)
        {
            view.Context.PreciseLyricTime = precisePosition;
            _lyricBox.ReflowTime(0);
        }
        else
        {
            view.Context.PreciseLyricTime = precisePosition;
        }

        view.Context.IsSeek = seek;
        _positionChangedBySeeking = false;
    }

    public void SingleViewModeToggle()
    {
        if (_windowMode == ExpandedWindowMode.Both) return;
        if (_lyricsSuppressed && _windowMode == ExpandedWindowMode.CoverOnly) return;
        _windowMode = _windowMode == ExpandedWindowMode.LyricOnly
            ? ExpandedWindowMode.CoverOnly
            : ExpandedWindowMode.LyricOnly;
        ChangeWindowMode();
    }

    private void OnSecondTick(object? sender, EventArgs e)
    {
        if (_lifecycle.IsInBackground || _isCleanedUp) return;
        if (_needsRedesign)
        {
            _needsRedesign = false;
            WakeLyricCanvas();
            Dispatcher.UIThread.Post(Redesign);
        }
    }

    private void WakeLyricCanvas()
    {
        Volatile.Write(ref _lyricActivityTimestamp, Stopwatch.GetTimestamp());
        if (Dispatcher.UIThread.CheckAccess()) ResumeLyricCanvas();
        else Dispatcher.UIThread.Post(ResumeLyricCanvas);
    }

    private void ResumeLyricCanvas()
    {
        if (_isCleanedUp || _canvasResourcesReleased) return;
        if (LuminousBackground.Paused)
        {
            _canvasState.FramePacer.Suspend();
            LuminousBackground.Paused = false;
            _canvasState.IsCanvasIdle = false;
        }
        LuminousBackground.RequestFrame();
    }

    private bool IsLyricCanvasIdle()
    {
        if (_lifecycle.IsInBackground) return true;
        return !_state.IsPlaying && _player.GlobalPlaybackStatus != PlaybackStatus.Playing &&
               Stopwatch.GetElapsedTime(Volatile.Read(ref _lyricActivityTimestamp)).TotalMilliseconds >=
               LyricCanvasIdlePauseMs;
    }

    private void TryPauseIdleLyricCanvas()
    {
        if (!IsLyricCanvasIdle() || (!_lifecycle.IsInBackground && _expandedCanvasHost.NeedsFrames)) return;
        if (Interlocked.Exchange(ref _lyricCanvasPausePending, 1) == 1) return;
        Dispatcher.UIThread.Post(() =>
        {
            _lyricCanvasPausePending = 0;
            if (_isCleanedUp || _canvasResourcesReleased || !IsLyricCanvasIdle()) return;
            _canvasState.IsCanvasIdle = true;
            LuminousBackground.Paused = true;
        }, DispatcherPriority.Background);
    }

    private void HyPlayList_OnLyricLoaded()
    {
        Volatile.Write(ref _lyricEventSong, _state.NowPlayingProviderItem);
        if (Interlocked.Exchange(ref _lyricApplyQueued, 1) == 1) return;
        LoadLyricsBox();
        _needsRedesign = true;
    }

    private void Page_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        WakeLyricCanvas();
        _nowWidth = (int)e.NewSize.Width;
        _nowHeight = (int)e.NewSize.Height;
        if (_nowWidth <= 0 || _nowHeight <= 0) return;
        if (_lastWidth == _nowWidth && _lastHeight == _nowHeight) return;
        if (_lastWidth != _nowWidth)
        {
            LyricWidth = CalculateLyricWidth();
            LyricShowSize = _uiSettings.LyricSize <= 0
                ? Math.Max(_nowWidth / 40.0, 32)
                : _uiSettings.LyricSize;
        }

        _lastWidth = _nowWidth;
        _lastHeight = _nowHeight;
        UpdateAlbumSizeLimit();
        if (_isCleanedUp || !IsLoaded) return;
        ApplyResponsiveWindowMode();
        SyncLyricViewport();
    }

    private void RightPanel_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (_isCleanedUp || !IsLoaded) return;
        WakeLyricCanvas();
        SyncLyricViewport();
    }

    private double CalculateLyricWidth()
    {
        var baseWidth = _windowMode == ExpandedWindowMode.Both
            ? _nowWidth * 0.5
            : _nowWidth - 30;
        return Math.Max(baseWidth - LyricBoxRightPadding, 0);
    }

    private void ChangeWindowMode()
    {
        WakeLyricCanvas();
        _isRealClick = false;
        _canvasState.WindowMode = _windowMode;
        LyricWidth = CalculateLyricWidth();

        switch (_windowMode)
        {
            case ExpandedWindowMode.Both:
                BtnToggleAlbum.IsChecked = true;
                BtnToggleLyric.IsChecked = true;
                RightPanel.IsVisible = true;
                LeftPanel.IsVisible = true;
                MainGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
                MainGrid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
                break;
            case ExpandedWindowMode.CoverOnly:
                BtnToggleAlbum.IsChecked = true;
                BtnToggleLyric.IsChecked = false;
                RightPanel.IsVisible = false;
                LeftPanel.IsVisible = true;
                MainGrid.ColumnDefinitions[0].Width = new GridLength(1, GridUnitType.Star);
                MainGrid.ColumnDefinitions[1].Width = new GridLength(0);
                break;
            case ExpandedWindowMode.LyricOnly:
                BtnToggleAlbum.IsChecked = false;
                BtnToggleLyric.IsChecked = true;
                LeftPanel.IsVisible = false;
                RightPanel.IsVisible = true;
                MainGrid.ColumnDefinitions[0].Width = new GridLength(0);
                MainGrid.ColumnDefinitions[1].Width = new GridLength(1, GridUnitType.Star);
                break;
        }

        ApplyBoundlessLayout();
        UpdateControlStyle();
        if (_windowMode != ExpandedWindowMode.CoverOnly) StartLyricFade(1);
        _needsRedesign = true;
        _isRealClick = true;
        SyncLyricViewport();
    }

    private float GetLyricOpacity()
    {
        var start = Volatile.Read(ref _lyricFadeStart);
        if (start == 0) return _lyricFadeTo;
        var progress = (float)Math.Clamp(
            Stopwatch.GetElapsedTime(start).TotalMilliseconds / LyricFadeMilliseconds, 0, 1);
        var eased = progress * progress * (3 - 2 * progress);
        return _lyricFadeFrom + (_lyricFadeTo - _lyricFadeFrom) * eased;
    }

    private void StartLyricFade(float to, float? from = null)
    {
        var current = from ?? GetLyricOpacity();
        if (Math.Abs(current - to) < 0.001f && Math.Abs(_lyricFadeTo - to) < 0.001f) return;
        _lyricFadeFrom = current;
        _lyricFadeTo = to;
        Volatile.Write(ref _lyricFadeStart, Stopwatch.GetTimestamp());
        WakeLyricCanvas();
    }

    private int CountEffectiveLyricLines()
    {
        var info = _state.LyricInfo;
        if (info?.PureLyricInfo is HyALRCLyricInfo alrcLyricInfo)
            return alrcLyricInfo.ALRC?.Lines?.Count(line =>
                !string.IsNullOrWhiteSpace(line.RawText) ||
                (line.Words?.Any(word => !string.IsNullOrWhiteSpace(word.Word)) ?? false)) ?? 0;
        return info?.Lyrics?.Count(lyric => !string.IsNullOrWhiteSpace(lyric.LyricLine?.CurrentLyric)) ?? 0;
    }

    private void ApplyLyricAvailability()
    {
        var suppress = _lyricSettings.AutoHideLyricPanel &&
                       CountEffectiveLyricLines() <= (int)_lyricSettings.AutoHideLyricPanelLines;
        var animate = IsLoaded && _lyricAvailabilityApplied;
        _lyricAvailabilityApplied = true;
        if (suppress == _lyricsSuppressed) return;
        _lyricsSuppressed = suppress;
        var version = ++_lyricPanelVersion;
        if (suppress)
        {
            if (_windowMode == ExpandedWindowMode.LyricOnly)
            {
                _restoreLyricOnly = true;
                _windowMode = ExpandedWindowMode.CoverOnly;
                ChangeWindowMode();
                return;
            }
            if (_windowMode != ExpandedWindowMode.Both) return;
            if (!animate)
            {
                _windowMode = ExpandedWindowMode.CoverOnly;
                ChangeWindowMode();
                return;
            }
            _taskRunner.Forget(HideLyricPanelAsync(version), "hide lyric panel");
            return;
        }

        var restoreLyricOnly = _restoreLyricOnly;
        _restoreLyricOnly = false;
        if (_windowMode != ExpandedWindowMode.CoverOnly || _isManualChangeMode || _nowWidth <= ResponsiveBreakpointWidth)
        {
            if (restoreLyricOnly && _windowMode == ExpandedWindowMode.CoverOnly)
            {
                _windowMode = ExpandedWindowMode.LyricOnly;
                ChangeWindowMode();
                return;
            }
            StartLyricFade(1);
            return;
        }

        _windowMode = ExpandedWindowMode.Both;
        ChangeWindowMode();
    }

    private async Task HideLyricPanelAsync(int version)
    {
        StartLyricFade(0);
        await Task.Delay(TimeSpan.FromMilliseconds(LyricFadeMilliseconds));
        Dispatcher.UIThread.Post(() =>
        {
            if (version != _lyricPanelVersion || _isCleanedUp || _windowMode != ExpandedWindowMode.Both) return;
            _windowMode = ExpandedWindowMode.CoverOnly;
            ChangeWindowMode();
        });
    }

    private void BtnToggleBoundless_Click(object? sender, RoutedEventArgs e)
    {
        _uiSettings.ExpandedBoundlessMode = BtnToggleBoundless.IsChecked == true;
    }

    private void ApplyBoundlessLayout()
    {
        var enabled = _uiSettings.ExpandedBoundlessMode;
        BtnToggleBoundless.IsChecked = enabled;
        BoundlessLeft.IsVisible = enabled && LeftPanel.IsVisible;
        if (_canvasState.BoundlessMode == enabled) return;
        _canvasState.BoundlessMode = enabled;

        if (enabled)
        {
            if (ImageAlbumHost.RenderTransform is RotateTransform rt) rt.Angle = 0;
            LeftPanel.Children.Remove(ImageAlbumHost);
            BoundlessArtwork.Children.Insert(0, ImageAlbumHost);
        }
        else
        {
            BoundlessArtwork.Children.Remove(ImageAlbumHost);
            LeftPanel.Children.Insert(0, ImageAlbumHost);
        }

        var radius = new CornerRadius(enabled ? 0 : _uiSettings.AlbumRound ? 300 : 16);
        ImageAlbumHost.Margin = new Thickness(enabled ? 0 : 20);
        ImageAlbumHost.CornerRadius = radius;
        ImageAlbumHost.BorderThickness = new Thickness(enabled ? 0 : _uiSettings.AlbumBorderLength);
        ImageAlbumHost.HorizontalAlignment = enabled ? HorizontalAlignment.Stretch : HorizontalAlignment.Center;
        ImageAlbumHost.VerticalAlignment = enabled ? VerticalAlignment.Stretch : VerticalAlignment.Center;
        ImageAlbumHost.BoxShadow = enabled ? default : new BoxShadows(new BoxShadow { Blur = 36, OffsetY = 8, Color = Color.FromArgb(102, 0, 0, 0) });
        ImageAlbum.Stretch = enabled ? Stretch.UniformToFill : Stretch.Uniform;
        _dynamicCover.UpdateLayout(radius, enabled ? Stretch.UniformToFill : Stretch.UniformToFill);

        LeftPanel.VerticalAlignment = enabled ? VerticalAlignment.Bottom : VerticalAlignment.Center;
        LeftPanel.RowDefinitions[0].Height = enabled ? new GridLength(0) : new GridLength(2, GridUnitType.Star);
        TextBlockSongTitle.TextAlignment = enabled ? TextAlignment.Left : TextAlignment.Center;
        SongDetails.HorizontalAlignment = enabled ? HorizontalAlignment.Left : HorizontalAlignment.Center;
        SongInfo.HorizontalAlignment = enabled ? HorizontalAlignment.Left : HorizontalAlignment.Stretch;
        if (!enabled)
        {
            SongInfo.Margin = new Thickness(20, 0, 20, 20);
            SongInfo.Width = double.NaN;
        }
        UpdateRotationTimer();
    }

    private void UpdateControlStyle()
    {
        var apple = (_canvasState.BoundlessMode || _uiSettings.ExpandedControlStyle == ExpandedControlStyle.Apple) &&
                    _windowMode != ExpandedWindowMode.LyricOnly;
        LeftPanel.RowDefinitions[1].Height = apple || _canvasState.BoundlessMode
            ? GridLength.Auto : new GridLength(1, GridUnitType.Star);
        var changed = apple != _appleControlsActive || !_chromeStateApplied;
        _appleControlsActive = apple;
        if (!HasBoundlessCover) ResetBoundlessControls();
        ApplyControlVisibility();
        UpdateAlbumSizeLimit();
        if (apple) SyncControlsWidth();
        if (changed) ApplyChromeState();
        UpdateMoreButtonPlacement();
    }

    private void UpdateMoreButtonPlacement()
    {
        if (_isCleanedUp) return;
        var bottom = MoreButtonBottomMargin;
        if (_appleControlsActive && ApplePlaybackControls.IsVisible &&
            ApplePlaybackControls.Bounds.Width > 0 && ApplePlaybackControls.Bounds.Height > 0 &&
            MainGrid.Bounds.Width > 0)
        {
            var topLeft = ApplePlaybackControls.TranslatePoint(new Point(0, 0), MainGrid);
            if (topLeft is { } tl)
            {
                var right = tl.X + ApplePlaybackControls.Bounds.Width;
                var ctrlBottom = tl.Y + ApplePlaybackControls.Bounds.Height;
                var buttonLeft = MainGrid.Bounds.Width - MoreBtn.Margin.Right - MoreBtn.Width;
                var buttonTop = MainGrid.Bounds.Height - MoreButtonBottomMargin - MoreBtn.Height;
                if (right > buttonLeft - MoreButtonClearance && ctrlBottom > buttonTop - MoreButtonClearance)
                    bottom = Math.Max(bottom, MainGrid.Bounds.Height - tl.Y + MoreButtonClearance);
            }
        }

        if (Math.Abs(MoreBtn.Margin.Bottom - bottom) > 0.5)
            MoreBtn.Margin = new Thickness(MoreBtn.Margin.Left, MoreBtn.Margin.Top, MoreBtn.Margin.Right, bottom);
    }

    private void UpdateAlbumSizeLimit()
    {
        if (_canvasState.BoundlessMode)
        {
            var layout = BoundlessLayout.Measure(_nowWidth, _nowHeight, _windowMode);
            BoundlessLeft.Width = layout.ColumnWidth;
            BoundlessCover.Width = layout.CoverWidth;
            SongInfo.Margin = new Thickness(layout.Inset, 0, layout.Inset, 12);
            SongInfo.Width = layout.InfoWidth;
            UpdateCoverShade();
            ImageAlbumHost.MaxWidth = ImageAlbumHost.MaxHeight = double.PositiveInfinity;
            return;
        }

        if (_nowWidth <= 0 || _nowHeight <= 0) return;
        var columnWidth = _windowMode == ExpandedWindowMode.Both ? _nowWidth / 2.0 : _nowWidth;
        var maxScaleH = _appleControlsActive ? 0.46 : 0.56;
        var size = Math.Max(160, Math.Min(columnWidth * 0.65, _nowHeight * maxScaleH));
        ImageAlbumHost.MaxWidth = size;
        ImageAlbumHost.MaxHeight = size;
    }

    private void SongInfo_SizeChanged(object? sender, SizeChangedEventArgs e) => UpdateCoverShade();

    private void UpdateCoverShade()
    {
        if (!_canvasState.BoundlessMode || _nowHeight <= 0) return;
        if (CoverShadeBorder.Background is not LinearGradientBrush { GradientStops.Count: >= 3 } brush) return;
        var infoHeight = SongInfo.Bounds.Height + SongInfo.Margin.Bottom + MainGrid.Margin.Bottom + 30;
        var middleOffset = Math.Clamp(1 - infoHeight / _nowHeight, 0.1, 0.8);
        brush.GradientStops[1].Offset = middleOffset;
        brush.GradientStops[0].Offset = Math.Max(0, middleOffset - 0.38);
    }

    private void ApplyChromeState()
    {
        if (_isCleanedUp) return;
        _chromeStateApplied = true;
        var chromeVisible = !_isImmersive;
        if (_isImmersive) ResetBoundlessControls();
        ApplyControlVisibility();
        MoreBtn.Opacity = chromeVisible ? 1 : 0;
        MoreBtn.IsHitTestVisible = chromeVisible;
        if (!HasBoundlessCover)
        {
            ApplePlaybackControls.Opacity = chromeVisible ? 1 : 0;
            ApplePlaybackControls.IsHitTestVisible = chromeVisible;
        }
        if (!chromeVisible || !_appleControlsActive) SetCollapseButtonShown(false);
        MainGrid.Margin = new Thickness(0, 0, 0, _appleControlsActive ? 0 : PlaybarReservedHeight);
        UpdateCoverShade();
        if (_surfaceStore.IsExpanded) _surfaceStore.IsPlayBarSuppressed = _appleControlsActive || _isImmersive;
    }

    private void SetCollapseButtonShown(bool shown)
    {
        if (shown == _collapseButtonShown) return;
        _collapseButtonShown = shown;
        BtnCollapsePage.Opacity = shown ? 1 : 0;
        BtnCollapsePage.IsHitTestVisible = shown;
    }

    private void PageContainer_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_appleControlsActive || _isImmersive) return;
        SetCollapseButtonShown(e.GetPosition(PageContainer).Y <= CollapseButtonRevealHeight);
    }

    private void PageContainer_PointerExited(object? sender, PointerEventArgs e) => SetCollapseButtonShown(false);

    private void BtnToggleImmersive_Click(object? sender, RoutedEventArgs e)
    {
        if (BtnToggleImmersive.IsChecked == true) EnterImmersive();
        else ExitImmersive();
    }

    private void EnterImmersive()
    {
        if (_isImmersive) return;
        _isImmersive = true;
        BtnToggleImmersive.IsChecked = true;
        ApplyChromeState();
        ShowTransientHint(ImmersiveHint);
    }

    private void ExitImmersive()
    {
        if (!_isImmersive) return;
        _isImmersive = false;
        BtnToggleImmersive.IsChecked = false;
        ImmersiveHint.Opacity = 0;
        ApplyChromeState();
    }

    private static async void ShowTransientHint(Border hint)
    {
        hint.Opacity = 1;
        await Task.Delay(2800);
        hint.Opacity = 0;
    }

    private void OnEscapeRequested(object? sender, HandledEventArgs args)
    {
        if (args.Handled) return;
        if (_lyricBox.IsScrollPreviewing)
        {
            _lyricBox.ResetScrolling();
            args.Handled = true;
            return;
        }

        if (_isImmersive)
        {
            ExitImmersive();
            args.Handled = true;
            return;
        }

        _surfaceCoordinator.Collapse();
        args.Handled = true;
    }

    private void SyncControlsWidth()
    {
        var width = ImageAlbumHost.Bounds.Width;
        ApplePlaybackControls.MaxWidth = width > 0 ? Math.Max(width, ApplePlaybackControls.MinWidth) : double.PositiveInfinity;
    }

    private void BtnCollapsePage_Click(object? sender, RoutedEventArgs e) => _surfaceCoordinator.Collapse();

    private void Redesign()
    {
        if (_isCleanedUp) return;
        var window = TopLevel.GetTopLevel(this) as Window;
        BtnToggleFullScreen.IsChecked = window?.WindowState == WindowState.FullScreen;
        SyncLyricViewport();
        ApplyResponsiveWindowMode();
    }

    private void SyncLyricViewport()
    {
        if (_isCleanedUp || _canvasResourcesReleased) return;
        var pageWidth = Bounds.Width > 0 ? Bounds.Width : _nowWidth;
        if (pageWidth > 0)
        {
            LyricShowSize = _uiSettings.LyricSize <= 0
                ? Math.Max(pageWidth / 40.0, 32)
                : _uiSettings.LyricSize;
        }

        var dpi = _attachedTopLevel is { RenderScaling: > 0 } topLevel
            ? (float)(96.0 * Math.Max(0.5, topLevel.RenderScaling))
            : LuminousBackground.Dpi;
        _canvasState.RasterizationScale = dpi / 96f;
        var origin = RightPanel.TranslatePoint(new Point(0, 0), LuminousBackground) ?? new Point(_nowWidth * 0.5, 30);
        var lyricX = (float)origin.X;
        var lyricY = (float)origin.Y;
        var width = RightPanel.Bounds.Width > 0 ? Math.Max(0, RightPanel.Bounds.Width - LyricBoxRightPadding) : LyricWidth;
        var height = RightPanel.Bounds.Height > 0 ? (float)RightPanel.Bounds.Height : Math.Max(1, _nowHeight);
        if (width <= 0 || height <= 0) return;

        var viewportChanged = _needsRedesign ||
            Math.Abs(_lastChangedLyricWidth - width) > 0.5 ||
            Math.Abs(_lastRedesignHeight - height) > 0.5 ||
            Math.Abs(_canvasState.LyricRenderXOffset - lyricX) > 0.5f ||
            Math.Abs(_canvasState.LyricRenderYOffset - lyricY) > 0.5f ||
            Math.Abs(_lastAppliedDpi - dpi) > 0.5f;
        var fontChanged = Math.Abs(_lastAppliedFontSize - LyricShowSize) > 0.05;

        if (viewportChanged || fontChanged)
        {
            _needsRedesign = false;
            _canvasState.LyricRenderXOffset = lyricX;
            _canvasState.LyricRenderYOffset = lyricY;
            _lastRedesignHeight = (int)height;
            _lastChangedLyricWidth = width;
            _lastAppliedDpi = dpi;
            _lastAppliedFontSize = LyricShowSize;
            ApplyLyricLineSpacing();
            _lyricBox.Redesign((float)width, height, dpi);
            _lyricBox.ChangeRenderFontSize((float)LyricShowSize,
                _lyricSettings.TranslationSize > 0 ? _lyricSettings.TranslationSize : (float)LyricShowSize / 2,
                _lyricSettings.RomajiSize > 0 ? _lyricSettings.RomajiSize : (float)LyricShowSize / 2,
                _lyricSettings.SublineLyricSize,
                _lyricSettings.SublineTranslationSize,
                _lyricSettings.SublineRomajiSize);
            WakeLyricCanvas();
        }
    }

    private void ApplyResponsiveWindowMode()
    {
        if (_isManualChangeMode) return;
        if (_nowWidth <= ResponsiveBreakpointWidth && _windowMode == ExpandedWindowMode.Both)
        {
            _windowMode = ExpandedWindowMode.CoverOnly;
            ChangeWindowMode();
        }
        else if (_nowWidth > ResponsiveBreakpointWidth && _windowMode != ExpandedWindowMode.Both && !_lyricsSuppressed)
        {
            _windowMode = ExpandedWindowMode.Both;
            ChangeWindowMode();
        }
    }

    private void ImageAlbum_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        if (_appleControlsActive) SyncControlsWidth();
    }

    public void LoadLyricsBox()
    {
        Volatile.Write(ref _lyricEventSong, _state.NowPlayingProviderItem);
        Dispatcher.UIThread.Post(() =>
        {
            Volatile.Write(ref _lyricApplyQueued, 0);
            if (_isCleanedUp || _canvasResourcesReleased) return;
            var lyricOwner = Volatile.Read(ref _lyricEventSong);
            var pending = _state.IsLyricPending;
            var lyricInfo = _state.LyricInfo;
            var duration = _state.Duration > TimeSpan.Zero
                ? _state.Duration.TotalMilliseconds
                : _player.PrimaryDuration.TotalMilliseconds;

            if (lyricInfo.PureLyricInfo is not HyALRCLyricInfo alrcLyricInfo)
            {
                _lyricBox.SetLyricLines(LrcConverter.Convert(
                    Utils.ConvertToALRC(lyricInfo.Lyrics, duration),
                    lyricInfo.LyricMetadata,
                    lyricInfo.SongMetadata,
                    _lyricSettings.OptimizeLyric,
                    _lyricSettings.GetInterludeBarThresholdMs()));
            }
            else
            {
                _lyricBox.SetLyricLines(LrcConverter.Convert(
                    alrcLyricInfo.ALRC,
                    alrcLyricInfo.LyricMetadata,
                    alrcLyricInfo.SongMetadata,
                    _lyricSettings.OptimizeLyric,
                    _lyricSettings.GetInterludeBarThresholdMs()));
            }

            _lyricBox.ChangeAlignment(_uiSettings.LyricAlignment switch
            {
                LyricAlignment.Center => TextAlignment.Center,
                LyricAlignment.Right => TextAlignment.Right,
                _ => TextAlignment.Left
            });
            _lyricBox.ReflowTime(0);
            _lyricTrackGuard.Adopt(lyricOwner);
            if (_state.NowPlayingProviderItem == null) return;
            RefreshUIColor();
            if (!pending) ApplyLyricAvailability();
            Redesign();
            _lyricHasBeenLoaded = true;
            WakeLyricCanvas();
        });
    }

    private void OnEnteringForeground(object? sender, EventArgs e)
    {
        WakeLyricCanvas();
        OnSongChange();
        _taskRunner.Forget(RefreshAlbumCoverAsync(), "refresh expanded player cover");
        if (!_lyricHasBeenLoaded) HyPlayList_OnLyricLoaded();
    }

    public void OnSongChange()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_isCleanedUp) return;
            ViewModel.SyncFromState();
            UpdateSpeedDisplay();
            ApplyControlVisibility();
        });
    }

    public void RefreshUIColor()
    {
        var theme = ViewModel.DisplayedTheme;
        _lyricBox.ChangeRenderColor(theme.IdleBrush.Color, theme.AccentBrush.Color);
    }

    private void ApplyPlaybackTheme(PlaybackThemeSnapshot theme)
    {
        ViewModel.DisplayedTheme = theme;
        _canvasState.IsBrightTheme = theme.IsBright;
        var shade = theme.IsBright ? Colors.White : Colors.Black;
        if (CoverShadeBorder.Background is LinearGradientBrush { GradientStops.Count: >= 3 } brush)
        {
            brush.GradientStops[0].Color = Color.FromArgb(0, shade.R, shade.G, shade.B);
            brush.GradientStops[1].Color = Color.FromArgb(153, shade.R, shade.G, shade.B);
            brush.GradientStops[2].Color = Color.FromArgb(217, shade.R, shade.G, shade.B);
        }
        _surfaceStore.Theme = theme;
    }

    private void LyricBoxContainer_OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        WakeLyricCanvas();
        if (!_expandedCanvasHost.TryHandlePointer(e))
            _lyricBox.LyricView_OnPointerWheelChanged(sender!, e);
    }

    private void ToggleButtonTranslation_OnClick(object? sender, RoutedEventArgs e)
    {
        _lyricBox.EnableTranslation = ToggleButtonTranslation.IsChecked == true;
        WakeLyricCanvas();
    }

    private void ToggleButtonSound_OnClick(object? sender, RoutedEventArgs e)
    {
        _lyricBox.EnableTransliteration = ToggleButtonSound.IsChecked == true;
        WakeLyricCanvas();
    }

    private void AlbumHyperlinkBtn_OnTapped(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (_state.NowPlayingProviderItem is SingleSongBase providerSong)
            {
                var albumId = providerSong.Album?.ActualId;
                if (!string.IsNullOrEmpty(albumId) && albumId != "0")
                    _navigation.Navigate(typeof(AlbumPage), albumId);
            }
            _surfaceCoordinator.Collapse();
        }
        catch { }
    }

    private async void TextBlockSinger_OnTapped(object? sender, RoutedEventArgs e)
    {
        try
        {
            if (_state.NowPlayingProviderItem is IHasCreators creatorsProvider)
            {
                var creators = await creatorsProvider.GetCreatorsAsync();
                if (creators is { Count: > 1 })
                {
                    await new ArtistSelectDialog(creators).ShowAsync();
                    return;
                }
                if (creators is { Count: 1 } && !string.IsNullOrWhiteSpace(creators[0].ActualId))
                    _navigation.Navigate(typeof(ArtistPage), creators[0].ActualId);
            }
            _surfaceCoordinator.Collapse();
        }
        catch { }
    }

    private async void SaveAlbumImage_Click(object? sender, RoutedEventArgs e) =>
        await _shareSave.SaveAlbumImageAsync();

    private void CopySongName_Click(object? sender, RoutedEventArgs e) =>
        _shareSave.CopySongName();

    private void BtnToggleWindowsMode_Checked(object? sender, RoutedEventArgs e)
    {
        if (!_isRealClick) return;
        _isManualChangeMode = true;
        _restoreLyricOnly = false;
        _lyricPanelVersion++;
        if (BtnToggleAlbum.IsChecked == true && BtnToggleLyric.IsChecked == true)
            _windowMode = ExpandedWindowMode.Both;
        else if (BtnToggleAlbum.IsChecked == true)
            _windowMode = ExpandedWindowMode.CoverOnly;
        else if (BtnToggleLyric.IsChecked == true)
            _windowMode = ExpandedWindowMode.LyricOnly;
        ChangeWindowMode();
    }

    private void BtnToggleFullScreen_Checked(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not Window window) return;
        window.WindowState = BtnToggleFullScreen.IsChecked == true
            ? WindowState.FullScreen
            : WindowState.Normal;
    }

    private void LyricBox_ScrollPreviewChanged()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (_isCleanedUp) return;
            LyricPreviewHint.Opacity = _lyricBox.IsScrollPreviewing ? 1 : 0;
        });
    }

    private IEnumerable<(FARadioMenuFlyoutItem Item, LyricSourceKind Kind)> LyricSourceItems()
    {
        yield return (LyricSourceOwn, LyricSourceKind.Own);
        yield return (LyricSourceAmll, LyricSourceKind.Amll);
        yield return (LyricSourceKugou, LyricSourceKind.Kugou);
        yield return (LyricSourceLrclib, LyricSourceKind.Lrclib);
    }

    private static string LyricSourceName(LyricSourceKind kind, SingleSongBase song) =>
        kind switch
        {
            LyricSourceKind.Own => song is LocalSong ? "本地文件" : "网易云",
            LyricSourceKind.Amll => "AMLL TTML Database",
            LyricSourceKind.Kugou => "酷狗音乐",
            LyricSourceKind.Lrclib => "LRCLIB",
            _ => "自动"
        };

    private async void MoreFlyout_Opening(object? sender, EventArgs e)
    {
        _lyricSourceCts?.Cancel();
        _lyricSourceCts?.Dispose();
        _lyricSourceCts = null;
        UpdateSpeedDisplay();
        ToggleSpeedChangesPitch.IsChecked = _playbackSettings.SpeedChangesPitch;

        var song = _state.NowPlayingProviderItem;
        ReloadCoverItem.IsEnabled = song is not null && !_uiSettings.NoImage;
        ReloadLyricsItem.IsEnabled = song is not null;
        if (song is null)
        {
            LyricSourceMenu.IsEnabled = false;
            return;
        }

        var cts = new CancellationTokenSource();
        _lyricSourceCts = cts;
        LyricSourceMenu.IsEnabled = true;
        var choice = _lyricService.GetLyricSourceChoice(song);
        LyricSourceAuto.IsChecked = choice == LyricSourceKind.Auto;
        LyricSourceAuto.Text = _lyricService.CurrentLyricSource is { } current && choice == LyricSourceKind.Auto
            ? $"自动（当前：{LyricSourceName(current, song)}）"
            : "自动";

        var checks = new List<Task>();
        foreach (var (item, kind) in LyricSourceItems())
        {
            item.IsChecked = choice == kind;
            item.IsEnabled = false;
            item.Text = $"{LyricSourceName(kind, song)}（检查中…）";
            checks.Add(UpdateLyricSourceItemAsync(item, kind, song, cts.Token));
        }

        await Task.WhenAll(checks);
    }

    private async Task UpdateLyricSourceItemAsync(FARadioMenuFlyoutItem item, LyricSourceKind kind,
        SingleSongBase song, CancellationToken ct)
    {
        LyricSourceOption option;
        try
        {
            option = await _lyricService.CheckLyricSourceAsync(song, kind, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return;
        }
        catch
        {
            option = new LyricSourceOption(kind, LyricSourceState.Unavailable, false);
        }

        if (ct.IsCancellationRequested || !ReferenceEquals(song, _state.NowPlayingProviderItem)) return;
        Dispatcher.UIThread.Post(() =>
        {
            item.IsEnabled = option.State == LyricSourceState.Available;
            item.Text = LyricSourceName(kind, song) + option switch
            {
                { State: LyricSourceState.Available, WordLevel: true } => "（逐字）",
                { State: LyricSourceState.Available } => "（逐行）",
                { State: LyricSourceState.Disabled } => "（未启用）",
                _ => "（无歌词）"
            };
        });
    }

    private void ReloadCover_Click(object? sender, RoutedEventArgs e)
    {
        if (_isCleanedUp || _uiSettings.NoImage || _state.NowPlayingProviderItem is not { } song) return;
        _taskRunner.Forget(ReloadCoverAsync(song), "reload expanded player cover");
    }

    private async Task ReloadCoverAsync(SingleSongBase song)
    {
        var previous = EffectiveCoverBytes;
        _dynamicCover.Load(song, forceRefresh: true);
        await _coverNotifications.RefreshCoverAsync(song, forceRefresh: true);
        if (!_isCleanedUp && ReferenceEquals(song, _state.NowPlayingProviderItem) &&
            ReferenceEquals(previous, EffectiveCoverBytes))
            await RefreshAlbumCoverAsync();
    }

    private void ReloadLyrics_Click(object? sender, RoutedEventArgs e)
    {
        if (_isCleanedUp || _state.NowPlayingProviderItem is not { } song) return;
        _lyricSourceCts?.Cancel();
        _taskRunner.Forget(_lyricService.ReloadLyricsAsync(song), "reload expanded player lyrics");
    }

    private async void LyricSource_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is not AvaloniaObject ao || ao.GetValue(TagProperty) is not string tag ||
            !Enum.TryParse<LyricSourceKind>(tag, out var kind) ||
            _state.NowPlayingProviderItem is not { } song)
            return;
        try
        {
            await _lyricService.SelectLyricSourceAsync(song, kind);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"Lyric source switch failed: {ex.Message}");
        }
    }

    private async void BtnLoadLocalLyric(object? sender, RoutedEventArgs e)
    {
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel?.StorageProvider is null) return;
        var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择本地歌词文件",
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType("歌词文件") { Patterns = ["*.lrc", "*.yrc", "*.qrc", "*.alrc", "*.ttml", "*.lys"] }
            ]
        });
        var path = files.FirstOrDefault()?.TryGetLocalPath();
        if (string.IsNullOrEmpty(path)) return;
        var lyricInfo = await _lyricService.ImportLyricsAsync(path, _state.NowPlayingProviderItem);
        if (lyricInfo?.PureLyricInfo is HyALRCLyricInfo alrcLyricInfo)
        {
            _lyricBox.SetLyricLines(LrcConverter.Convert(
                alrcLyricInfo.ALRC,
                optimizeLyric: _lyricSettings.OptimizeLyric,
                interludeThresholdMs: _lyricSettings.GetInterludeBarThresholdMs()));
        }
        else
        {
            LoadLyricsBox();
        }
    }

    private void UpdateSpeedDisplay() =>
        ItemSpeedDisplay.Text = "播放速度: x" + _state.PlaybackSpeed.ToString("0.0#", CultureInfo.InvariantCulture);

    private void ApplyPlaybackSpeed(double speed)
    {
        _control.SetPlaybackSpeed(speed);
        UpdateSpeedDisplay();
    }

    private void BtnSpeedMinusClick(object? sender, RoutedEventArgs e) => ApplyPlaybackSpeed(_state.PlaybackSpeed - 0.1);
    private void BtnSpeedPlusClick(object? sender, RoutedEventArgs e) => ApplyPlaybackSpeed(_state.PlaybackSpeed + 0.1);
    private void TbNowSpeed_OnTapped(object? sender, RoutedEventArgs e) => ApplyPlaybackSpeed(1);

    private void SpeedChangesPitch_Click(object? sender, RoutedEventArgs e)
    {
        _playbackSettings.SpeedChangesPitch = ToggleSpeedChangesPitch.IsChecked == true;
        ApplyPlaybackSpeed(_state.PlaybackSpeed);
    }

    private void BtnCopyLyricClicked(object? sender, RoutedEventArgs e) => _shareSave.ShowLyricShareDialog();

    private void ApplyBackgroundVisibility()
    {
        var bg = EffectiveBackgroundType;
        CoverBlurImage.IsVisible = bg == BackgroundType.CoverBlur;
        LuminousBackgroundContainer.IsVisible = bg == BackgroundType.Animated;
        BlackCover.IsVisible = bg is BackgroundType.CoverBlur or BackgroundType.CoverTheme or BackgroundType.Animated;
        BlackCover.Opacity = bg == BackgroundType.Animated ? 1 : 0;
        AcrylicCover.IsVisible = bg is BackgroundType.CoverBlur or BackgroundType.Animated;
        BrightDimmer.IsVisible = bg is not (BackgroundType.Isolation or BackgroundType.LikeApple);
        UpdateRotationTimer();
    }

    private void Page_Loaded(object? sender, RoutedEventArgs e)
    {
        var radius = new CornerRadius(_uiSettings.AlbumRound ? 300 : 16);
        ImageAlbumHost.CornerRadius = radius;
        ImageAlbumHost.BorderThickness = new Thickness(_uiSettings.AlbumBorderLength);
        _dynamicCover.UpdateLayout(radius, Stretch.UniformToFill);
        _lifecycle.IsInBackground = false;

        _nowWidth = (int)Bounds.Width;
        _nowHeight = (int)Bounds.Height;
        if (_nowWidth > 0)
        {
            LyricShowSize = _uiSettings.LyricSize <= 0 ? Math.Max(_nowWidth / 40.0, 32) : _uiSettings.LyricSize;
            LyricWidth = CalculateLyricWidth();
        }

        AttachTopLevelListeners();
        ApplyBackgroundVisibility();
        ViewModel.SyncFromState();
        OnSongChange();
        _taskRunner.Forget(RefreshAlbumCoverAsync(), "refresh expanded player cover");
        ChangeWindowMode();
        UpdateRotationTimer();
        LoadLyricsBox();
        WakeLyricCanvas();
    }

    public async Task RefreshAlbumCoverAsync()
    {
        if (_isCleanedUp || _canvasResourcesReleased || _lifecycle.IsInBackground) return;
        var cover = EffectiveCoverBytes;
        if (cover is null || cover.Length == 0) return;

        var ticket = _coverColorGate.Begin(cover, Stopwatch.GetTimestamp());
        var applied = false;
        try
        {
            var colors = await ExtractCoverColorsAsync(cover);
            if (!_coverColorGate.IsCurrent(ticket, EffectiveCoverBytes)) return;
            WakeLyricCanvas();
            await Dispatcher.UIThread.InvokeAsync(() => applied = ApplyAlbumCover(ticket, cover, colors));
        }
        catch { }
        finally
        {
            _coverColorGate.Complete(ticket, applied);
            if (!ReferenceEquals(ticket.Cover, EffectiveCoverBytes)) ReconcileAlbumCover();
        }
    }

    private void ReconcileAlbumCover()
    {
        if (_coverColorGate.NeedsRefresh(EffectiveCoverBytes, Stopwatch.GetTimestamp()))
            _taskRunner.Forget(RefreshAlbumCoverAsync(), "refresh expanded player cover");
    }

    private async Task<CoverColors?> ExtractCoverColorsAsync(byte[] coverBytes)
    {
        var backgroundType = EffectiveBackgroundType;
        var lyricColor = _uiSettings.LyricColor;
        var generatorType = _uiSettings.ColorGeneratorType;
        var useLab = _lyricSettings.ImpressionistLABSpace;
        var usesPalette = backgroundType is BackgroundType.Animated or BackgroundType.Isolation or BackgroundType.LikeApple;
        try
        {
            var (mainColor, palette) = await Task.Run(async () =>
            {
                using var ms1 = new MemoryStream(coverBytes, writable: false);
                var themeColor = await ColorHelper.ExtractThemeColorFromStream(ms1, generatorType);
                if (!usesPalette) return (themeColor, (List<Vector3>?)null);
                using var ms2 = new MemoryStream(coverBytes, writable: false);
                return (themeColor, await ColorHelper.ExtractPaletteFromStream(ms2, generatorType, useLab));
            });

            var theme = mainColor;
            if (palette is { Count: > 0 })
            {
                var themeVector = Vector3.Zero;
                foreach (var item in palette) themeVector += item;
                themeVector /= palette.Count;
                theme = Color.FromArgb(255, (byte)themeVector.X, (byte)themeVector.Y, (byte)themeVector.Z);
            }

            var isBright = lyricColor is LyricColor.Auto or LyricColor.FollowCover
                ? !new Vector3(theme.R, theme.G, theme.B).RGBVectorLStarIsDark()
                : lyricColor == LyricColor.Black;
            return new CoverColors(mainColor, theme, palette, isBright,
                (0.2126 * theme.R + 0.7152 * theme.G + 0.0722 * theme.B) / 255);
        }
        catch
        {
            return null;
        }
    }

    private bool ApplyAlbumCover(CoverColorTicket ticket, byte[] coverBytes, CoverColors? colors)
    {
        if (_isCleanedUp || _canvasResourcesReleased || _uiSettings.NoImage ||
            !_coverColorGate.IsCurrent(ticket, EffectiveCoverBytes))
            return false;

        try
        {
            using var ms = new MemoryStream(coverBytes, writable: false);
            var bitmap = new Bitmap(ms);
            ViewModel.Cover = bitmap;
            CoverBlurImage.Source = bitmap;
            _dynamicCover.OnCoverDisplayed(ticket.Cover, bitmap);
        }
        catch { }

        if (_isCleanedUp || _canvasResourcesReleased ||
            !_coverColorGate.TryApply(ticket, EffectiveCoverBytes))
            return false;

        if (colors is not null) ApplyCoverColors(colors);
        WakeLyricCanvas();

        if (EffectiveBackgroundType == BackgroundType.LikeApple)
        {
            _likeAppleBackgroundLayer.SetArtwork(coverBytes);
            WakeLyricCanvas();
        }

        return colors is not null;
    }

    private void ApplyCoverColors(CoverColors colors)
    {
        var backgroundType = EffectiveBackgroundType;
        _albumMainColor = colors.MainColor;
        _coverLuminance = colors.Luminance;
        if (colors.Palette is { Count: > 0 } palette)
        {
            if (backgroundType == BackgroundType.Animated)
                _albumColors = [.. palette.Select(c => Color.FromArgb(255, (byte)c.X, (byte)c.Y, (byte)c.Z))];
            else if (backgroundType == BackgroundType.Isolation)
                _albumColorVectors = [.. palette.Select(t => t / 255f)];
        }

        if (backgroundType is BackgroundType.CoverTheme)
            PageContainer.Background = new SolidColorBrush(colors.MainColor);
        else if (backgroundType is BackgroundType.Isolation or BackgroundType.LikeApple)
            PageContainer.Background = new SolidColorBrush(colors.Theme);

        if (backgroundType == BackgroundType.Animated)
            BlackCover.Background = new SolidColorBrush(colors.IsBright
                ? Color.FromArgb(80, 255, 255, 255)
                : Color.FromArgb(80, 0, 0, 0));

        var dimBackground = colors.IsBright && _uiSettings.LyricColor != LyricColor.Black &&
                            backgroundType != BackgroundType.LikeApple;
        var dimAmount = dimBackground
            ? (float)Math.Clamp((_coverLuminance - 0.35) / 0.65 * 0.45, 0.08, MaxBackgroundDim)
            : 0f;
        if (backgroundType == BackgroundType.Isolation)
        {
            _isolationBackgroundLayer.SetBrightDim(dimBackground, dimAmount);
            BrightDimmer.Opacity = 0;
        }
        else
        {
            BrightDimmer.Opacity = dimAmount;
        }

        ApplyPlaybackTheme(ExpandedPlayerThemeFactory.Create(_uiSettings, _lyricSettings, _albumMainColor,
            colors.IsBright && !dimBackground));

        if (backgroundType == BackgroundType.LikeApple)
            _likeAppleBackgroundLayer.SetLightTheme(colors.IsBright);

        RefreshUIColor();

        if (backgroundType == BackgroundType.Animated && _albumColors.Count > 0)
        {
            Border[] cells = [BgRect00, BgRect01, BgRect02, BgRect10, BgRect11, BgRect12, BgRect20, BgRect21, BgRect22];
            for (var i = 0; i < cells.Length; i++)
                cells[i].Background = new SolidColorBrush(_albumColors[i % _albumColors.Count]);
        }

        if (backgroundType == BackgroundType.Isolation)
        {
            _canvasState.AlbumColorVectors = _albumColorVectors;
            _isolationBackgroundLayer.ApplyShaderProperties();
        }
    }

    private sealed record CoverColors(Color MainColor, Color Theme, List<Vector3>? Palette, bool IsBright, double Luminance);

    private void OnPlaybarVisibilityChanged(object? sender, PlayBarVisibilityChangedEventArgs args)
    {
        if (_appleControlsActive || _isImmersive) return;
        if (!args.IsActivated && !_playBarAutoHide.IsActive) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_isCleanedUp) return;
            MoreBtn.Opacity = args.IsActivated ? 1 : 0;
        });
    }

    private void LuminousBackground_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        _canvasState.Overscan = (float)Math.Max(0, -LuminousBackground.Margin.Right);
        WakeLyricCanvas();
    }

    private void LuminousBackground_CreateResources(object? sender, CanvasDevice device)
    {
        if (_isCleanedUp || _canvasResourcesReleased) return;
        SyncCanvasState();
        SyncCanvasSettings();
        ConfigureFramePacing();
        _expandedCanvasHost.CreateResources(LuminousBackground, device);
        if (EffectiveBackgroundType == BackgroundType.LikeApple && EffectiveCoverBytes is { Length: > 0 } bytes)
            _likeAppleBackgroundLayer.SetArtwork(bytes);
    }

    private void LuminousBackground_Update(object? sender, CanvasTimingInformation timing)
    {
        if (_isCleanedUp || _canvasResourcesReleased) return;
        SyncCanvasState();
        if (_player.EnableFFTProcessing && _player.TryReadPrimaryPcm(_pcmScratch, out var sampleRate))
            _fft.ProcessFFT(_pcmScratch, sampleRate);
        if (_canvasState.FramePacer.MarkUpdate(Stopwatch.GetTimestamp()))
            _expandedCanvasHost.Update(LuminousBackground, timing);
        TryPauseIdleLyricCanvas();
    }

    private void LuminousBackground_Draw(object? sender, SkiaCanvasDrawEventArgs args)
    {
        if (_isCleanedUp || _canvasResourcesReleased) return;
        SyncCanvasState();
        var pacer = _canvasState.FramePacer;
        var drawStartedAt = Stopwatch.GetTimestamp();
        var frame = pacer.BeginFrame(drawStartedAt);
        var effectiveTiming = new CanvasTimingInformation(
            TimeSpan.FromTicks(frame.ElapsedTicks > 0 ? frame.ElapsedTicks : args.Timing.ElapsedTime.Ticks),
            TimeSpan.FromTicks(frame.TotalTicks > 0 ? frame.TotalTicks : args.Timing.TotalTime.Ticks),
            frame.FrameCount,
            args.Timing.IsRunningSlowly);
        _expandedCanvasHost.Draw(LuminousBackground, args.DrawingSession, effectiveTiming);
        var drawnAt = Stopwatch.GetTimestamp();
        _canvasState.LastFrameDrawMilliseconds = _canvasState.ShowDebugOverlay
            ? Stopwatch.GetElapsedTime(drawStartedAt, drawnAt).TotalMilliseconds
            : 0;
        pacer.EndFrame(drawnAt);
    }

    private void ConfigureFramePacing()
    {
        var fps = _lyricSettings.IsolationFullThrottle ? 240.0 : Math.Clamp(_lyricSettings.IsolationFPS, 15, 240);
        LuminousBackground.TargetElapsedTime = TimeSpan.FromSeconds(1.0 / fps);
        _canvasState.FramePacer.Configure(!_lyricSettings.IsolationFullThrottle, _lyricSettings.IsolationFPS);
    }

    private void LeftPanel_Tapped(object? sender, TappedEventArgs e)
    {
        if (!HasBoundlessCover)
        {
            SingleViewModeToggle();
            return;
        }

        if (e.Source is Visual visual)
        {
            for (Visual? cur = visual; cur is not null && !ReferenceEquals(cur, sender); cur = cur.GetVisualParent())
            {
                if (cur is Button or ExpandedPlaybackControls) return;
            }
        }

        e.Handled = true;
        SetBoundlessControlsExpanded(!_boundlessExpanded);
    }

    private void LyricBox_Tapped(object? sender, TappedEventArgs e)
    {
        _lyricBox.LyricView_Tapped(sender!, e);
    }

    private void LyricView_DoubleTapped(object? sender, TappedEventArgs e)
    {
        WakeLyricCanvas();
        _lyricBox.OnDoubleTapped(sender!, e);
    }

    private void LyricView_OnPointerExited(object? sender, PointerEventArgs e)
    {
        WakeLyricCanvas();
        if (!_expandedCanvasHost.TryHandlePointer(e))
            _lyricBox.LyricView_OnPointerExited(sender!, e);
    }

    private void LyricView_OnPointerMoved(object? sender, PointerEventArgs e)
    {
        WakeLyricCanvas();
        if (!_expandedCanvasHost.TryHandlePointer(e))
            _lyricBox.LyricView_OnPointerMoved(sender!, e);
    }

    private void LyricView_OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        WakeLyricCanvas();
        if (e.GetCurrentPoint(LuminousBackground).Properties.IsRightButtonPressed && _lyricBox.IsScrollPreviewing)
        {
            _lyricBox.ResetScrolling();
            e.Handled = true;
            return;
        }
        if (!_expandedCanvasHost.TryHandlePointer(e))
            _lyricBox.LyricView_OnPointerPressed(sender!, e);
    }

    private void LyricView_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        WakeLyricCanvas();
        if (!_expandedCanvasHost.TryHandlePointer(e))
            _lyricBox.LyricView_PointerReleased(sender!, e);
    }

    private void OnLyricEffectSettingsChanged(object? sender, LyricRenderSettingsChangedEventArgs args)
    {
        _lyricBox.SetRenderSettings(args.Settings);
        WakeLyricCanvas();
    }

    private void LuminousBackground_OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (_canvasResourcesReleased) return;
        _canvasResourcesReleased = true;
        LuminousBackground.StopAndRunWhileIdle(() =>
        {
            _canvasState.LyricBox = null;
            _lyricBox.ReleaseResources();
            _debugOverlayLayer.Dispose();
            _isolationBackgroundLayer.DisposeShader();
            _likeAppleBackgroundLayer.Dispose();
        });
    }

    private void Page_Unloaded(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.FullScreen } w)
            w.WindowState = WindowState.Normal;
        CleanupPageReferences();
    }

    private void AttachTopLevelListeners()
    {
        DetachTopLevelListeners();
        _attachedTopLevel = TopLevel.GetTopLevel(this);
        if (_attachedTopLevel is not null)
            _attachedTopLevel.ScalingChanged += OnTopLevelScalingChanged;
        if (_attachedTopLevel is Window win)
        {
            _attachedWindow = win;
            _attachedWindow.PropertyChanged += OnWindowPropertyChanged;
        }
        UpdateTitleBarForWindowState();
    }

    private void DetachTopLevelListeners()
    {
        if (_attachedTopLevel is not null)
        {
            _attachedTopLevel.ScalingChanged -= OnTopLevelScalingChanged;
            _attachedTopLevel = null;
        }
        if (_attachedWindow is not null)
        {
            _attachedWindow.PropertyChanged -= OnWindowPropertyChanged;
            _attachedWindow = null;
        }
    }

    private void OnTopLevelScalingChanged(object? sender, EventArgs e)
    {
        if (_isCleanedUp) return;
        SyncLyricViewport();
    }

    private void OnWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (_isCleanedUp || e.Property != Window.WindowStateProperty) return;
        UpdateTitleBarForWindowState();
    }

    private void UpdateTitleBarForWindowState()
    {
        var isFullScreen = _attachedWindow?.WindowState == WindowState.FullScreen;
        ExpandedTitleBar.IsHitTestVisible = !isFullScreen;
        BtnToggleFullScreen.IsChecked = isFullScreen;
    }

    private void CleanupPageReferences()
    {
        if (_isCleanedUp) return;
        _isCleanedUp = true;
        DetachTopLevelListeners();
        _boundlessHideTimer.Stop();
        _rotateTimer.Stop();
        _lyricSourceCts?.Cancel();
        _lyricSourceCts?.Dispose();
        _lyricSourceCts = null;

        _globalTimer.SecondTick -= OnSecondTick;
        _lifecycle.EnteredForeground -= OnEnteringForeground;
        _playBarAutoHide.VisibilityChanged -= OnPlaybarVisibilityChanged;
        _state.PropertyChanged -= OnPlaybackStatePropertyChanged;
        _surfaceStore.PropertyChanged -= OnSurfaceStorePropertyChanged;
        _surfaceStore.EscapeRequested -= OnEscapeRequested;
        _control.SeekRequested -= OnSeekRequested;
        _lyricSettings.PropertyChanged -= OnLyricSettingsPropertyChanged;
        _uiSettings.PropertyChanged -= OnUISettingsChanged;
        _playbackSettings.PropertyChanged -= OnPlaybackSettingsChanged;
        _lyricRenderSettings.SettingsChanged -= OnLyricEffectSettingsChanged;

        _lyricBox.OnBeforeRender -= LyricBox_OnBeforeRender;
        _lyricBox.ScrollPreviewChanged -= LyricBox_ScrollPreviewChanged;
        _lyricBox.OnChanged -= WakeLyricCanvas;
        _lyricBox.OnLyricLineClicked -= LyricBoxOnOnRequestSeek;

        ViewModel.Dispose();
        _dynamicCover.Dispose();
        _player.EnableFFTProcessing = _playbackSettings.EnableFFT || _playbackSettings.ShowSpectrum;
    }
}
