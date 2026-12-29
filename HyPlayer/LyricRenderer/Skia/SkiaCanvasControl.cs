#nullable enable
using System;
using System.Diagnostics;
using System.Numerics;
using System.Threading;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering;
using Avalonia.Rendering.Composition;
using Avalonia.Skia;
using SkiaSharp;

namespace HyPlayer.LyricRenderer.Skia;

public sealed class SkiaCanvasDrawEventArgs(CanvasDrawingSession session, CanvasTimingInformation timing) : EventArgs
{
    public CanvasDrawingSession DrawingSession { get; } = session;
    public CanvasTimingInformation Timing { get; } = timing;
}

/// <summary>
/// Cross-platform Avalonia Control hosting an accelerated SkiaSharp SKCanvas via
/// CompositionCustomVisualHandler (compositor-thread VSync loop with zero UI-thread
/// InvalidateVisual / CompositionBatch churn), mirroring Win2D CanvasAnimatedControl semantics.
/// </summary>
public class SkiaCanvasControl : Control, ICustomHitTest, ISkiaCanvasHost
{
    private static readonly object StartMessage = new();
    private static readonly object StopMessage = new();
    private static readonly object FrameMessage = new();

    private readonly CanvasDevice _device = new();
    private readonly Stopwatch _totalClock = new();
    private readonly object _renderGate = new();
    private CompositionCustomVisual? _customVisual;
    private TopLevel? _topLevel;
    private IDisposable? _colorVolumeSubscription;
    private HdrSurfaceContext _lastHdrSurface = HdrSurfaceContext.Sdr;
    private long _lastRenderTicks;
    private long _updateCount;
    private volatile bool _paused;
    private volatile bool _attached;
    private volatile bool _stopped;
    private bool _resourcesCreated;
    private volatile float _dpi = 96f;
    private double _cachedWidth;
    private double _cachedHeight;
    private TimeSpan _targetElapsedTime = TimeSpan.FromSeconds(1.0 / 60.0);

    public CanvasDevice Device => _device;

    public float Dpi => _dpi;

    public Size CanvasSize => new(Volatile.Read(ref _cachedWidth), Volatile.Read(ref _cachedHeight));

    public HdrSurfaceContext LastHdrSurface => _lastHdrSurface;

    public bool Paused
    {
        get => _paused;
        set
        {
            if (_paused == value) return;
            _paused = value;
            if (!_attached || _customVisual is null) return;

            if (value)
            {
                _customVisual.SendHandlerMessage(StopMessage);
            }
            else
            {
                Volatile.Write(ref _lastRenderTicks, Stopwatch.GetTimestamp());
                _customVisual.SendHandlerMessage(StartMessage);
            }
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

    public bool HitTest(Point point) =>
        point.X >= 0 && point.Y >= 0 && point.X <= Bounds.Width && point.Y <= Bounds.Height;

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

    public void RequestFrame()
    {
        if (!_attached || _stopped) return;
        _customVisual?.SendHandlerMessage(_paused ? FrameMessage : StartMessage);
    }

    /// <summary>
    /// Stops further frame callbacks and executes <paramref name="releaseAction"/> once
    /// any in-flight compositor frame on the render thread has completed.
    /// </summary>
    public void StopAndRunWhileIdle(Action releaseAction)
    {
        ArgumentNullException.ThrowIfNull(releaseAction);
        _stopped = true;
        _paused = true;
        _customVisual?.SendHandlerMessage(StopMessage);
        lock (_renderGate)
        {
            releaseAction();
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _stopped = false;
        _attached = true;
        _totalClock.Start();
        Volatile.Write(ref _lastRenderTicks, Stopwatch.GetTimestamp());

        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel is not null)
        {
            UpdateDpi(_topLevel.RenderScaling);
            _topLevel.ScalingChanged += OnTopLevelScalingChanged;
            _colorVolumeSubscription = HdrPlatformBridge.Current.SubscribeColorVolumeChanged(
                _topLevel, OnPreferredColorVolumeChanged);
        }

        UpdateCachedBounds(Bounds.Size);

        var selfVisual = ElementComposition.GetElementVisual(this);
        if (selfVisual is not null)
        {
            var compositor = selfVisual.Compositor;
            var customVisual = compositor.CreateCustomVisual(new SkiaVisualHandler(this));
            customVisual.Size = new Vector2((float)Bounds.Width, (float)Bounds.Height);
            ElementComposition.SetElementChildVisual(this, customVisual);
            _customVisual = customVisual;

            if (!_paused)
                customVisual.SendHandlerMessage(StartMessage);
            else
                customVisual.SendHandlerMessage(FrameMessage);
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _attached = false;
        _totalClock.Stop();

        _colorVolumeSubscription?.Dispose();
        _colorVolumeSubscription = null;

        if (_topLevel is not null)
        {
            _topLevel.ScalingChanged -= OnTopLevelScalingChanged;
            _topLevel = null;
        }

        if (_customVisual is not null)
        {
            _customVisual.SendHandlerMessage(StopMessage);
            ElementComposition.SetElementChildVisual(this, null);
            _customVisual = null;
        }
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty)
        {
            var size = Bounds.Size;
            UpdateCachedBounds(size);
            if (_customVisual is not null)
            {
                _customVisual.Size = new Vector2((float)size.Width, (float)size.Height);
                _customVisual.SendHandlerMessage(FrameMessage);
            }
        }
    }

    private void OnTopLevelScalingChanged(object? sender, EventArgs e)
    {
        if (_topLevel is not null)
            UpdateDpi(_topLevel.RenderScaling);
    }

    private void OnPreferredColorVolumeChanged() => RequestFrame();

    private void UpdateDpi(double renderScaling)
    {
        _dpi = (float)(96.0 * Math.Max(0.5, renderScaling));
    }

    private void UpdateCachedBounds(Size size)
    {
        Volatile.Write(ref _cachedWidth, Math.Max(0, size.Width));
        Volatile.Write(ref _cachedHeight, Math.Max(0, size.Height));
    }

    private void RenderOnCompositor(ImmediateDrawingContext context, Vector2 visualSize)
    {
        if (!_attached || _stopped || visualSize.X <= 0 || visualSize.Y <= 0) return;

        var leaseFeature = context.TryGetFeature<ISkiaSharpApiLeaseFeature>();
        if (leaseFeature is null) return;

        lock (_renderGate)
        {
            if (!_attached || _stopped) return;

            var now = Stopwatch.GetTimestamp();
            var prev = Volatile.Read(ref _lastRenderTicks);
            Volatile.Write(ref _lastRenderTicks, now);
            var elapsed = prev == 0
                ? _targetElapsedTime
                : Stopwatch.GetElapsedTime(prev, now);
            if (elapsed <= TimeSpan.Zero || elapsed > TimeSpan.FromMilliseconds(250))
                elapsed = _targetElapsedTime;

            var updateCount = Interlocked.Increment(ref _updateCount);
            var timing = new CanvasTimingInformation(elapsed, _totalClock.Elapsed, updateCount, false);

            using var lease = leaseFeature.Lease();
            var canvas = lease.SkCanvas;
            _device.GrContext = lease.GrContext;
            var hdrSurface = HdrPlatformBridge.Current.CaptureSurface(lease);
            _lastHdrSurface = hdrSurface;

            if (!_resourcesCreated)
            {
                _resourcesCreated = true;
                CreateResources?.Invoke(this, _device);
            }

            UpdateFrame?.Invoke(this, timing);

            var save = canvas.Save();
            try
            {
                canvas.ClipRect(new SKRect(0, 0, visualSize.X, visualSize.Y));
                using var session = new CanvasDrawingSession(
                    canvas, _device, _dpi, hdrSurface: hdrSurface, skSurface: lease.SkSurface);
                DrawFrame?.Invoke(this, new SkiaCanvasDrawEventArgs(session, timing));
            }
            finally
            {
                canvas.RestoreToCount(save);
            }
        }
    }

    private sealed class SkiaVisualHandler(SkiaCanvasControl owner) : CompositionCustomVisualHandler
    {
        private bool _running;

        public override void OnMessage(object message)
        {
            if (ReferenceEquals(message, StartMessage))
            {
                if (!_running)
                {
                    _running = true;
                    RegisterForNextAnimationFrameUpdate();
                }
                Invalidate();
            }
            else if (ReferenceEquals(message, StopMessage))
            {
                _running = false;
            }
            else if (ReferenceEquals(message, FrameMessage))
            {
                Invalidate();
            }
        }

        public override void OnAnimationFrameUpdate()
        {
            if (!_running || owner._paused || !owner._attached)
            {
                _running = false;
                return;
            }

            Invalidate();
            RegisterForNextAnimationFrameUpdate();
        }

        public override void OnRender(ImmediateDrawingContext drawingContext)
        {
            owner.RenderOnCompositor(drawingContext, new Vector2((float)EffectiveSize.X, (float)EffectiveSize.Y));
        }
    }
}
