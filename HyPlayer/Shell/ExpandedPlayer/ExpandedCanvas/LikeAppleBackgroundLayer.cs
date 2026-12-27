#nullable enable
using System;
using System.Diagnostics;
using System.Threading;
using Avalonia;
using HyPlayer.Domain;
using HyPlayer.LyricRenderer.Skia;
using HyPlayer.Platform.Playback;
using HyPlayer.UI.Effects.LikeApple;
using SkiaSharp;

namespace HyPlayer.Shell.ExpandedPlayer.ExpandedCanvas;

/// <summary>
/// SkiaSharp GPU implementation of the Apple Music-inspired expanded-player backdrop.
/// </summary>
public sealed class LikeAppleBackgroundLayer : IExpandedCanvasLayer, IDisposable
{
    private const int MaximumArtworkDimension = 300;
    private readonly FFTProcessor _fftProcessor;
    private readonly ExpandedCanvasState _state;
    private CanvasDevice? _device;
    private CanvasRenderTarget? _frame;
    private LikeAppleBackgroundRenderer? _renderer;
    private byte[]? _pendingArtworkBytes;
    private bool _isVisible;
    private readonly object _lifetimeGate = new();
    private bool _disposed;
    private int _renderWidth;
    private int _renderHeight;
    private int _pendingWidth;
    private int _pendingHeight;
    private long _pendingSizeTimestamp;
    private long _renderSizeTimestamp;

    private const long SurfaceQuietTicks = 150 * TimeSpan.TicksPerMillisecond;
    private const long SurfaceRepeatTicks = 300 * TimeSpan.TicksPerMillisecond;

    public LikeAppleBackgroundLayer(ExpandedCanvasState state, FFTProcessor fftProcessor)
    {
        _state = state;
        _fftProcessor = fftProcessor;
    }

    public string LayerName => "LikeAppleBackground";
    public int Order => 0;
    public bool NeedsFrames => _state.BackgroundType == BackgroundType.LikeApple;

    public void CreateResources(SkiaCanvasControl sender, CanvasDevice device)
    {
        lock (_lifetimeGate)
        {
            DisposeRendererCore();
            if (_disposed) return;
            _device = device;
            EnsureRendererLocked();
        }
    }

    private void EnsureRendererLocked()
    {
        if (_renderer is not null || _device is null || _disposed) return;
        if (_state.BackgroundType != BackgroundType.LikeApple) return;
        var renderer = new LikeAppleBackgroundRenderer(
            _device,
            _fftProcessor,
            lightTheme: _state.IsBrightTheme);
        renderer.SetIsBehindLyrics(true, animate: false);
        _renderer = renderer;
        _isVisible = false;
        if (_pendingArtworkBytes is { } pending)
        {
            ApplyArtworkBytesLocked(pending);
        }
    }

    public void Update(SkiaCanvasControl sender, CanvasTimingInformation timing)
    {
        LikeAppleBackgroundRenderer? renderer;
        lock (_lifetimeGate)
        {
            if (_disposed) return;
            if (_state.BackgroundType != BackgroundType.LikeApple)
            {
                if (_isVisible) _renderer?.SetPresentationVisible(false);
                _isVisible = false;
                _frame = null;
                return;
            }

            if (_renderer is null && _device is not null)
                EnsureRendererLocked();
            renderer = _renderer;
        }

        if (renderer is null)
        {
            _frame = null;
            return;
        }

        if (!_isVisible)
        {
            renderer.SetPresentationVisible(true);
            _isVisible = true;
        }

        var size = _state.Viewport(sender.CanvasSize);
        if (size.Width <= 0 || size.Height <= 0)
        {
            _frame = null;
            return;
        }

        var pixelWidth = sender.ConvertDipsToPixels((float)size.Width, CanvasDpiRounding.Round);
        var pixelHeight = sender.ConvertDipsToPixels((float)size.Height, CanvasDpiRounding.Round);
        var now = Stopwatch.GetTimestamp();
        if (pixelWidth != _pendingWidth || pixelHeight != _pendingHeight)
        {
            _pendingWidth = pixelWidth;
            _pendingHeight = pixelHeight;
            _pendingSizeTimestamp = now;
        }

        if ((pixelWidth != _renderWidth || pixelHeight != _renderHeight) &&
            (_renderWidth <= 0 || _renderHeight <= 0 ||
             Stopwatch.GetElapsedTime(_pendingSizeTimestamp, now).Ticks >= SurfaceQuietTicks ||
             Stopwatch.GetElapsedTime(_renderSizeTimestamp, now).Ticks >= SurfaceRepeatTicks))
        {
            _renderWidth = pixelWidth;
            _renderHeight = pixelHeight;
            _renderSizeTimestamp = now;
        }

        if (_renderWidth > 0 && _renderHeight > 0)
            _frame = renderer.Render(_renderWidth, _renderHeight, _state.IsPlaying);
    }

    public void Draw(SkiaCanvasControl sender, CanvasDrawingSession session, CanvasTimingInformation timing)
    {
        var frame = _frame;
        if (_state.BackgroundType != BackgroundType.LikeApple || frame is null) return;
        var canvas = sender.CanvasSize;
        var viewport = _state.Viewport(canvas);
        session.DrawImage(frame, new Rect(0, 0, viewport.Width, viewport.Height));
        var right = canvas.Width - viewport.Width;
        var bottom = canvas.Height - viewport.Height;
        if (right <= 0 && bottom <= 0) return;
        var source = frame.Size;
        var pixel = 96.0 / frame.Dpi;
        if (right > 0)
            session.DrawImage(frame, new Rect(viewport.Width, 0, right, viewport.Height),
                new Rect(source.Width - pixel, 0, pixel, source.Height));
        if (bottom > 0)
            session.DrawImage(frame, new Rect(0, viewport.Height, viewport.Width, bottom),
                new Rect(0, source.Height - pixel, source.Width, pixel));
        if (right > 0 && bottom > 0)
            session.DrawImage(frame, new Rect(viewport.Width, viewport.Height, right, bottom),
                new Rect(source.Width - pixel, source.Height - pixel, pixel, pixel));
    }

    public void SetArtwork(byte[] artworkBytes)
    {
        ArgumentNullException.ThrowIfNull(artworkBytes);
        lock (_lifetimeGate)
        {
            if (_disposed) return;
            _pendingArtworkBytes = artworkBytes;
            if (_renderer is null && _device is not null)
                EnsureRendererLocked();
            if (_renderer is not null && _device is not null)
                ApplyArtworkBytesLocked(artworkBytes);
        }
    }

    private void ApplyArtworkBytesLocked(byte[] artworkBytes)
    {
        if (_device is null || _renderer is null) return;
        try
        {
            using var decoded = SKBitmap.Decode(artworkBytes);
            if (decoded is null || decoded.Width <= 0 || decoded.Height <= 0) return;

            var longest = Math.Max(decoded.Width, decoded.Height);
            SKImage finalImage;
            if (longest > MaximumArtworkDimension)
            {
                var scale = (double)MaximumArtworkDimension / longest;
                var w = Math.Max(1, (int)Math.Round(decoded.Width * scale, MidpointRounding.AwayFromZero));
                var h = Math.Max(1, (int)Math.Round(decoded.Height * scale, MidpointRounding.AwayFromZero));
                using var resized = decoded.Resize(new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul),
                    new SKSamplingOptions(SKCubicResampler.Mitchell));
                finalImage = SKImage.FromBitmap(resized ?? decoded);
            }
            else
            {
                finalImage = SKImage.FromBitmap(decoded);
            }

            var bitmap = new CanvasBitmap(_device, finalImage, 96f, ownsImage: true);
            _renderer.SetArtwork(bitmap);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"LikeApple SetArtwork failed: {ex.Message}");
        }
    }

    public void SetLightTheme(bool isBright)
    {
        lock (_lifetimeGate)
            _renderer?.SetLightTheme(isBright);
    }

    public void Dispose()
    {
        lock (_lifetimeGate)
        {
            _disposed = true;
            DisposeRendererCore();
            _device = null;
            _pendingArtworkBytes = null;
        }
    }

    private void DisposeRendererCore()
    {
        _frame = null;
        _renderWidth = 0;
        _renderHeight = 0;
        _renderer?.Dispose();
        _renderer = null;
        _isVisible = false;
    }
}
