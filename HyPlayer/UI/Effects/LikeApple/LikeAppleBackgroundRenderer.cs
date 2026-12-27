#nullable enable
using System;
using System.Diagnostics;
using System.Numerics;
using HyPlayer.LyricRenderer.Skia;
using HyPlayer.Platform.Playback;
using SkiaSharp;

namespace HyPlayer.UI.Effects.LikeApple;

/// <summary>
/// SkiaSharp GPU recreation of Apple Music's TSLBackdrop lyric material.
/// Preserves the exact four-stage pipeline: three rotating artwork instances,
/// quarter-resolution Gaussian blur, animated subdivided pinch mesh,
/// and treated saturation/scrim/dither material.
/// </summary>
public sealed class LikeAppleBackgroundRenderer : IDisposable
{
    private const double ArtworkTransitionSeconds = 0.5;
    private const double LyricsModeTransitionSeconds = 0.25;
    private const int BlurSurfaceDownsample = 4;
    private const float GaussianKernelSigma = 42.5f;
    private const float LyricsBlurSigma = 42.5f;
    private const float OrdinaryBlurSigma = 80f;
    private const float IosBehindLyricsBlackScrimAlpha = 0.4f;
    private const float LightAppearanceBlackScrimAlpha = 1f / 3f;
    private const float PortraitTextureScale = 1f;
    private const float LandscapeTextureScale = 0.8f;

    private readonly Stopwatch _animationClock = new();
    private readonly CanvasDevice _canvasDevice;
    private readonly float _renderScale;
    private readonly float _blurScale;
    private readonly float _bassPulseScale;
    private readonly float _rotationScale;
    private volatile bool _lightTheme;
    private LikeApplePinchVertex[] _meshVertices;
    private ushort[] _meshIndices;
    private readonly LikeAppleSpectrumAnalysis _spectrumAnalysis;

    private bool _isVerticalLayout = true;
    private CanvasRenderTarget? _outputTarget;
    private bool _presentationVisible = true;
    private bool _isBehindLyrics;
    private bool _lyricsModeTransitioning;
    private float _lyricsModeMix;
    private float _lyricsModeMixFrom;
    private float _lyricsModeMixTo;
    private double _lyricsModeTransitionStartTime;
    private bool _disposed;
    private double _transitionStartTime;
    private bool _transitioning;

    private CanvasBitmap? _currentArtwork;
    private CanvasBitmap? _previousArtwork;

    private readonly LikeAppleRenderPipeline _pipeline;

    private SKSurface? _rotationSurface;
    private SKSurface? _lyricsBlurSurface;
    private SKSurface? _ordinaryBlurSurface;
    private int _backdropWidth;
    private int _backdropHeight;
    private int _outputWidth;
    private int _outputHeight;

    public LikeAppleBackgroundRenderer(
        CanvasDevice canvasDevice,
        FFTProcessor fftProcessor,
        bool lightTheme = false,
        float renderScale = 0.5f,
        float blurScale = 1f,
        float bassPulseScale = 1f,
        float rotationScale = 1f)
    {
        ArgumentNullException.ThrowIfNull(canvasDevice);
        ArgumentNullException.ThrowIfNull(fftProcessor);
        _canvasDevice = canvasDevice;
        _spectrumAnalysis = new LikeAppleSpectrumAnalysis(fftProcessor);
        PresetIndex = LikeAppleMesh.SelectPreset();
        LandscapePresetIndex = LikeAppleMesh.SelectLandscapePreset();
        (_meshVertices, _meshIndices) = LikeAppleMesh.Create(PresetIndex, _isVerticalLayout);

        _renderScale = float.IsFinite(renderScale) && renderScale > 0
            ? Math.Clamp(renderScale, 0.125f, 1f)
            : 1f;
        _blurScale = GetSettingScale(blurScale);
        _bassPulseScale = GetSettingScale(bassPulseScale);
        _rotationScale = GetSettingScale(rotationScale);
        _lightTheme = lightTheme;
        _pipeline = new LikeAppleRenderPipeline(_meshVertices, _meshIndices);
        _animationClock.Start();
    }

    public int PresetIndex { get; }
    public int LandscapePresetIndex { get; }

    public void SetArtwork(CanvasBitmap artwork)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        ArgumentNullException.ThrowIfNull(artwork);

        using (_canvasDevice.Lock())
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _previousArtwork?.Dispose();
            _previousArtwork = _currentArtwork;
            _currentArtwork = artwork;
            _transitioning = _previousArtwork != null;
            _transitionStartTime = _animationClock.Elapsed.TotalSeconds;
        }
    }

    public void SetVerticalLayout(bool isVertical, bool animate = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using (_canvasDevice.Lock())
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            SetVerticalLayoutCore(isVertical);
        }
    }

    private void SetVerticalLayoutCore(bool isVertical)
    {
        if (_isVerticalLayout == isVertical) return;
        _isVerticalLayout = isVertical;
        (_meshVertices, _meshIndices) = LikeAppleMesh.Create(
            _isVerticalLayout ? PresetIndex : LandscapePresetIndex,
            _isVerticalLayout);
        _pipeline.UpdatePinchMesh(_meshVertices, _meshIndices);
    }

    public void SetPresentationVisible(bool visible)
    {
        if (_presentationVisible == visible) return;
        _presentationVisible = visible;
        if (visible) _animationClock.Start();
        else _animationClock.Stop();
    }

    public void SetLightTheme(bool lightTheme) => _lightTheme = lightTheme;

    public void SetIsBehindLyrics(bool isBehindLyrics, bool animate = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using (_canvasDevice.Lock())
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_isBehindLyrics == isBehindLyrics) return;

            var time = _animationClock.Elapsed.TotalSeconds;
            var currentMix = GetLyricsModeMix(time);
            var targetMix = isBehindLyrics ? 1f : 0f;
            _isBehindLyrics = isBehindLyrics;

            if (!animate || !_animationClock.IsRunning)
            {
                _lyricsModeMix = targetMix;
                _lyricsModeMixFrom = targetMix;
                _lyricsModeMixTo = targetMix;
                _lyricsModeTransitioning = false;
            }
            else
            {
                _lyricsModeMix = currentMix;
                _lyricsModeMixFrom = currentMix;
                _lyricsModeMixTo = targetMix;
                _lyricsModeTransitionStartTime = time;
                _lyricsModeTransitioning = Math.Abs(targetMix - currentMix) > 0.0001f;
            }
        }
    }

    public CanvasRenderTarget? Render(int pixelWidth, int pixelHeight, bool isPlaying = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (pixelWidth <= 0 || pixelHeight <= 0) return null;

        using (_canvasDevice.Lock())
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_currentArtwork?.Image is null || !_presentationVisible)
                return null;

            SetVerticalLayoutCore(pixelHeight >= pixelWidth);
            EnsureSurfaceSize(pixelWidth, pixelHeight, 96f);
            RenderFrame(isPlaying);
            return _outputTarget;
        }
    }

    private void RenderFrame(bool isPlaying)
    {
        if (_rotationSurface is null || _lyricsBlurSurface is null || _ordinaryBlurSurface is null || _outputTarget?.Surface is null)
            return;

        var time = _animationClock.Elapsed.TotalSeconds;
        var transitionMix = GetTransitionMix(time);
        var lyricsModeMix = GetLyricsModeMix(time);
        var viewAspectRatio = _outputWidth / (float)Math.Max(1, _outputHeight);
        var viewScale = viewAspectRatio >= 1f
            ? new Vector2(1f, viewAspectRatio)
            : new Vector2(1f / viewAspectRatio, 1f);
        var pinchTextureScale = _isVerticalLayout ? PortraitTextureScale : LandscapeTextureScale;
        var pinchTextureOffset = (1f - pinchTextureScale) * 0.5f;
        var lyricsImageScales = _spectrumAnalysis.GetImageScales(isPlaying, _bassPulseScale);
        var pinchTextureTransform = new Vector4(
            pinchTextureScale, pinchTextureScale,
            pinchTextureOffset, pinchTextureOffset);

        var currentBlurSigma = Lerp(OrdinaryBlurSigma, LyricsBlurSigma, lyricsModeMix);
        var constants = new LikeAppleFrameConstants
        {
            Time = (float)time,
            TextureTransitionMix = transitionMix,
            ViewScale = viewScale,
            BlackScrimAlpha = _lightTheme ? LightAppearanceBlackScrimAlpha : IosBehindLyricsBlackScrimAlpha,
            OutputDitherStrength = 1f,
            BlurScale = GetBlurScale(currentBlurSigma, _blurScale),
            ImageScales = Vector4.One,
            PinchTextureTransform = pinchTextureTransform,
            LyricsModeMix = lyricsModeMix,
            RotationScale = _rotationScale
        };

        var currentImg = _currentArtwork!.Image!;
        var previousImg = _previousArtwork?.Image;

        var needsOrdinary = lyricsModeMix < 0.9999f;
        var needsLyrics = lyricsModeMix > 0.0001f;

        SKSurface lyricsBackdrop;
        SKSurface ordinaryBackdrop;

        if (needsOrdinary && needsLyrics)
        {
            constants.ImageScales = Vector4.One;
            _pipeline.RenderBackdrop(currentImg, previousImg, in constants, _rotationSurface, _ordinaryBlurSurface);
            ordinaryBackdrop = _ordinaryBlurSurface;

            constants.ImageScales = lyricsImageScales;
            _pipeline.RenderBackdrop(currentImg, previousImg, in constants, _rotationSurface, _lyricsBlurSurface);
            lyricsBackdrop = _lyricsBlurSurface;
        }
        else
        {
            constants.ImageScales = needsLyrics ? lyricsImageScales : Vector4.One;
            _pipeline.RenderBackdrop(currentImg, previousImg, in constants, _rotationSurface, _lyricsBlurSurface);
            lyricsBackdrop = _lyricsBlurSurface;
            ordinaryBackdrop = _lyricsBlurSurface;
        }

        _outputTarget.RenderPixels(_ =>
        {
            _pipeline.RenderComposite(
                lyricsBackdrop,
                ordinaryBackdrop,
                _outputTarget.Surface!,
                _outputWidth,
                _outputHeight,
                in constants);
        });
    }

    private static float GetSettingScale(float value) =>
        float.IsFinite(value) ? Math.Clamp(value, 0f, 10f) : 1f;

    private Vector2 GetBlurScale(float sigma, float settingScale)
    {
        var targetOutputSigma = sigma * BlurSurfaceDownsample * settingScale * _renderScale;
        return new Vector2(
            targetOutputSigma * _backdropWidth / (Math.Max(1, _outputWidth) * GaussianKernelSigma),
            targetOutputSigma * _backdropHeight / (Math.Max(1, _outputHeight) * GaussianKernelSigma));
    }

    private float GetLyricsModeMix(double time)
    {
        if (!_lyricsModeTransitioning) return _lyricsModeMix;

        var progress = (float)((time - _lyricsModeTransitionStartTime) / LyricsModeTransitionSeconds);
        if (progress >= 1f)
        {
            _lyricsModeTransitioning = false;
            _lyricsModeMix = _lyricsModeMixTo;
            return _lyricsModeMix;
        }

        var eased = EvaluateUIKitEaseInOut(Math.Clamp(progress, 0f, 1f));
        _lyricsModeMix = Lerp(_lyricsModeMixFrom, _lyricsModeMixTo, eased);
        return _lyricsModeMix;
    }

    private static float EvaluateUIKitEaseInOut(float progress)
    {
        if (progress <= 0f || progress >= 1f) return progress;
        var lower = 0f;
        var upper = 1f;
        var parameter = progress;
        for (var i = 0; i < 12; i++)
        {
            parameter = (lower + upper) * 0.5f;
            var inverse = 1f - parameter;
            var x = 3f * inverse * inverse * parameter * 0.42f +
                    3f * inverse * parameter * parameter * 0.58f +
                    parameter * parameter * parameter;
            if (x < progress) lower = parameter;
            else upper = parameter;
        }
        return parameter * parameter * (3f - 2f * parameter);
    }

    private static float Lerp(float from, float to, float amount) => from + (to - from) * amount;

    private float GetTransitionMix(double time)
    {
        if (!_transitioning || _previousArtwork is null) return 1f;
        var progress = (float)((time - _transitionStartTime) / ArtworkTransitionSeconds);
        if (progress < 1f) return Math.Clamp(progress, 0f, 1f);

        _transitioning = false;
        _previousArtwork.Dispose();
        _previousArtwork = null;
        return 1f;
    }

    private void EnsureSurfaceSize(float width, float height, float dpi)
    {
        var pixelWidth = Math.Max(1, (int)Math.Round(width * dpi / 96f * _renderScale, MidpointRounding.AwayFromZero));
        var pixelHeight = Math.Max(1, (int)Math.Round(height * dpi / 96f * _renderScale, MidpointRounding.AwayFromZero));

        if (_outputTarget is not null && _outputWidth == pixelWidth && _outputHeight == pixelHeight)
            return;

        CreateRenderSurfaces(pixelWidth, pixelHeight, dpi);
    }

    private void CreateRenderSurfaces(int width, int height, float dpi)
    {
        var maximumKernelScale = Math.Max(LyricsBlurSigma, OrdinaryBlurSigma) / GaussianKernelSigma * _blurScale;
        var backdropDownsample = BlurSurfaceDownsample * Math.Max(1f, maximumKernelScale);
        var backdropWidth = Math.Max(8, (int)Math.Floor(width / backdropDownsample));
        var backdropHeight = Math.Max(8, (int)Math.Floor(height / backdropDownsample));

        var backdropInfo = new SKImageInfo(backdropWidth, backdropHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        SKSurface CreateSurf(SKImageInfo info) =>
            _canvasDevice.GrContext is { } gr
                ? SKSurface.Create(gr, true, info) ?? SKSurface.Create(info)
                : SKSurface.Create(info);

        var newRotation = CreateSurf(backdropInfo);
        var newLyricsBlur = CreateSurf(backdropInfo);
        var newOrdinaryBlur = CreateSurf(backdropInfo);

        var effectiveDpi = dpi * _renderScale;
        var widthInDips = width * 96f / effectiveDpi;
        var heightInDips = height * 96f / effectiveDpi;
        var newOutputTarget = new CanvasRenderTarget(_canvasDevice, widthInDips, heightInDips, effectiveDpi);

        _rotationSurface?.Dispose();
        _lyricsBlurSurface?.Dispose();
        _ordinaryBlurSurface?.Dispose();
        _outputTarget?.Dispose();

        _rotationSurface = newRotation;
        _lyricsBlurSurface = newLyricsBlur;
        _ordinaryBlurSurface = newOrdinaryBlur;
        _outputTarget = newOutputTarget;
        _backdropWidth = backdropWidth;
        _backdropHeight = backdropHeight;
        _outputWidth = width;
        _outputHeight = height;
    }

    public void Dispose()
    {
        if (_disposed) return;
        using (_canvasDevice.Lock())
        {
            if (_disposed) return;
            _disposed = true;
            _animationClock.Stop();
            _currentArtwork?.Dispose();
            _currentArtwork = null;
            _previousArtwork?.Dispose();
            _previousArtwork = null;
            _outputTarget?.Dispose();
            _outputTarget = null;
            _ordinaryBlurSurface?.Dispose();
            _ordinaryBlurSurface = null;
            _lyricsBlurSurface?.Dispose();
            _lyricsBlurSurface = null;
            _rotationSurface?.Dispose();
            _rotationSurface = null;
            _pipeline.Dispose();
        }
        _spectrumAnalysis.Stop();
    }
}
