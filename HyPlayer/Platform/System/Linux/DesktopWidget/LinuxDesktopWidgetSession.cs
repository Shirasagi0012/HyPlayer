#if HYPLAYER_LINUX
#nullable enable
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using HyPlayer.Domain;
using HyPlayer.Domain.Lyrics;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Lyrics.Effects;
using HyPlayer.Features.Playback.Services;
using HyPlayer.LyricRenderer;
using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.RollingCalculators;
using HyPlayer.LyricRenderer.Skia;
using HyPlayer.Platform.Imaging;
using HyPlayer.Platform.Playback;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.Shell.ExpandedPlayer;
using HyPlayer.Shell.ExpandedPlayer.ExpandedCanvas;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using LrcConverter = HyPlayer.Domain.Lyrics.LrcConverter;

namespace HyPlayer.Platform.SystemServices.Linux.DesktopWidget;

/// <summary>
/// Headless SkiaSharp render session bound to one connected desktop widget client.
/// Reuses HyPlayer's Isolation / LikeApple / Spectrum / Lyrics layers without any
/// Avalonia control or UI-thread dependency, streaming frames via double-buffered memfd.
/// </summary>
internal sealed class LinuxDesktopWidgetSession : IDisposable
{
    private const float MaxBackgroundDim = 0.45f;
    private const float LyricVerticalMargin = 16f;
    private const float LyricRightPadding = 20f;
    private static readonly Vector3[] DefaultPaletteVectors =
    [
        new(0.11f, 0.14f, 0.24f),
        new(0.18f, 0.22f, 0.36f),
        new(0.08f, 0.11f, 0.19f),
        new(0.24f, 0.18f, 0.34f)
    ];

    private readonly Socket _socket;
    private readonly PlaybackStateService _playbackState;
    private readonly IPlayer _player;
    private readonly FFTProcessor _fftProcessor;
    private readonly UISettings _uiSettings;
    private readonly LyricSettings _lyricSettings;
    private readonly PlaybackSettings _playbackSettings;
    private readonly ILyricRenderSettingsService _lyricRenderSettings;
    private readonly Action<LinuxDesktopWidgetSession> _onClosed;

    private readonly CancellationTokenSource _cts = new();
    private readonly ManualResetEventSlim _wakeSignal = new(false);
    private readonly object _configGate = new();
    private readonly object _stateGate = new();

    private readonly OffscreenSkiaCanvasHost _offscreenHost = new();
    private readonly ExpandedCanvasHost _canvasHost = new();
    private readonly ExpandedCanvasState _canvasState = new();
    private readonly IsolationBackgroundLayer _isolationLayer;
    private readonly LikeAppleBackgroundLayer _likeAppleLayer;
    private readonly SpectrumLayer _spectrumLayer;
    private readonly LyricsLayer _lyricsLayer;
    private readonly LyricRenderView _lyricBox = new();
    private readonly LyricClock _lyricClock = new();

    private LinuxMemfdDoubleBuffer? _sharedBuffer;
    private uint _bufferGeneration;
    private int _nextSlot;

    private WidgetConfigPacket _config;
    private bool _hasConfig;
    private bool _dirty = true;
    private bool _lyricsDirty = true;
    private bool _settingsDirty = true;
    private bool _viewportDirty = true;
    private bool _isBrightTheme;
    private Color? _albumMainColor;
    private byte[]? _lastProcessedCover;
    private int _coverExtractionSerial;
    private SingleSongBase? _lastSong;
    private bool _seekPending;
    private long _lastAppliedLyricWidthBits;
    private long _lastAppliedLyricHeightBits;
    private float _lastAppliedDpi;
    private float _lastAppliedFontSize;
    private bool _disposed;

    public LinuxDesktopWidgetSession(
        Socket socket,
        PlaybackStateService playbackState,
        IPlayer player,
        FFTProcessor fftProcessor,
        UISettings uiSettings,
        LyricSettings lyricSettings,
        PlaybackSettings playbackSettings,
        ILyricRenderSettingsService lyricRenderSettings,
        Action<LinuxDesktopWidgetSession> onClosed)
    {
        _socket = socket;
        _playbackState = playbackState;
        _player = player;
        _fftProcessor = fftProcessor;
        _uiSettings = uiSettings;
        _lyricSettings = lyricSettings;
        _playbackSettings = playbackSettings;
        _lyricRenderSettings = lyricRenderSettings;
        _onClosed = onClosed;

        _isolationLayer = new IsolationBackgroundLayer(_canvasState, _lyricSettings);
        _likeAppleLayer = new LikeAppleBackgroundLayer(_canvasState, _fftProcessor);
        _spectrumLayer = new SpectrumLayer(_canvasState, _player, _fftProcessor);
        _lyricsLayer = new LyricsLayer(_canvasState);

        _canvasHost.AddLayer(_isolationLayer);
        _canvasHost.AddLayer(_likeAppleLayer);
        _canvasHost.AddLayer(_spectrumLayer);
        _canvasHost.AddLayer(_lyricsLayer);

        _canvasState.LyricBox = _lyricBox;
        _canvasState.BoundlessMode = true;
        _canvasState.AlbumColorVectors = DefaultPaletteVectors;
        _isolationLayer.ApplyShaderProperties();

        _lyricBox.EnableRenderThreadUpdates();
        _lyricBox.SetRenderSettings(_lyricRenderSettings.Current);
        _lyricBox.OnBeforeRender += OnLyricBeforeRender;
        _lyricBox.OnChanged += Wake;

        _offscreenHost.TargetElapsedTime = TimeSpan.FromSeconds(1.0 / 60.0);
        _offscreenHost.CreateResources += (_, device) => _canvasHost.CreateResources(_offscreenHost, device);
        _offscreenHost.UpdateFrame += (_, timing) => _canvasHost.Update(_offscreenHost, timing);
        _offscreenHost.DrawFrame += (_, args) => _canvasHost.Draw(_offscreenHost, args.DrawingSession, args.Timing);

        SubscribeEvents();
        ApplyCurrentCoverIfPresent();
    }

    private Thread? _renderThread;

    public void Start()
    {
        _ = Task.Run(() => ReadConfigLoopAsync(_cts.Token));
        _renderThread = new Thread(RenderThreadMain)
        {
            Name = "HyPlayer.DesktopWidget.Render",
            IsBackground = true
        };
        _renderThread.Start();
    }

    private void SubscribeEvents()
    {
        _playbackState.PropertyChanged += OnPlaybackStateChanged;
        _uiSettings.PropertyChanged += OnSettingsChanged;
        _lyricSettings.PropertyChanged += OnSettingsChanged;
        _playbackSettings.PropertyChanged += OnSettingsChanged;
        _lyricRenderSettings.SettingsChanged += OnLyricRenderSettingsChanged;
    }

    private void UnsubscribeEvents()
    {
        _playbackState.PropertyChanged -= OnPlaybackStateChanged;
        _uiSettings.PropertyChanged -= OnSettingsChanged;
        _lyricSettings.PropertyChanged -= OnSettingsChanged;
        _playbackSettings.PropertyChanged -= OnSettingsChanged;
        _lyricRenderSettings.SettingsChanged -= OnLyricRenderSettingsChanged;
    }

    private void OnPlaybackStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlaybackStateService.IsPlaying):
                _canvasState.IsPlaying = _playbackState.IsPlaying;
                MarkDirty();
                break;
            case nameof(PlaybackStateService.IsTransitioning):
                _canvasState.IsTransitioning = _playbackState.IsTransitioning;
                MarkDirty();
                break;
            case nameof(PlaybackStateService.NowPlayingProviderItem):
                _canvasState.TrackChangeTimestamp = Stopwatch.GetTimestamp();
                _lyricsDirty = true;
                MarkDirty();
                break;
            case nameof(PlaybackStateService.LyricInfo):
            case nameof(PlaybackStateService.IsLyricPending):
                _lyricsDirty = true;
                MarkDirty();
                break;
            case nameof(PlaybackStateService.CoverBytes):
                ApplyCurrentCoverIfPresent();
                break;
        }
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        _settingsDirty = true;
        _viewportDirty = true;
        if (e.PropertyName is nameof(UISettings.ExpandedPlayerBackgroundType)
            or nameof(UISettings.LyricColor)
            or nameof(UISettings.ColorGeneratorType)
            or nameof(LyricSettings.ImpressionistLABSpace))
        {
            ApplyCurrentCoverIfPresent(force: true);
        }

        MarkDirty();
    }

    private void OnLyricRenderSettingsChanged(object? sender, LyricRenderSettingsChangedEventArgs e)
    {
        _lyricBox.SetRenderSettings(e.Settings);
        MarkDirty();
    }

    private void ApplyCurrentCoverIfPresent(bool force = false)
    {
        var cover = _playbackState.CoverBytes;
        if (!force && ReferenceEquals(cover, _lastProcessedCover))
            return;

        _lastProcessedCover = cover;
        var serial = Interlocked.Increment(ref _coverExtractionSerial);

        if (cover is null || cover.Length == 0)
        {
            lock (_stateGate)
            {
                _albumMainColor = null;
                _isBrightTheme = false;
                _canvasState.IsBrightTheme = false;
                _canvasState.AlbumColorVectors = DefaultPaletteVectors;
                _isolationLayer.SetBrightDim(false, 0f);
                _isolationLayer.ApplyShaderProperties();
                ApplyLyricColorsLocked();
            }

            MarkDirty();
            return;
        }

        if (ResolveWidgetBackgroundType() == BackgroundType.LikeApple)
            _likeAppleLayer.SetArtwork(cover);

        _ = Task.Run(() => ExtractCoverColorsAsync(cover, serial, _cts.Token));
    }

    private async Task ExtractCoverColorsAsync(byte[] coverBytes, int serial, CancellationToken ct)
    {
        try
        {
            var generatorType = _uiSettings.ColorGeneratorType;
            var useLab = _lyricSettings.ImpressionistLABSpace;
            var lyricColor = _uiSettings.LyricColor;

            Color mainColor;
            List<Vector3> palette;
            using (var ms1 = new MemoryStream(coverBytes, writable: false))
            {
                mainColor = await ColorHelper.ExtractThemeColorFromStream(ms1, generatorType).ConfigureAwait(false);
            }

            if (ct.IsCancellationRequested || serial != Volatile.Read(ref _coverExtractionSerial))
                return;

            using (var ms2 = new MemoryStream(coverBytes, writable: false))
            {
                palette = await ColorHelper.ExtractPaletteFromStream(ms2, generatorType, useLab).ConfigureAwait(false);
            }

            if (ct.IsCancellationRequested || serial != Volatile.Read(ref _coverExtractionSerial))
                return;

            var theme = mainColor;
            if (palette.Count > 0)
            {
                var avg = Vector3.Zero;
                foreach (var item in palette) avg += item;
                avg /= palette.Count;
                theme = Color.FromArgb(255, (byte)Math.Clamp(avg.X, 0, 255), (byte)Math.Clamp(avg.Y, 0, 255),
                    (byte)Math.Clamp(avg.Z, 0, 255));
            }

            var isBright = lyricColor is LyricColor.Auto or LyricColor.FollowCover
                ? !new Vector3(theme.R, theme.G, theme.B).RGBVectorLStarIsDark()
                : lyricColor == LyricColor.Black;
            var luminance = (0.2126 * theme.R + 0.7152 * theme.G + 0.0722 * theme.B) / 255.0;
            var backgroundType = ResolveWidgetBackgroundType();
            var dimBackground = isBright && lyricColor != LyricColor.Black && backgroundType != BackgroundType.LikeApple;
            var dimAmount = dimBackground
                ? (float)Math.Clamp((luminance - 0.35) / 0.65 * 0.45, 0.08, MaxBackgroundDim)
                : 0f;

            var vectors = palette.Count >= 4
                ? palette.Select(v => v / 255f).ToArray()
                : DefaultPaletteVectors;

            lock (_stateGate)
            {
                if (_disposed) return;
                _albumMainColor = mainColor;
                _isBrightTheme = isBright && !dimBackground;
                _canvasState.IsBrightTheme = _isBrightTheme;
                _canvasState.AlbumColorVectors = vectors;
                _isolationLayer.SetBrightDim(dimBackground, dimAmount);
                _isolationLayer.ApplyShaderProperties();
                _likeAppleLayer.SetLightTheme(isBright);
                if (backgroundType == BackgroundType.LikeApple)
                    _likeAppleLayer.SetArtwork(coverBytes);
                ApplyLyricColorsLocked();
            }

            MarkDirty();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"[DesktopWidget] Cover color extraction failed: {ex.Message}");
        }
    }

    private BackgroundType ResolveWidgetBackgroundType()
    {
        bool boundless;
        lock (_configGate)
            boundless = !_hasConfig || _config.BoundlessMode;

        var resolved = BoundlessLayout.ResolveBackground(_uiSettings.ExpandedPlayerBackgroundType, boundless);
        return resolved is BackgroundType.Isolation or BackgroundType.LikeApple
            ? resolved
            : BackgroundType.Isolation;
    }

    private void ApplyLyricColorsLocked()
    {
        Color accent;
        Color idle;
        if (_uiSettings.LyricColor != LyricColor.FollowCover || _albumMainColor is null)
        {
            if (_isBrightTheme)
            {
                accent = Color.FromArgb(255, 0, 0, 0);
                idle = Color.FromArgb(114, 0, 0, 0);
            }
            else
            {
                accent = Color.FromArgb(255, 255, 255, 255);
                idle = Color.FromArgb(88, 255, 255, 255);
            }
        }
        else
        {
            var baseColor = _albumMainColor.Value;
            if (_isBrightTheme)
            {
                accent = AdjustBrightness(baseColor, -0.3f);
                idle = Color.FromArgb(150, accent.R, accent.G, accent.B);
            }
            else
            {
                accent = AdjustBrightness(baseColor, 0.3f);
                var idleBase = AdjustBrightness(accent, -0.15f);
                idle = Color.FromArgb(150, idleBase.R, idleBase.G, idleBase.B);
            }
        }

        accent = _lyricSettings.PureLyricFocusingColor ?? accent;
        idle = _lyricSettings.PureLyricIdleColor ?? idle;
        _lyricBox.ChangeRenderColor(idle, accent);
    }

    private static Color AdjustBrightness(Color color, float percentage)
    {
        var delta = (int)(255 * percentage);
        return Color.FromArgb(
            color.A,
            (byte)Math.Clamp(color.R + delta, 0, 255),
            (byte)Math.Clamp(color.G + delta, 0, 255),
            (byte)Math.Clamp(color.B + delta, 0, 255));
    }

    private void SyncSettingsAndViewport(in WidgetConfigPacket config)
    {
        var backgroundType = ResolveWidgetBackgroundType();
        var showSpectrum = _playbackSettings.ShowSpectrum;
        _canvasState.BackgroundType = backgroundType;
        _canvasState.BoundlessMode = config.BoundlessMode;
        _canvasState.ShowSpectrum = showSpectrum;
        _canvasState.IsPlaying = _playbackState.IsPlaying;
        _canvasState.IsTransitioning = _playbackState.IsTransitioning;
        _canvasState.WindowMode = config.ShowLyrics ? ExpandedWindowMode.Both : ExpandedWindowMode.CoverOnly;

        if (showSpectrum || backgroundType == BackgroundType.LikeApple)
            _player.EnableFFTProcessing = true;

        if (_settingsDirty)
        {
            _settingsDirty = false;
            _lyricBox.Context.LyricWidthRatio = _lyricSettings.LyricRenderWidthRatio / 100f;
            _lyricBox.Context.LyricPaddingTopRatio = _lyricSettings.LyricPaddingTopRatio / 100f;
            _lyricBox.Context.Debug = false;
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
            _lyricBox.EnableTranslation = true;
            _lyricBox.EnableTransliteration = true;
            _lyricBox.ChangeAlignment(_uiSettings.LyricAlignment switch
            {
                LyricAlignment.Center => TextAlignment.Center,
                LyricAlignment.Right => TextAlignment.Right,
                _ => TextAlignment.Left
            });
            lock (_stateGate)
                ApplyLyricColorsLocked();
        }

        if (_lyricsDirty)
        {
            _lyricsDirty = false;
            LoadLyricsFromState();
        }

        var dpi = MathF.Max(48f, config.Dpi);
        var scale = dpi / 96f;
        var dipWidth = config.PixelWidth / scale;
        var dipHeight = config.PixelHeight / scale;
        var lyricOffsetX = Math.Clamp(config.LyricOffsetX, 0f, Math.Max(0f, dipWidth - 16f));
        var lyricWidth = config.LyricWidth > 0
            ? Math.Min(config.LyricWidth, Math.Max(16f, dipWidth - lyricOffsetX))
            : Math.Max(16f, dipWidth - lyricOffsetX - LyricRightPadding);
        var lyricHeight = Math.Max(32f, dipHeight - LyricVerticalMargin * 2f);

        // Scale typography proportionally for compact desktop widget sizes.
        var autoFontSize = Math.Clamp(MathF.Min(lyricWidth / 14f, lyricHeight / 9f), 15f, 34f);
        var fontSize = _uiSettings.LyricSize > 0
            ? Math.Clamp((float)_uiSettings.LyricSize, 14f, autoFontSize * 1.25f)
            : autoFontSize;

        _canvasState.RasterizationScale = scale;
        _canvasState.LyricRenderXOffset = lyricOffsetX;
        _canvasState.LyricRenderYOffset = LyricVerticalMargin;

        var widthBits = BitConverter.DoubleToInt64Bits(Math.Round(lyricWidth, 1));
        var heightBits = BitConverter.DoubleToInt64Bits(Math.Round(lyricHeight, 1));
        if (_viewportDirty ||
            widthBits != _lastAppliedLyricWidthBits ||
            heightBits != _lastAppliedLyricHeightBits ||
            MathF.Abs(dpi - _lastAppliedDpi) > 0.5f ||
            MathF.Abs(fontSize - _lastAppliedFontSize) > 0.1f)
        {
            _viewportDirty = false;
            _lastAppliedLyricWidthBits = widthBits;
            _lastAppliedLyricHeightBits = heightBits;
            _lastAppliedDpi = dpi;
            _lastAppliedFontSize = fontSize;

            _lyricBox.Context.LineSpacing = LyricLineSpacingRule.Resolve(_lyricSettings.LyricLineSpacing, fontSize);
            _lyricBox.Redesign(lyricWidth, lyricHeight, dpi);
            var secondarySize = MathF.Max(11f, fontSize * 0.62f);
            _lyricBox.ChangeRenderFontSize(
                fontSize,
                secondarySize,
                secondarySize,
                _lyricSettings.SublineLyricSize,
                _lyricSettings.SublineTranslationSize,
                _lyricSettings.SublineRomajiSize);
        }
    }

    private void LoadLyricsFromState()
    {
        var currentSong = _playbackState.NowPlayingProviderItem;
        var lyricInfo = _playbackState.LyricInfo;
        var duration = _playbackState.Duration > TimeSpan.Zero
            ? _playbackState.Duration.TotalMilliseconds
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

        if (!ReferenceEquals(currentSong, _lastSong))
        {
            _lastSong = currentSong;
            _seekPending = true;
            _lyricBox.ReflowTime(0);
        }
    }

    private void OnLyricBeforeRender(LyricRenderView view)
    {
        view.Context.IsPlaying = _playbackState.IsPlaying;
        if (!_player.TryGetPrimaryClock(out var clock, out var position, out var speed))
        {
            var fallbackMs = Math.Max(0, _playbackState.Position.TotalMilliseconds);
            if ((long)fallbackMs < view.Context.CurrentLyricTime)
            {
                view.Context.PreciseLyricTime = fallbackMs;
                _lyricBox.ReflowTime(0);
            }
            else
            {
                view.Context.PreciseLyricTime = fallbackMs;
            }
            return;
        }

        var seek = _seekPending;
        _seekPending = false;
        var precisePosition = Math.Max(0, _lyricClock.NextPrecise(
            clock,
            position.TotalMilliseconds,
            _player.GlobalPlaybackStatus == PlaybackStatus.Playing,
            speed,
            seek));
        if ((long)precisePosition < view.Context.CurrentLyricTime)
        {
            view.Context.PreciseLyricTime = precisePosition;
            _lyricBox.ReflowTime(0);
        }
        else
        {
            view.Context.PreciseLyricTime = precisePosition;
        }

        view.Context.IsSeek = seek;
    }

    private async Task ReadConfigLoopAsync(CancellationToken ct)
    {
        var packetSize = Marshal.SizeOf<WidgetConfigPacket>();
        var buffer = new byte[packetSize];
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var offset = 0;
                while (offset < packetSize)
                {
                    var read = await _socket.ReceiveAsync(buffer.AsMemory(offset, packetSize - offset),
                        SocketFlags.None, ct).ConfigureAwait(false);
                    if (read <= 0)
                        return;
                    offset += read;
                }

                var packet = MemoryMarshal.Read<WidgetConfigPacket>(buffer);
                if (!packet.IsValid)
                    return;

                var clampedW = Math.Clamp((int)packet.PixelWidth, 0, DesktopWidgetProtocol.MaxDimension);
                var clampedH = Math.Clamp((int)packet.PixelHeight, 0, DesktopWidgetProtocol.MaxDimension);
                packet.PixelWidth = (uint)clampedW;
                packet.PixelHeight = (uint)clampedH;

                lock (_configGate)
                {
                    _config = packet;
                    _hasConfig = true;
                }

                _viewportDirty = true;
                MarkDirty();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        finally
        {
            Dispose();
        }
    }

    private void RenderThreadMain()
    {
        var ct = _cts.Token;
        LinuxHeadlessEglContext? egl = null;
        try
        {
            egl = LinuxHeadlessEglContext.TryCreate();
            if (egl is null)
            {
                Console.Error.WriteLine("[DesktopWidget] Headless EGL GPU context unavailable; widget rendering disabled.");
                return;
            }

            _offscreenHost.AttachGrContext(egl.GrContext);
            _offscreenHost.TargetElapsedTime = TimeSpan.FromSeconds(1.0 / 60.0);

            const int targetFrameMs = 16;
            var frameWatch = new Stopwatch();

            while (!ct.IsCancellationRequested)
            {
                WidgetConfigPacket config;
                bool hasConfig;
                lock (_configGate)
                {
                    config = _config;
                    hasConfig = _hasConfig;
                }

                if (!hasConfig || !config.IsVisible || config.PixelWidth == 0 || config.PixelHeight == 0)
                {
                    _offscreenHost.ResetClock();
                    _wakeSignal.Wait(ct);
                    _wakeSignal.Reset();
                    continue;
                }

                if (!EnsureSharedBuffer((int)config.PixelWidth, (int)config.PixelHeight))
                    return;

                SyncSettingsAndViewport(in config);

                var shouldRender = _dirty || _canvasHost.NeedsFrames || _playbackState.IsPlaying;
                if (!shouldRender)
                {
                    _offscreenHost.ResetClock();
                    _wakeSignal.Wait(ct);
                    _wakeSignal.Reset();
                    continue;
                }

                _dirty = false;
                _wakeSignal.Reset();
                frameWatch.Restart();

                var shm = _sharedBuffer!;
                var slot = _nextSlot;
                _nextSlot = (slot + 1) % LinuxMemfdDoubleBuffer.SlotCount;

                var rendered = _offscreenHost.RenderIntoBuffer(
                    shm.GetSlotPointer(slot),
                    shm.PixelWidth,
                    shm.PixelHeight,
                    shm.Stride,
                    MathF.Max(48f, config.Dpi));

                if (rendered)
                {
                    var flags = 0u;
                    if (_canvasState.IsBrightTheme) flags |= DesktopWidgetProtocol.FrameFlagBrightTheme;
                    if (_playbackState.IsPlaying) flags |= DesktopWidgetProtocol.FrameFlagPlaying;

                    var readyPacket = new WidgetFrameReadyPacket
                    {
                        Magic = DesktopWidgetProtocol.Magic,
                        Type = DesktopWidgetProtocol.MessageFrameReady,
                        Generation = shm.Generation,
                        SlotIndex = (uint)slot,
                        Flags = flags,
                        Reserved = 0
                    };

                    if (!LinuxMemfdInterop.SendPacket(_socket, in readyPacket))
                        return;
                }

                var elapsedMs = (int)frameWatch.ElapsedMilliseconds;
                var delayMs = Math.Max(1, targetFrameMs - elapsedMs);
                if (_canvasHost.NeedsFrames || _playbackState.IsPlaying)
                {
                    if (!_dirty)
                        ct.WaitHandle.WaitOne(delayMs);
                }
                else if (!_dirty)
                {
                    _wakeSignal.Wait(ct);
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (SocketException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[DesktopWidget] Render thread exited with error: {ex}");
        }
        finally
        {
            CleanupRenderResources();
            egl?.Dispose();
            Dispose();
        }
    }

    private void CleanupRenderResources()
    {
        _lyricBox.OnBeforeRender -= OnLyricBeforeRender;
        _lyricBox.OnChanged -= Wake;
        _lyricBox.ReleaseResources();
        _isolationLayer.DisposeShader();
        _likeAppleLayer.Dispose();
        _offscreenHost.Dispose();
        _sharedBuffer?.Dispose();
        _sharedBuffer = null;
    }

    private bool EnsureSharedBuffer(int pixelWidth, int pixelHeight)
    {
        if (_sharedBuffer is not null &&
            _sharedBuffer.PixelWidth == pixelWidth &&
            _sharedBuffer.PixelHeight == pixelHeight)
        {
            return true;
        }

        _sharedBuffer?.Dispose();
        _sharedBuffer = null;
        _nextSlot = 0;

        var generation = ++_bufferGeneration;
        var next = LinuxMemfdDoubleBuffer.TryCreate(pixelWidth, pixelHeight, generation);
        if (next is null)
            return false;

        var packet = new WidgetBufferPacket
        {
            Magic = DesktopWidgetProtocol.Magic,
            Type = DesktopWidgetProtocol.MessageBufferAllocated,
            PixelWidth = (uint)next.PixelWidth,
            PixelHeight = (uint)next.PixelHeight,
            Stride = (uint)next.Stride,
            Generation = next.Generation
        };

        if (!LinuxMemfdInterop.SendPacketWithFd(_socket, in packet, next.Fd))
        {
            next.Dispose();
            return false;
        }

        _sharedBuffer = next;
        _dirty = true;
        return true;
    }

    private void MarkDirty()
    {
        _dirty = true;
        Wake();
    }

    private void Wake()
    {
        if (_disposed) return;
        try
        {
            _wakeSignal.Set();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        UnsubscribeEvents();
        try { _cts.Cancel(); } catch { }
        try { _socket.Dispose(); } catch { }
        try { _wakeSignal.Set(); } catch { }

        if (_renderThread is null)
            CleanupRenderResources();

        _onClosed(this);
    }
}
#endif
