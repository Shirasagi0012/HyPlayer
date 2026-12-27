#nullable enable
using System;
using System.Diagnostics;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace HyPlayer.LyricRenderer.Skia;

public sealed class SkiaCanvasDrawEventArgs(CanvasDrawingSession session, CanvasTimingInformation timing) : EventArgs
{
    public CanvasDrawingSession DrawingSession { get; } = session;
    public CanvasTimingInformation Timing { get; } = timing;
}

/// <summary>
/// Cross-platform Avalonia Control hosting an accelerated SkiaSharp SKCanvas via ICustomDrawOperation
/// and TopLevel.RequestAnimationFrame, mirroring Win2D CanvasAnimatedControl semantics.
/// </summary>
public class SkiaCanvasControl : Control
{
    private readonly CanvasDevice _device = new();
    private readonly Stopwatch _totalClock = new();
    private long _lastFrameTicks;
    private long _updateCount;
    private bool _frameScheduled;
    private bool _paused;
    private bool _attached;
    private bool _resourcesCreated;
    private TimeSpan _targetElapsedTime = TimeSpan.FromSeconds(1.0 / 60.0);
    private TimeSpan _accumulatedElapsed;

    public CanvasDevice Device => _device;

    public float Dpi
    {
        get
        {
            var scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1.0;
            return (float)(96.0 * Math.Max(0.5, scale));
        }
    }

    public Size CanvasSize => Bounds.Size;

    public bool Paused
    {
        get => _paused;
        set
        {
            if (_paused == value) return;
            _paused = value;
            if (!_paused && _attached)
                ScheduleNextFrame();
        }
    }

    public TimeSpan TargetElapsedTime
    {
        get => _targetElapsedTime;
        set => _targetElapsedTime = value > TimeSpan.Zero ? value : TimeSpan.FromSeconds(1.0 / 60.0);
    }

    public event EventHandler<CanvasDevice>? CreateResources;
    public event EventHandler<CanvasTimingInformation>? UpdateFrame;
    public event EventHandler<SkiaCanvasDrawEventArgs>? DrawFrame;

    public int ConvertDipsToPixels(float dips, CanvasDpiRounding rounding = CanvasDpiRounding.Round)
    {
        var raw = dips * Dpi / 96f;
        return rounding switch
        {
            CanvasDpiRounding.Floor => (int)MathF.Floor(raw),
            CanvasDpiRounding.Ceiling => (int)MathF.Ceiling(raw),
            _ => (int)MathF.Round(raw, MidpointRounding.AwayFromZero)
        };
    }

    public void RequestFrame()
    {
        if (!_attached) return;
        InvalidateVisual();
        if (!_paused)
            ScheduleNextFrame();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attached = true;
        _totalClock.Start();
        _lastFrameTicks = Stopwatch.GetTimestamp();
        if (!_paused)
            ScheduleNextFrame();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        _frameScheduled = false;
        _totalClock.Stop();
    }

    private void ScheduleNextFrame()
    {
        if (_frameScheduled || !_attached || _paused) return;
        var topLevel = TopLevel.GetTopLevel(this);
        if (topLevel is null) return;
        _frameScheduled = true;
        topLevel.RequestAnimationFrame(OnAnimationFrame);
    }

    private void OnAnimationFrame(TimeSpan _)
    {
        _frameScheduled = false;
        if (!_attached || _paused) return;

        var now = Stopwatch.GetTimestamp();
        var dt = _lastFrameTicks == 0 ? TargetElapsedTime : Stopwatch.GetElapsedTime(_lastFrameTicks, now);
        _lastFrameTicks = now;
        if (dt > TimeSpan.FromMilliseconds(250)) dt = TimeSpan.FromMilliseconds(250);

        _accumulatedElapsed += dt;
        // Allow slight jitter (15%) so 60Hz VSync never skips every other frame
        if (_accumulatedElapsed + TimeSpan.FromMilliseconds(2) >= TargetElapsedTime)
        {
            _accumulatedElapsed = TimeSpan.Zero;
            InvalidateVisual();
        }

        if (!_paused && _attached)
            ScheduleNextFrame();
    }

    public override void Render(DrawingContext context)
    {
        base.Render(context);
        var bounds = new Rect(0, 0, Bounds.Width, Bounds.Height);
        if (bounds.Width <= 0 || bounds.Height <= 0) return;

        var now = Stopwatch.GetTimestamp();
        var elapsed = _lastFrameTicks == 0
            ? TimeSpan.FromSeconds(1.0 / 60.0)
            : Stopwatch.GetElapsedTime(_lastFrameTicks, now);
        if (elapsed <= TimeSpan.Zero || elapsed > TimeSpan.FromMilliseconds(250))
            elapsed = TimeSpan.FromSeconds(1.0 / 60.0);

        var timing = new CanvasTimingInformation(elapsed, _totalClock.Elapsed, ++_updateCount, false);
        context.Custom(new SkiaDrawOp(this, bounds, timing));
    }

    private void RenderOnSkia(SKCanvas canvas, GRContext? grContext, Rect bounds, CanvasTimingInformation timing)
    {
        _device.GrContext = grContext;
        if (!_resourcesCreated)
        {
            _resourcesCreated = true;
            CreateResources?.Invoke(this, _device);
        }

        UpdateFrame?.Invoke(this, timing);

        var save = canvas.Save();
        try
        {
            canvas.ClipRect(new SKRect(0, 0, (float)bounds.Width, (float)bounds.Height));
            using var session = new CanvasDrawingSession(canvas, _device, Dpi);
            DrawFrame?.Invoke(this, new SkiaCanvasDrawEventArgs(session, timing));
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    private sealed class SkiaDrawOp(SkiaCanvasControl owner, Rect bounds, CanvasTimingInformation timing)
        : ICustomDrawOperation
    {
        public Rect Bounds { get; } = bounds;

        public void Dispose()
        {
        }

        public bool Equals(ICustomDrawOperation? other) => false;

        public bool HitTest(Point p) => Bounds.Contains(p);

        public void Render(ImmediateDrawingContext context)
        {
            var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
            if (leaseFeature is null) return;
            using var lease = leaseFeature.Lease();
            owner.RenderOnSkia(lease.SkCanvas, lease.GrContext, Bounds, timing);
        }
    }
}
