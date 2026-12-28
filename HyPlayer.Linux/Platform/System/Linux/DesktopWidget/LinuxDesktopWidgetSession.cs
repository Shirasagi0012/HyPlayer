#if HYPLAYER_LINUX
#nullable enable
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using HyPlayer.Domain;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Lyrics.Effects;
using HyPlayer.Features.Playback.Services;
using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.Skia;
using HyPlayer.Platform.Playback;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.Shell.ExpandedPlayer;
using HyPlayer.Shell.ExpandedPlayer.ExpandedCanvas;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;

namespace HyPlayer.Platform.SystemServices.Linux.DesktopWidget;

/// <summary>
/// On-demand headless SkiaSharp render session bound to one connected desktop widget client.
/// Reuses <see cref="ExpandedCanvasScene"/> and renders strictly when the client sends a
/// <see cref="WidgetFrameRequestPacket"/>.
/// </summary>
internal sealed class LinuxDesktopWidgetSession : IDisposable
{
    private const float MaxBackgroundDim = 0.45f;
    private const byte DarkIdleLyricAlpha = 88;
    private const float LyricVerticalMargin = 16f;
    private const float LyricRightPadding = 20f;
    private const float WidgetLyricWidthRatio = 0.95f;

    private readonly Socket _socket;
    private readonly PlaybackStateService _playbackState;
    private readonly UISettings _uiSettings;
    private readonly LyricSettings _lyricSettings;
    private readonly PlaybackSettings _playbackSettings;
    private readonly ILyricRenderSettingsService _lyricRenderSettings;
    private readonly Action<LinuxDesktopWidgetSession> _onClosed;

    private readonly OffscreenSkiaCanvasHost _offscreenHost = new();
    private readonly ExpandedCanvasScene _scene;
    private readonly Lock _sendGate = new();
    private readonly Action _onCoverReady;

    private LinuxMemfdBuffer? _sharedBuffer;
    private Thread? _renderThread;
    private uint _bufferGeneration;

    private volatile bool _lyricsDirty = true;
    private volatile bool _settingsDirty = true;
    private volatile bool _coverDirty = true;
    private volatile bool _viewportDirty = true;
    private int _invalidateSent;
    private int _disposed;

    private SingleSongBase? _lastSong;
    private BackgroundType _lastBackgroundType = BackgroundType.Isolation;
    private (double Width, double Height, float Dpi, float Font, float Translation, float Transliteration) _lastViewport;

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
        _socket.SendTimeout = 1000;
        _playbackState = playbackState;
        _uiSettings = uiSettings;
        _lyricSettings = lyricSettings;
        _playbackSettings = playbackSettings;
        _lyricRenderSettings = lyricRenderSettings;
        _onClosed = onClosed;
        _onCoverReady = () =>
        {
            _coverDirty = true;
            NotifyStateChanged();
        };

        _scene = new ExpandedCanvasScene(
            playbackState,
            player,
            fftProcessor,
            uiSettings,
            lyricSettings,
            lyricRenderSettings,
            fallbackToStatePosition: true);
        _scene.State.BoundlessMode = true;
        _scene.State.AlbumColorVectors = ExpandedCanvasScene.DefaultPaletteVectors;
        _scene.IsolationLayer.ApplyShaderProperties();
        _scene.LyricBox.OnChanged += NotifyStateChanged;

        _offscreenHost.TargetElapsedTime = TimeSpan.FromSeconds(1.0 / 60.0);
        _offscreenHost.CreateResources += (_, device) => _scene.CreateResources(_offscreenHost, device);
        _offscreenHost.UpdateFrame += (_, timing) =>
        {
            _scene.UpdateFft(ensureEnabledWhenNeeded: true);
            _scene.Update(_offscreenHost, timing);
        };
        _offscreenHost.DrawFrame += (_, args) => _scene.Draw(_offscreenHost, args.DrawingSession, args.Timing);

        _playbackState.PropertyChanged += OnPlaybackStateChanged;
        _uiSettings.PropertyChanged += OnSettingsChanged;
        _lyricSettings.PropertyChanged += OnSettingsChanged;
        _playbackSettings.PropertyChanged += OnSettingsChanged;
        _lyricRenderSettings.SettingsChanged += OnLyricRenderSettingsChanged;
    }

    public void Start()
    {
        _renderThread = new Thread(RenderThreadMain)
        {
            Name = "HyPlayer.DesktopWidget.Render",
            IsBackground = true
        };
        _renderThread.Start();
    }

    private void OnPlaybackStateChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlaybackStateService.IsPlaying):
            case nameof(PlaybackStateService.IsTransitioning):
                NotifyStateChanged();
                break;
            case nameof(PlaybackStateService.NowPlayingProviderItem):
                _scene.State.TrackChangeTimestamp = Stopwatch.GetTimestamp();
                _lyricsDirty = true;
                NotifyStateChanged();
                break;
            case nameof(PlaybackStateService.LyricInfo):
            case nameof(PlaybackStateService.IsLyricPending):
                _lyricsDirty = true;
                NotifyStateChanged();
                break;
            case nameof(PlaybackStateService.CoverBytes):
                _coverDirty = true;
                NotifyStateChanged();
                break;
            case nameof(PlaybackStateService.CoverColors):
                if (!ReferenceEquals(_playbackState.CoverColors, _scene.AppliedCoverColors))
                {
                    _coverDirty = true;
                    NotifyStateChanged();
                }
                break;
        }
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        _settingsDirty = true;
        if (e.PropertyName is nameof(UISettings.ExpandedPlayerBackgroundType)
            or nameof(UISettings.LyricColor)
            or nameof(UISettings.ColorGeneratorType)
            or nameof(LyricSettings.ImpressionistLABSpace)
            or nameof(LyricSettings.PureLyricFocusingColor)
            or nameof(LyricSettings.PureLyricIdleColor))
        {
            _coverDirty = true;
        }

        if (e.PropertyName is nameof(LyricSettings.OptimizeLyric) or nameof(LyricSettings.InterludeBarSeconds))
            _lyricsDirty = true;
        if (e.PropertyName == nameof(LyricSettings.LyricLineSpacing))
            _viewportDirty = true;

        NotifyStateChanged();
    }

    private void OnLyricRenderSettingsChanged(object? sender, LyricRenderSettingsChangedEventArgs e)
    {
        _scene.LyricBox.SetRenderSettings(e.Settings);
        NotifyStateChanged();
    }

    private void RenderThreadMain()
    {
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
            var requestBuf = new byte[Unsafe.SizeOf<WidgetFrameRequestPacket>()];

            while (TryReadRequest(requestBuf, out var request))
            {
                // Clear before reading state so any change arriving during render re-invalidates the client.
                Volatile.Write(ref _invalidateSent, 0);

                var pixelWidth = Math.Clamp((int)request.PixelWidth, 0, DesktopWidgetProtocol.MaxDimension);
                var pixelHeight = Math.Clamp((int)request.PixelHeight, 0, DesktopWidgetProtocol.MaxDimension);
                if (pixelWidth == 0 || pixelHeight == 0 || !EnsureSharedBuffer(pixelWidth, pixelHeight))
                    return;

                SyncSceneForRequest(in request, pixelWidth, pixelHeight);

                var shm = _sharedBuffer!;
                var dpi = MathF.Max(48f, float.IsFinite(request.Dpi) ? request.Dpi : 96f);
                if (!_offscreenHost.RenderIntoBuffer(shm.Address, shm.PixelWidth, shm.PixelHeight, shm.Stride, dpi))
                    return;

                var flags = 0u;
                if (_scene.State.IsBrightTheme) flags |= DesktopWidgetProtocol.FrameFlagBrightTheme;
                if (_playbackState.IsPlaying) flags |= DesktopWidgetProtocol.FrameFlagPlaying;
                if (_playbackState.IsPlaying || _scene.NeedsFrames || _lyricsDirty || _settingsDirty || _coverDirty)
                    flags |= DesktopWidgetProtocol.FrameFlagNeedsMoreFrames;

                var ready = new WidgetFrameReadyPacket
                {
                    Magic = DesktopWidgetProtocol.Magic,
                    Type = DesktopWidgetProtocol.MessageFrameReady,
                    Generation = shm.Generation,
                    Flags = flags
                };
                if (!SendLocked(in ready))
                    return;
            }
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

    private void SyncSceneForRequest(in WidgetFrameRequestPacket request, int pixelWidth, int pixelHeight)
    {
        var resolved = BoundlessLayout.ResolveBackground(_uiSettings.ExpandedPlayerBackgroundType, request.BoundlessMode);
        var backgroundType = resolved is BackgroundType.Isolation or BackgroundType.LikeApple
            ? resolved
            : BackgroundType.Isolation;
        if (backgroundType != _lastBackgroundType)
        {
            _lastBackgroundType = backgroundType;
            _coverDirty = true;
        }

        _scene.State.BackgroundType = backgroundType;
        _scene.State.BoundlessMode = request.BoundlessMode;
        _scene.State.ShowSpectrum = _playbackSettings.ShowSpectrum;
        _scene.State.IsPlaying = _playbackState.IsPlaying;
        _scene.State.IsTransitioning = _playbackState.IsTransitioning;
        _scene.State.WindowMode = request.ShowLyrics ? ExpandedWindowMode.Both : ExpandedWindowMode.CoverOnly;

        if (_settingsDirty)
        {
            _settingsDirty = false;
            _scene.ApplyLyricSettings(widthRatioOverride: WidgetLyricWidthRatio, debugOverride: false);
        }

        if (_scene.LyricBox.EnableTranslation != request.ShowTranslation)
            _scene.LyricBox.EnableTranslation = request.ShowTranslation;
        if (_scene.LyricBox.EnableTransliteration != request.ShowTransliteration)
            _scene.LyricBox.EnableTransliteration = request.ShowTransliteration;

        if (_lyricsDirty)
        {
            _lyricsDirty = false;
            _scene.LoadLyricsFromState();
            var currentSong = _playbackState.NowPlayingProviderItem;
            if (!ReferenceEquals(currentSong, _lastSong))
            {
                _lastSong = currentSong;
                _scene.MarkSeekPending();
                _scene.LyricBox.ReflowTime(0);
            }
        }

        if (_coverDirty)
        {
            _coverDirty = false;
            _scene.SyncCoverPalette(
                _playbackState.CoverBytes,
                backgroundType,
                MaxBackgroundDim,
                DarkIdleLyricAlpha,
                _onCoverReady);
        }

        SyncViewportAndTypography(in request, pixelWidth, pixelHeight);
    }

    private void SyncViewportAndTypography(in WidgetFrameRequestPacket request, int pixelWidth, int pixelHeight)
    {
        var dpi = MathF.Max(48f, float.IsFinite(request.Dpi) ? request.Dpi : 96f);
        var scale = dpi / 96f;
        var dipWidth = pixelWidth / scale;
        var dipHeight = pixelHeight / scale;
        var lyricOffsetX = Math.Clamp(float.IsFinite(request.LyricOffsetX) ? request.LyricOffsetX : 0f, 0f, Math.Max(0f, dipWidth - 16f));
        var lyricWidth = float.IsFinite(request.LyricWidth) && request.LyricWidth > 0f
            ? Math.Min(request.LyricWidth, Math.Max(16f, dipWidth - lyricOffsetX))
            : Math.Max(16f, dipWidth - lyricOffsetX - LyricRightPadding);
        var lyricHeight = Math.Max(32f, dipHeight - LyricVerticalMargin * 2f);

        var fontScale = ClampPositive(request.LyricFontScale, 0.5f, 2.0f, 1.0f);
        var autoFont = Math.Clamp(MathF.Min(lyricWidth / 18f, lyricHeight / 11f), 13f, 24f) * fontScale;
        var fontSize = ClampPositive(request.LyricFontSize, 10f, 48f, Math.Clamp(autoFont, 10f, 48f));
        var translationSize = ClampPositive(request.TranslationFontSize, 8f, 36f, MathF.Max(10f, fontSize * 0.54f));
        var transliterationSize = ClampPositive(request.TransliterationFontSize, 8f, 36f, MathF.Max(10f, fontSize * 0.54f));

        _scene.State.RasterizationScale = scale;
        _scene.State.LyricRenderXOffset = lyricOffsetX;
        _scene.State.LyricRenderYOffset = LyricVerticalMargin;

        var viewport = (Math.Round(lyricWidth, 1), Math.Round(lyricHeight, 1), MathF.Round(dpi, 1),
            MathF.Round(fontSize, 1), MathF.Round(translationSize, 1), MathF.Round(transliterationSize, 1));
        if (!_viewportDirty && viewport == _lastViewport)
            return;

        _viewportDirty = false;
        _lastViewport = viewport;
        _scene.LyricBox.Context.LineSpacing = LyricLineSpacingRule.Resolve(_lyricSettings.LyricLineSpacing, fontSize);
        _scene.LyricBox.Redesign(lyricWidth, lyricHeight, dpi);
        _scene.LyricBox.ChangeRenderFontSize(
            fontSize, translationSize, transliterationSize,
            MathF.Max(10f, fontSize * 0.6f),
            MathF.Max(8.5f, translationSize * 0.7f),
            MathF.Max(8.5f, transliterationSize * 0.7f));
    }

    private static float ClampPositive(float value, float min, float max, float fallback) =>
        float.IsFinite(value) && value > 0f ? Math.Clamp(value, min, max) : fallback;

    private bool TryReadRequest(byte[] buffer, out WidgetFrameRequestPacket packet)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = _socket.Receive(buffer, offset, buffer.Length - offset, SocketFlags.None);
            if (read <= 0)
            {
                packet = default;
                return false;
            }

            offset += read;
        }

        packet = MemoryMarshal.Read<WidgetFrameRequestPacket>(buffer);
        return packet.IsValid;
    }

    private bool EnsureSharedBuffer(int pixelWidth, int pixelHeight)
    {
        if (_sharedBuffer is { } current && current.PixelWidth == pixelWidth && current.PixelHeight == pixelHeight)
            return true;

        _sharedBuffer?.Dispose();
        _sharedBuffer = null;

        var next = LinuxMemfdBuffer.TryCreate(pixelWidth, pixelHeight, ++_bufferGeneration);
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

        bool sent;
        lock (_sendGate)
            sent = Volatile.Read(ref _disposed) == 0 && LinuxMemfdInterop.SendPacketWithFd(_socket, in packet, next.Fd);
        if (!sent)
        {
            next.Dispose();
            return false;
        }

        _sharedBuffer = next;
        return true;
    }

    private void NotifyStateChanged()
    {
        if (Volatile.Read(ref _disposed) != 0 || Interlocked.Exchange(ref _invalidateSent, 1) != 0)
            return;

        ThreadPool.QueueUserWorkItem(static state => ((LinuxDesktopWidgetSession)state!).SendInvalidateCore(), this);
    }

    private void SendInvalidateCore()
    {
        var packet = new WidgetInvalidatePacket
        {
            Magic = DesktopWidgetProtocol.Magic,
            Type = DesktopWidgetProtocol.MessageInvalidate
        };

        try
        {
            bool sent;
            lock (_sendGate)
            {
                if (Volatile.Read(ref _disposed) != 0 || Volatile.Read(ref _invalidateSent) == 0)
                    return;
                sent = LinuxMemfdInterop.SendPacket(_socket, in packet);
            }

            if (!sent)
                Dispose();
        }
        catch (SocketException)
        {
            Dispose();
        }
        catch (ObjectDisposedException)
        {
        }
    }

    private bool SendLocked<TPacket>(in TPacket packet) where TPacket : unmanaged
    {
        lock (_sendGate)
            return Volatile.Read(ref _disposed) == 0 && LinuxMemfdInterop.SendPacket(_socket, in packet);
    }

    private void CleanupRenderResources()
    {
        _scene.LyricBox.OnChanged -= NotifyStateChanged;
        _scene.ReleaseRenderResources();
        _scene.Dispose();
        _offscreenHost.Dispose();
        _sharedBuffer?.Dispose();
        _sharedBuffer = null;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
            return;

        _playbackState.PropertyChanged -= OnPlaybackStateChanged;
        _uiSettings.PropertyChanged -= OnSettingsChanged;
        _lyricSettings.PropertyChanged -= OnSettingsChanged;
        _playbackSettings.PropertyChanged -= OnSettingsChanged;
        _lyricRenderSettings.SettingsChanged -= OnLyricRenderSettingsChanged;

        try { _socket.Shutdown(SocketShutdown.Both); } catch { }
        try { _socket.Dispose(); } catch { }

        if (_renderThread is null)
            CleanupRenderResources();

        _onClosed(this);
    }
}
#endif
