#nullable enable
using System;
using System.Collections.Generic;
using System.Numerics;
using System.Threading.Tasks;
using Avalonia.Media;
using HyPlayer.Domain;
using HyPlayer.Domain.Lyrics;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Lyrics.Effects;
using HyPlayer.Features.Playback.Services;
using HyPlayer.LyricRenderer;
using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.Abstraction.Render;
using HyPlayer.LyricRenderer.RollingCalculators;
using HyPlayer.LyricRenderer.Skia;
using HyPlayer.Platform.Playback;
using HyPlayer.Shell.Playback;
using HyPlayer.Playback.Abstractions.Interfaces;
using HyPlayer.Playback.Abstractions.Models;
using LrcConverter = HyPlayer.Domain.Lyrics.LrcConverter;

namespace HyPlayer.Shell.ExpandedPlayer.ExpandedCanvas;

/// <summary>
/// UI-free canvas rendering scene shared by <see cref="ExpandedPlayer"/> and headless
/// offscreen hosts (such as the Linux desktop widget). Owns the 4 core layers,
/// <see cref="LyricRenderView"/>, <see cref="LyricClock"/>, lyric loading/configuration,
/// and thread-safe audio FFT feeding.
/// </summary>
public sealed class ExpandedCanvasScene : IDisposable
{
    public static readonly Vector3[] DefaultPaletteVectors =
    [
        new(0.11f, 0.14f, 0.24f),
        new(0.18f, 0.22f, 0.36f),
        new(0.08f, 0.11f, 0.19f),
        new(0.24f, 0.18f, 0.34f)
    ];

    private readonly PlaybackStateService _playbackState;
    private readonly IPlayer _player;
    private readonly FFTProcessor _fft;
    private readonly UISettings _uiSettings;
    private readonly LyricSettings _lyricSettings;
    private readonly LyricClock _lyricClock = new();
    private readonly Func<bool>? _shouldHoldLyricClock;
    private readonly bool _fallbackToStatePosition;

    private CoverColorSnapshot? _lastCoverColors;
    private (byte[]? Cover, ColorGeneratorType Generator, bool UseLab) _extractingCoverKey;
    private byte[]? _lastLikeAppleArtwork;
    private bool _seekPending;
    private bool _disposed;

    public ExpandedCanvasScene(
        PlaybackStateService playbackState,
        IPlayer player,
        FFTProcessor fft,
        UISettings uiSettings,
        LyricSettings lyricSettings,
        ILyricRenderSettingsService lyricRenderSettings,
        Func<bool>? shouldHoldLyricClock = null,
        bool fallbackToStatePosition = false)
    {
        _playbackState = playbackState;
        _player = player;
        _fft = fft;
        _uiSettings = uiSettings;
        _lyricSettings = lyricSettings;
        _shouldHoldLyricClock = shouldHoldLyricClock;
        _fallbackToStatePosition = fallbackToStatePosition;

        State = new ExpandedCanvasState();
        Host = new ExpandedCanvasHost();
        LyricBox = new LyricRenderView();

        IsolationLayer = new IsolationBackgroundLayer(State, _lyricSettings);
        LikeAppleLayer = new LikeAppleBackgroundLayer(State, _fft);
        SpectrumLayer = new SpectrumLayer(State, _player, _fft);
        LyricsLayer = new LyricsLayer(State);

        Host.AddLayer(IsolationLayer);
        Host.AddLayer(LikeAppleLayer);
        Host.AddLayer(SpectrumLayer);
        Host.AddLayer(LyricsLayer);

        State.LyricBox = LyricBox;
        LyricBox.EnableRenderThreadUpdates();
        LyricBox.SetRenderSettings(lyricRenderSettings.Current);
        LyricBox.OnBeforeRender += OnLyricBeforeRender;
    }

    public ExpandedCanvasState State { get; }
    public ExpandedCanvasHost Host { get; }
    public IsolationBackgroundLayer IsolationLayer { get; }
    public LikeAppleBackgroundLayer LikeAppleLayer { get; }
    public SpectrumLayer SpectrumLayer { get; }
    public LyricsLayer LyricsLayer { get; }
    public LyricRenderView LyricBox { get; }

    public bool NeedsFrames => Host.NeedsFrames;
    public CoverColorSnapshot? AppliedCoverColors => _lastCoverColors;

    public void AddLayer(IExpandedCanvasLayer layer) => Host.AddLayer(layer);

    public void MarkSeekPending() => _seekPending = true;

    public void ApplyLyricSettings(
        float? widthRatioOverride = null,
        bool? debugOverride = null,
        float? lineSpacingFontSize = null,
        bool applyAlignment = true)
    {
        LyricBox.Context.LyricWidthRatio = widthRatioOverride ?? _lyricSettings.LyricRenderWidthRatio / 100f;
        LyricBox.Context.LyricPaddingTopRatio = _lyricSettings.LyricPaddingTopRatio / 100f;
        LyricBox.Context.Debug = debugOverride ?? _lyricSettings.LyricRendererDebugMode;
        LyricBox.Context.Effects.CacheRenderTarget = _lyricSettings.LyricCacheRenderTarget;
        LyricBox.Context.LineRollingEaseCalculator = CreateRollingCalculator(_lyricSettings.LineRollingCalculator);
        LyricBox.Context.Effects.TransliterationScanning = _lyricSettings.LyricRenderTransliterationScanning;
        LyricBox.Context.Effects.SimpleLineScanning = _lyricSettings.LyricRenderSimpleLineScanning;
        LyricBox.Context.Effects.ScanStyle = _lyricSettings.LyricRenderScanStyle;
        LyricBox.Context.PreferTypography.Font = _lyricSettings.LyricFontFamily;

        if (lineSpacingFontSize is { } fontSize)
            LyricBox.Context.LineSpacing = LyricLineSpacingRule.Resolve(_lyricSettings.LyricLineSpacing, fontSize);

        if (applyAlignment)
            ApplyLyricAlignment();
    }

    public void ApplyLyricAlignment()
    {
        LyricBox.ChangeAlignment(_uiSettings.LyricAlignment switch
        {
            LyricAlignment.Center => TextAlignment.Center,
            LyricAlignment.Right => TextAlignment.Right,
            _ => TextAlignment.Left
        });
    }

    public void LoadLyricsFromState()
    {
        var duration = _playbackState.Duration > TimeSpan.Zero
            ? _playbackState.Duration.TotalMilliseconds
            : _player.PrimaryDuration.TotalMilliseconds;
        LoadLyrics(_playbackState.LyricInfo, duration);
    }

    public void LoadLyrics(HyLyricInfo lyricInfo, double durationMs)
    {
        if (lyricInfo.PureLyricInfo is not HyALRCLyricInfo alrcLyricInfo)
        {
            LyricBox.SetLyricLines(LrcConverter.Convert(
                Utils.ConvertToALRC(lyricInfo.Lyrics, durationMs),
                lyricInfo.LyricMetadata,
                lyricInfo.SongMetadata,
                _lyricSettings.OptimizeLyric,
                _lyricSettings.GetInterludeBarThresholdMs()));
        }
        else
        {
            LyricBox.SetLyricLines(LrcConverter.Convert(
                alrcLyricInfo.ALRC,
                alrcLyricInfo.LyricMetadata,
                alrcLyricInfo.SongMetadata,
                _lyricSettings.OptimizeLyric,
                _lyricSettings.GetInterludeBarThresholdMs()));
        }
    }

    public void SyncCoverPalette(
        byte[]? coverBytes,
        BackgroundType backgroundType,
        float maxBackgroundDim,
        byte darkIdleAlpha,
        Action onAsyncReady)
    {
        if (coverBytes is null || coverBytes.Length == 0)
        {
            _lastCoverColors = null;
            _extractingCoverKey = default;
            _lastLikeAppleArtwork = null;
            ApplyCoverVisuals(null, null, backgroundType, maxBackgroundDim, darkIdleAlpha);
            return;
        }

        var generator = _uiSettings.ColorGeneratorType;
        var useLab = _lyricSettings.ImpressionistLABSpace;
        if (_playbackState.CoverColors is { } shared &&
            shared.Matches(coverBytes, generator, useLab, needPalette: true))
        {
            _lastCoverColors = shared;
            _extractingCoverKey = default;
            ApplyCoverVisuals(shared, coverBytes, backgroundType, maxBackgroundDim, darkIdleAlpha);
            return;
        }

        ApplyCoverVisuals(_lastCoverColors, coverBytes, backgroundType, maxBackgroundDim, darkIdleAlpha);

        var key = (coverBytes, generator, useLab);
        if (ReferenceEquals(_extractingCoverKey.Cover, key.coverBytes) &&
            _extractingCoverKey.Generator == key.generator &&
            _extractingCoverKey.UseLab == key.useLab)
        {
            return;
        }

        _extractingCoverKey = key;
        _ = ExtractAndPublishCoverColorsAsync(coverBytes, generator, useLab, onAsyncReady);
    }

    private async Task ExtractAndPublishCoverColorsAsync(
        byte[] coverBytes,
        ColorGeneratorType generator,
        bool useLab,
        Action onAsyncReady)
    {
        var colors = await CoverColorAnalyzer.ExtractAsync(coverBytes, generator, useLab, needPalette: true)
            .ConfigureAwait(false);
        if (_disposed || colors is null)
            return;

        if (ReferenceEquals(coverBytes, _playbackState.CoverBytes))
            _playbackState.CoverColors = colors;

        onAsyncReady();
    }

    private void ApplyCoverVisuals(
        CoverColorSnapshot? colors,
        byte[]? coverBytes,
        BackgroundType backgroundType,
        float maxBackgroundDim,
        byte darkIdleAlpha)
    {
        byte[]? artwork = null;
        if (backgroundType == BackgroundType.LikeApple &&
            coverBytes is { Length: > 0 } &&
            !ReferenceEquals(coverBytes, _lastLikeAppleArtwork))
        {
            _lastLikeAppleArtwork = coverBytes;
            artwork = coverBytes;
        }

        if (colors is null)
        {
            State.IsBrightTheme = false;
            ApplyLayerPalette(DefaultPaletteVectors, dimBackground: false, dimAmount: 0f,
                isBrightForLikeApple: false, likeAppleArtworkBytes: artwork);
            var fallback = ExpandedPlayerThemeFactory.ResolveColors(
                _uiSettings, _lyricSettings, albumMainColor: null, isBright: false,
                effectiveBackgroundType: backgroundType, darkIdleAlpha: darkIdleAlpha);
            ApplyLyricColors(fallback.IdleColor, fallback.AccentColor);
            return;
        }

        var eval = CoverColorAnalyzer.EvaluateTheme(colors, _uiSettings.LyricColor, backgroundType, maxBackgroundDim);
        State.IsBrightTheme = eval.EffectiveBrightTheme;
        var vectors = colors.NormalizedPaletteVectors.Length >= 4
            ? colors.NormalizedPaletteVectors
            : DefaultPaletteVectors;
        ApplyLayerPalette(vectors, eval.DimBackground, eval.DimAmount, eval.IsBright, artwork);

        var theme = ExpandedPlayerThemeFactory.ResolveColors(
            _uiSettings, _lyricSettings, colors.MainColor, eval.EffectiveBrightTheme,
            effectiveBackgroundType: backgroundType, darkIdleAlpha: darkIdleAlpha);
        ApplyLyricColors(theme.IdleColor, theme.AccentColor);
    }

    public void ApplyLayerPalette(
        IReadOnlyList<Vector3> paletteVectors,
        bool dimBackground,
        float dimAmount,
        bool isBrightForLikeApple,
        byte[]? likeAppleArtworkBytes = null)
    {
        State.AlbumColorVectors = paletteVectors;
        IsolationLayer.SetBrightDim(dimBackground, dimAmount);
        IsolationLayer.ApplyShaderProperties();
        LikeAppleLayer.SetLightTheme(isBrightForLikeApple);
        if (likeAppleArtworkBytes is { Length: > 0 })
            LikeAppleLayer.SetArtwork(likeAppleArtworkBytes);
    }

    public void ApplyLyricColors(Color idleColor, Color accentColor)
    {
        LyricBox.ChangeRenderColor(idleColor, accentColor);
    }

    public void UpdateFft(bool ensureEnabledWhenNeeded = false)
    {
        if (ensureEnabledWhenNeeded &&
            (State.ShowSpectrum || State.BackgroundType == BackgroundType.LikeApple) &&
            !_player.EnableFFTProcessing)
        {
            _player.EnableFFTProcessing = true;
        }

        _fft.TryUpdateFromPlayer(_player);
    }

    public void CreateResources(ISkiaCanvasHost sender, CanvasDevice device) => Host.CreateResources(sender, device);

    public void Update(ISkiaCanvasHost sender, CanvasTimingInformation timing) => Host.Update(sender, timing);

    public void Draw(ISkiaCanvasHost sender, CanvasDrawingSession session, CanvasTimingInformation timing) =>
        Host.Draw(sender, session, timing);

    public void ReleaseRenderResources()
    {
        State.LyricBox = null;
        LyricBox.ReleaseResources();
        IsolationLayer.DisposeShader();
        LikeAppleLayer.Dispose();
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        LyricBox.OnBeforeRender -= OnLyricBeforeRender;
    }

    private void OnLyricBeforeRender(LyricRenderView view)
    {
        view.Context.IsPlaying = _playbackState.IsPlaying;
        if (_shouldHoldLyricClock?.Invoke() == true)
            return;

        if (!_player.TryGetPrimaryClock(out var clock, out var position, out var speed) || clock is null)
        {
            if (!_fallbackToStatePosition)
                return;

            ApplyPreciseLyricTime(view, Math.Max(0, _playbackState.Position.TotalMilliseconds));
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
        ApplyPreciseLyricTime(view, precisePosition);
        view.Context.IsSeek = seek;
    }

    private void ApplyPreciseLyricTime(LyricRenderView view, double precisePosition)
    {
        if ((long)precisePosition < view.Context.CurrentLyricTime)
        {
            view.Context.PreciseLyricTime = precisePosition;
            LyricBox.ReflowTime(0);
        }
        else
        {
            view.Context.PreciseLyricTime = precisePosition;
        }
    }

    private static LineRollingCalculator CreateRollingCalculator(RollingCalculator calculator) => calculator switch
    {
        RollingCalculator.SinRollingCalculator => new SinRollingCalculator(),
        RollingCalculator.LyricifyRollingCalculator => new LyricifyRollingCalculator(),
        RollingCalculator.SyncRollingCalculator => new SyncRollingCalculator(),
        RollingCalculator.CircleEaseRollingCalculator => new CircleEaseRollingCalculator(),
        RollingCalculator.PerLineSpringRollingCalculator => new PerLineSpringRollingCalculator(),
        _ => new ElasticEaseRollingCalculator()
    };
}
