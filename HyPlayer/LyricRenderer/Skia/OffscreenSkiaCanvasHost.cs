#nullable enable
using System;
using System.Diagnostics;
using System.Threading;
using Avalonia;
using SkiaSharp;

namespace HyPlayer.LyricRenderer.Skia;

/// <summary>
/// Headless, Avalonia-control-free <see cref="ISkiaCanvasHost"/> that drives the same
/// SkiaSharp layer pipeline onto an offscreen BGRA8888 surface or a caller-provided
/// shared-memory pixel buffer (e.g. a Linux memfd back-buffer for a desktop widget).
/// </summary>
public sealed class OffscreenSkiaCanvasHost : ISkiaCanvasHost, IDisposable
{
    private readonly CanvasDevice _device;
    private readonly Stopwatch _totalClock = new();

    private SKSurface? _surface;
    private int _surfacePixelWidth;
    private int _surfacePixelHeight;
    private bool _surfaceUsesGpu;

    private Size _canvasSize;
    private float _dpi = 96f;
    private int _pixelWidth;
    private int _pixelHeight;
    private long _lastRenderTicks;
    private long _updateCount;
    private bool _resourcesCreated;
    private bool _disposed;
    private TimeSpan _targetElapsedTime = TimeSpan.FromSeconds(1.0 / 60.0);

    public OffscreenSkiaCanvasHost(GRContext? grContext = null)
    {
        _device = new CanvasDevice(grContext);
    }

    public CanvasDevice Device => _device;

    public float Dpi => _dpi;

    public Size CanvasSize => _canvasSize;

    public int PixelWidth => _pixelWidth;

    public int PixelHeight => _pixelHeight;

    public TimeSpan TargetElapsedTime
    {
        get => _targetElapsedTime;
        set => _targetElapsedTime = value > TimeSpan.Zero ? value : TimeSpan.FromSeconds(1.0 / 60.0);
    }

    public event EventHandler<CanvasDevice>? CreateResources;
    public event EventHandler<CanvasTimingInformation>? UpdateFrame;
    public event EventHandler<SkiaCanvasDrawEventArgs>? DrawFrame;

    public void Configure(double dipWidth, double dipHeight, float dpi = 96f)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);

        var clampedDpi = MathF.Max(48f, dpi);
        var clampedWidth = Math.Max(0, dipWidth);
        var clampedHeight = Math.Max(0, dipHeight);

        _dpi = clampedDpi;
        _canvasSize = new Size(clampedWidth, clampedHeight);
        _pixelWidth = clampedWidth > 0 ? Math.Max(1, ConvertDipsToPixels((float)clampedWidth)) : 0;
        _pixelHeight = clampedHeight > 0 ? Math.Max(1, ConvertDipsToPixels((float)clampedHeight)) : 0;
    }

    public void AttachGrContext(GRContext? grContext)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (ReferenceEquals(_device.GrContext, grContext))
            return;

        DisposeSurface();
        _device.GrContext = grContext;
        _resourcesCreated = false;
    }

    public void ResetClock()
    {
        Volatile.Write(ref _lastRenderTicks, 0);
    }

    public int ConvertDipsToPixels(float dips, CanvasDpiRounding rounding = CanvasDpiRounding.Round)
    {
        var raw = dips * _dpi / 96f;
        return rounding switch
        {
            CanvasDpiRounding.Floor => (int)MathF.Floor(raw),
            CanvasDpiRounding.Ceiling => (int)MathF.Ceiling(raw),
            _ => (int)MathF.Round(raw, MidpointRounding.AwayFromZero)
        };
    }

    public bool RenderFrame(TimeSpan? elapsedOverride = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_pixelWidth <= 0 || _pixelHeight <= 0 || _canvasSize.Width <= 0 || _canvasSize.Height <= 0)
            return false;

        var surface = EnsureInternalSurface(_pixelWidth, _pixelHeight);
        if (surface is null)
            return false;

        RenderToSurface(surface, elapsedOverride);
        return true;
    }

    /// <summary>
    /// Renders directly into a caller-provided BGRA8888 premultiplied pixel buffer.
    /// When running on the CPU path (<c>GrContext == null</c>), Skia renders directly into
    /// <paramref name="pixels"/> with zero intermediate copy. When a GPU <see cref="GRContext"/>
    /// is attached, renders on the GPU surface and reads back into <paramref name="pixels"/>.
    /// </summary>
    public bool RenderIntoBuffer(
        IntPtr pixels,
        int pixelWidth,
        int pixelHeight,
        int rowBytes,
        float dpi = 96f,
        TimeSpan? elapsedOverride = null)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (pixels == IntPtr.Zero || pixelWidth <= 0 || pixelHeight <= 0)
            return false;

        var minRowBytes = checked(pixelWidth * 4);
        if (rowBytes < minRowBytes)
            throw new ArgumentOutOfRangeException(nameof(rowBytes), $"rowBytes must be at least {minRowBytes}.");

        var clampedDpi = MathF.Max(48f, dpi);
        var scale = clampedDpi / 96f;
        _dpi = clampedDpi;
        _pixelWidth = pixelWidth;
        _pixelHeight = pixelHeight;
        _canvasSize = new Size(pixelWidth / (double)scale, pixelHeight / (double)scale);

        var info = new SKImageInfo(pixelWidth, pixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul);

        if (_device.GrContext is null)
        {
            using var directSurface = SKSurface.Create(info, pixels, rowBytes);
            if (directSurface is null)
                return false;

            RenderToSurface(directSurface, elapsedOverride);
            return true;
        }

        var gpuSurface = EnsureInternalSurface(pixelWidth, pixelHeight);
        if (gpuSurface is null)
            return false;

        RenderToSurface(gpuSurface, elapsedOverride);
        return gpuSurface.ReadPixels(info, pixels, rowBytes, 0, 0);
    }

    public bool CopyPixelsTo(IntPtr destination, int dstRowBytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_surface is null || destination == IntPtr.Zero || _pixelWidth <= 0 || _pixelHeight <= 0)
            return false;

        var minRowBytes = checked(_pixelWidth * 4);
        if (dstRowBytes < minRowBytes)
            throw new ArgumentOutOfRangeException(nameof(dstRowBytes), $"dstRowBytes must be at least {minRowBytes}.");

        var info = new SKImageInfo(_pixelWidth, _pixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        return _surface.ReadPixels(info, destination, dstRowBytes, 0, 0);
    }

    public unsafe bool TryCopyPixels(Span<byte> destination, int dstRowBytes = 0)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_surface is null || _pixelWidth <= 0 || _pixelHeight <= 0)
            return false;

        var minRowBytes = checked(_pixelWidth * 4);
        var rowBytes = dstRowBytes > 0 ? dstRowBytes : minRowBytes;
        if (rowBytes < minRowBytes)
            return false;

        var requiredBytes = checked(rowBytes * _pixelHeight);
        if (destination.Length < requiredBytes)
            return false;

        fixed (byte* ptr = destination)
        {
            return CopyPixelsTo((IntPtr)ptr, rowBytes);
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _totalClock.Stop();
        DisposeSurface();
    }

    private SKSurface? EnsureInternalSurface(int pixelWidth, int pixelHeight)
    {
        var wantGpu = _device.GrContext is not null;
        if (_surface is not null &&
            _surfacePixelWidth == pixelWidth &&
            _surfacePixelHeight == pixelHeight &&
            _surfaceUsesGpu == wantGpu)
        {
            return _surface;
        }

        DisposeSurface();
        var info = new SKImageInfo(pixelWidth, pixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        _surface = _device.GrContext is { } gr
            ? SKSurface.Create(gr, true, info) ?? SKSurface.Create(info)
            : SKSurface.Create(info);

        if (_surface is not null)
        {
            _surfacePixelWidth = pixelWidth;
            _surfacePixelHeight = pixelHeight;
            _surfaceUsesGpu = wantGpu && _device.GrContext is not null;
        }

        return _surface;
    }

    private void RenderToSurface(SKSurface surface, TimeSpan? elapsedOverride)
    {
        if (!_totalClock.IsRunning)
            _totalClock.Start();

        var timing = AdvanceTiming(elapsedOverride);

        if (!_resourcesCreated)
        {
            _resourcesCreated = true;
            CreateResources?.Invoke(this, _device);
        }

        UpdateFrame?.Invoke(this, timing);

        var canvas = surface.Canvas;
        var scale = _dpi / 96f;
        var save = canvas.Save();
        try
        {
            canvas.Clear(SKColors.Transparent);
            if (MathF.Abs(scale - 1f) > 0.0001f)
                canvas.Scale(scale, scale);

            canvas.ClipRect(new SKRect(0, 0, (float)_canvasSize.Width, (float)_canvasSize.Height));
            using var session = new CanvasDrawingSession(canvas, _device, _dpi);
            DrawFrame?.Invoke(this, new SkiaCanvasDrawEventArgs(session, timing));
        }
        finally
        {
            canvas.RestoreToCount(save);
        }

        surface.Flush();
    }

    private CanvasTimingInformation AdvanceTiming(TimeSpan? elapsedOverride)
    {
        var now = Stopwatch.GetTimestamp();
        TimeSpan elapsed;
        if (elapsedOverride is { } explicitElapsed)
        {
            elapsed = explicitElapsed > TimeSpan.Zero ? explicitElapsed : _targetElapsedTime;
        }
        else
        {
            var prev = Volatile.Read(ref _lastRenderTicks);
            elapsed = prev == 0
                ? _targetElapsedTime
                : Stopwatch.GetElapsedTime(prev, now);
            if (elapsed <= TimeSpan.Zero || elapsed > TimeSpan.FromMilliseconds(250))
                elapsed = _targetElapsedTime;
        }

        Volatile.Write(ref _lastRenderTicks, now);
        var updateCount = Interlocked.Increment(ref _updateCount);
        return new CanvasTimingInformation(elapsed, _totalClock.Elapsed, updateCount, false);
    }

    private void DisposeSurface()
    {
        _surface?.Dispose();
        _surface = null;
        _surfacePixelWidth = 0;
        _surfacePixelHeight = 0;
        _surfaceUsesGpu = false;
    }
}
