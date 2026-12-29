#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Media;
using SkiaSharp;

namespace HyPlayer.LyricRenderer.Skia;

public enum EasingMode
{
    EaseOut = 0,
    EaseIn = 1,
    EaseInOut = 2
}

public enum CanvasHorizontalAlignment
{
    Left = 0,
    Right = 1,
    Center = 2,
    Justified = 3
}

public enum CanvasVerticalAlignment
{
    Top = 0,
    Bottom = 1,
    Center = 2
}

public enum CanvasWordWrapping
{
    Wrap = 0,
    NoWrap = 1,
    EmergencyBreak = 2,
    WholeWord = 3,
    Character = 4
}

public enum CanvasTextDirection
{
    LeftToRightThenTopToBottom = 0,
    RightToLeftThenTopToBottom = 1
}

[Flags]
public enum CanvasDrawTextOptions
{
    Default = 0,
    NoPixelSnap = 1,
    Clip = 2,
    EnableColorFont = 4
}

public enum CanvasTextMeasuringMode
{
    Natural = 0,
    GdiClassic = 1,
    GdiNatural = 2
}

public enum CanvasGlyphOrientation
{
    Upright = 0,
    Clockwise90Degrees = 1,
    Clockwise180Degrees = 2,
    Clockwise270Degrees = 3
}

public enum EffectBorderMode
{
    Soft = 0,
    Hard = 1
}

public enum CanvasImageInterpolation
{
    NearestNeighbor = 0,
    Linear = 1,
    Cubic = 2,
    MultiSampleLinear = 3,
    Anisotropic = 4,
    HighQualityCubic = 5
}

public enum CanvasFigureLoop
{
    Open = 0,
    Closed = 1
}

public enum CanvasGeometryCombine
{
    Union = 0,
    Intersect = 1,
    Xor = 2,
    Exclude = 3
}

public enum CanvasDpiRounding
{
    Floor = 0,
    Round = 1,
    Ceiling = 2
}

public readonly record struct CanvasTimingInformation(
    TimeSpan ElapsedTime,
    TimeSpan TotalTime,
    long UpdateCount = 0,
    bool IsRunningSlowly = false);

public struct CanvasGradientStop
{
    public float Position { get; set; }
    public Color Color { get; set; }
}

public struct Matrix5x4
{
    public float M11, M12, M13, M14;
    public float M21, M22, M23, M24;
    public float M31, M32, M33, M34;
    public float M41, M42, M43, M44;
    public float M51, M52, M53, M54;
}

public sealed class CanvasDevice
{
    private readonly object _lock = new();

    public CanvasDevice(GRContext? grContext = null)
    {
        GrContext = grContext;
    }

    public GRContext? GrContext { get; internal set; }

    public int MaximumBitmapSizeInPixels => 8192;

    public IDisposable Lock()
    {
        System.Threading.Monitor.Enter(_lock);
        return new LockScope(_lock);
    }

    private sealed class LockScope(object gate) : IDisposable
    {
        private object? _gate = gate;
        public void Dispose()
        {
            var g = System.Threading.Interlocked.Exchange(ref _gate, null);
            if (g is not null) System.Threading.Monitor.Exit(g);
        }
    }
}

public interface ICanvasResourceCreator
{
    CanvasDevice Device { get; }
    float Dpi { get; }
}

public interface ICanvasBrush : IDisposable
{
    float Opacity { get; set; }
    void ApplyToPaint(SKPaint paint, float extraOpacity = 1f);
}

public sealed class CanvasSolidColorBrush : ICanvasBrush
{
    public CanvasSolidColorBrush(ICanvasResourceCreator _, Color color)
    {
        Color = color;
    }

    public Color Color { get; set; }
    public float Opacity { get; set; } = 1f;

    public void ApplyToPaint(SKPaint paint, float extraOpacity = 1f)
    {
        paint.Shader = null;
        var alpha = (byte)Math.Clamp(MathF.Round(Color.A * Opacity * extraOpacity), 0, 255);
        paint.Color = new SKColor(Color.R, Color.G, Color.B, alpha);
    }

    public void Dispose()
    {
    }
}

public sealed class CanvasLinearGradientBrush : ICanvasBrush
{
    private readonly SKColor[] _colors;
    private readonly float[] _positions;
    private SKShader? _cachedShader;
    private Vector2 _cachedStart = new(float.NaN, float.NaN);
    private Vector2 _cachedEnd = new(float.NaN, float.NaN);

    public CanvasLinearGradientBrush(ICanvasResourceCreator _, CanvasGradientStop[] stops)
    {
        ArgumentNullException.ThrowIfNull(stops);
        _colors = new SKColor[stops.Length];
        _positions = new float[stops.Length];
        for (var i = 0; i < stops.Length; i++)
        {
            var c = stops[i].Color;
            _colors[i] = new SKColor(c.R, c.G, c.B, c.A);
            _positions[i] = stops[i].Position;
        }
    }

    public Vector2 StartPoint { get; set; }
    public Vector2 EndPoint { get; set; } = new(1, 0);
    public float Opacity { get; set; } = 1f;

    public void ApplyToPaint(SKPaint paint, float extraOpacity = 1f)
    {
        if (_cachedShader is null || _cachedStart != StartPoint || _cachedEnd != EndPoint)
        {
            _cachedShader?.Dispose();
            _cachedStart = StartPoint;
            _cachedEnd = EndPoint;
            var end = EndPoint;
            if (Vector2.DistanceSquared(StartPoint, end) < 1e-8f)
                end = StartPoint + new Vector2(0.001f, 0);
            _cachedShader = SKShader.CreateLinearGradient(
                new SKPoint(StartPoint.X, StartPoint.Y),
                new SKPoint(end.X, end.Y),
                _colors,
                _positions,
                SKShaderTileMode.Clamp);
        }

        var alpha = (byte)Math.Clamp(MathF.Round(255f * Opacity * extraOpacity), 0, 255);
        paint.Color = new SKColor(255, 255, 255, alpha);
        paint.Shader = _cachedShader;
    }

    public void Dispose()
    {
        _cachedShader?.Dispose();
        _cachedShader = null;
    }
}

public interface ICanvasImage : IDisposable
{
    void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear,
        HdrLyricFrameState idleHdrLift = default);
}

public sealed class CanvasBitmap : ICanvasImage
{
    private SKImage? _image;
    private readonly bool _ownsImage;

    public CanvasBitmap(CanvasDevice device, SKImage image, float dpi = 96f, bool ownsImage = true)
    {
        Device = device;
        _image = image;
        Dpi = dpi;
        _ownsImage = ownsImage;
    }

    public CanvasDevice Device { get; }
    public float Dpi { get; }
    public SKImage? Image => _image;
    public Size SizeInPixels => _image is null ? default : new Size(_image.Width, _image.Height);
    public Size Size => _image is null ? default : new Size(_image.Width * 96.0 / Dpi, _image.Height * 96.0 / Dpi);
    public Rect Bounds => new(0, 0, Size.Width, Size.Height);

    public static Task<CanvasBitmap> LoadAsync(CanvasDevice device, Stream stream, float dpi = 96f)
    {
        ArgumentNullException.ThrowIfNull(device);
        ArgumentNullException.ThrowIfNull(stream);
        if (stream.CanSeek) stream.Position = 0;
        using var data = SKData.Create(stream);
        var image = data is not null ? SKImage.FromEncodedData(data) : null;
        if (image is null)
            throw new InvalidOperationException("Failed to decode image stream into SKImage.");
        return Task.FromResult(new CanvasBitmap(device, image, dpi, ownsImage: true));
    }

    public static CanvasBitmap FromBytes(CanvasDevice device, byte[] bytes, float dpi = 96f)
    {
        var image = SKImage.FromEncodedData(bytes)
            ?? throw new InvalidOperationException("Failed to decode image bytes into SKImage.");
        return new CanvasBitmap(device, image, dpi, ownsImage: true);
    }

    [ThreadStatic]
    private static SKPaint? _sharedImagePaint;

    internal static SKPaint GetSharedImagePaint(float opacity)
    {
        var paint = _sharedImagePaint ??= new SKPaint();
        paint.Reset();
        paint.IsAntialias = true;
        paint.Color = new SKColor(255, 255, 255, (byte)Math.Clamp(MathF.Round(opacity * 255f), 0, 255));
        return paint;
    }

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear,
        HdrLyricFrameState idleHdrLift = default)
    {
        if (_image is null || opacity <= 0.0001f) return;
        var scale = Dpi / 96f;
        var src = sourceRect is { } sr
            ? new SKRect((float)(sr.X * scale), (float)(sr.Y * scale), (float)(sr.Right * scale), (float)(sr.Bottom * scale))
            : new SKRect(0, 0, _image.Width, _image.Height);
        var dst = destRect is { } dr
            ? new SKRect((float)dr.X, (float)dr.Y, (float)dr.Right, (float)dr.Bottom)
            : new SKRect(0, 0, (float)Size.Width, (float)Size.Height);
        var sampling = ToSampling(interpolation);
        var paint = idleHdrLift.IsActive
            ? SkiaHdrSupport.GetSharedIdleLiftPaint(opacity, idleHdrLift) ?? GetSharedImagePaint(opacity)
            : GetSharedImagePaint(opacity);
        canvas.DrawImage(_image, src, dst, sampling, paint);
    }

    internal static SKSamplingOptions ToSampling(CanvasImageInterpolation interpolation) =>
        interpolation switch
        {
            CanvasImageInterpolation.NearestNeighbor => new SKSamplingOptions(SKFilterMode.Nearest),
            CanvasImageInterpolation.Cubic or CanvasImageInterpolation.HighQualityCubic => new SKSamplingOptions(SKCubicResampler.Mitchell),
            _ => new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)
        };

    public void Dispose()
    {
        if (_ownsImage) _image?.Dispose();
        _image = null;
    }
}

public sealed class CanvasRenderTarget : ICanvasImage, ICanvasResourceCreator
{
    private SKSurface? _surface;
    private SKImage? _snapshot;

    public CanvasRenderTarget(ICanvasResourceCreator creator, float widthInDips, float heightInDips, float dpi)
        : this(creator.Device, widthInDips, heightInDips, dpi)
    {
    }

    public CanvasRenderTarget(CanvasDevice device, float widthInDips, float heightInDips, float dpi)
        : this(device, widthInDips, heightInDips, dpi, SKColorType.Bgra8888)
    {
    }

    internal CanvasRenderTarget(CanvasDevice device, float widthInDips, float heightInDips, float dpi, SKColorType colorType)
    {
        Device = device;
        Dpi = dpi <= 0 ? 96f : dpi;
        var pixelWidth = Math.Max(1, (int)MathF.Ceiling(widthInDips * Dpi / 96f));
        var pixelHeight = Math.Max(1, (int)MathF.Ceiling(heightInDips * Dpi / 96f));
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        Size = new Size(widthInDips, heightInDips);
        var info = new SKImageInfo(pixelWidth, pixelHeight, colorType, SKAlphaType.Premul);
        if (device.GrContext is { } gr)
            _surface = SKSurface.Create(gr, true, info);
        // An unsupported coverage target falls back to live HDR text.
        if (_surface is null && colorType != SKColorType.Alpha8)
            _surface = SKSurface.Create(info);
        _surface?.Canvas.Clear(SKColors.Transparent);
    }

    public CanvasDevice Device { get; }
    public float Dpi { get; }
    public int PixelWidth { get; }
    public int PixelHeight { get; }
    public Size Size { get; }
    public Size SizeInPixels => new(PixelWidth, PixelHeight);
    public Rect Bounds => new(0, 0, Size.Width, Size.Height);
    internal SKSurface? Surface => _surface;

    // Skia uses an Alpha8 image as coverage for the paint's shader.
    internal bool DrawCoverage(SKCanvas canvas, Rect destination, Vector4 premul)
    {
        var mask = GetSnapshot();
        if (mask is null || mask.ColorType != SKColorType.Alpha8 ||
            SkiaHdrSupport.GetSharedPremulPaint(premul) is not { } paint)
            return false;
        var scale = Dpi / 96f;
        var src = SKRect.Create((float)destination.Width * scale, (float)destination.Height * scale);
        var dst = new SKRect((float)destination.X, (float)destination.Y,
            (float)destination.Right, (float)destination.Bottom);
        canvas.DrawImage(mask, src, dst, new SKSamplingOptions(SKFilterMode.Linear), paint);
        return true;
    }

    public CanvasDrawingSession CreateDrawingSession() => CreateDrawingSession(flush: true);

    internal CanvasDrawingSession CreateDrawingSession(bool flush)
    {
        if (_surface is null)
            throw new ObjectDisposedException(nameof(CanvasRenderTarget));
        _snapshot?.Dispose();
        _snapshot = null;
        var canvas = _surface.Canvas;
        var saveCount = canvas.Save();
        var scale = Dpi / 96f;
        if (MathF.Abs(scale - 1f) > 0.0001f)
            canvas.Scale(scale, scale);
        return new CanvasDrawingSession(canvas, Device, Dpi, () =>
        {
            canvas.RestoreToCount(saveCount);
            // A same-context draw can consume the snapshot before the frame flush.
            if (flush) _surface?.Flush();
        });
    }

    public void RenderPixels(Action<SKCanvas> draw)
    {
        if (_surface is null)
            throw new ObjectDisposedException(nameof(CanvasRenderTarget));
        _snapshot?.Dispose();
        _snapshot = null;
        var canvas = _surface.Canvas;
        var save = canvas.Save();
        try
        {
            canvas.ResetMatrix();
            draw(canvas);
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    public SKImage? GetSnapshot()
    {
        if (_surface is null) return null;
        return _snapshot ??= _surface.Snapshot();
    }

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear,
        HdrLyricFrameState idleHdrLift = default)
    {
        var image = GetSnapshot();
        if (image is null || opacity <= 0.0001f) return;
        var scale = Dpi / 96f;
        var src = sourceRect is { } sr
            ? new SKRect((float)(sr.X * scale), (float)(sr.Y * scale), (float)(sr.Right * scale), (float)(sr.Bottom * scale))
            : new SKRect(0, 0, image.Width, image.Height);
        var dst = destRect is { } dr
            ? new SKRect((float)dr.X, (float)dr.Y, (float)dr.Right, (float)dr.Bottom)
            : new SKRect(0, 0, (float)Size.Width, (float)Size.Height);
        var paint = idleHdrLift.IsActive
            ? SkiaHdrSupport.GetSharedIdleLiftPaint(opacity, idleHdrLift) ?? CanvasBitmap.GetSharedImagePaint(opacity)
            : CanvasBitmap.GetSharedImagePaint(opacity);
        canvas.DrawImage(image, src, dst, CanvasBitmap.ToSampling(interpolation), paint);
    }

    public void Dispose()
    {
        _snapshot?.Dispose();
        _snapshot = null;
        _surface?.Dispose();
        _surface = null;
    }
}

public sealed class CanvasCommandList : ICanvasImage, ICanvasResourceCreator
{
    private SKPicture? _picture;
    private SKPictureRecorder? _recorder;
    private Action? _finishRecording;
    private readonly bool _reusable;

    public CanvasCommandList(ICanvasResourceCreator creator)
    {
        Device = creator.Device;
        Dpi = creator.Dpi;
    }

    private CanvasCommandList(ICanvasResourceCreator creator, bool reusable) : this(creator) =>
        _reusable = reusable;

    public CanvasDevice Device { get; }
    public float Dpi { get; }

    // Keep one recorder per drawing pass. Nested glow passes must have their own recorder.
    internal static CanvasCommandList GetReusable(ICanvasResourceCreator creator, ref CanvasCommandList? slot)
    {
        if (slot is null || !ReferenceEquals(slot.Device, creator.Device) || slot.Dpi != creator.Dpi)
        {
            slot?.Dispose();
            slot = new CanvasCommandList(creator, reusable: true);
        }
        return slot;
    }

    public CanvasDrawingSession CreateDrawingSession()
    {
        ClearPicture();
        _recorder ??= new SKPictureRecorder();
        var canvas = _recorder.BeginRecording(new SKRect(-16384, -16384, 16384, 16384));
        return new CanvasDrawingSession(canvas, Device, Dpi, _finishRecording ??= FinishRecording, isCommandList: true);
    }

    private void FinishRecording()
    {
        try
        {
            _picture = _recorder!.EndRecording();
        }
        finally
        {
            if (!_reusable)
            {
                _recorder?.Dispose();
                _recorder = null;
            }
        }
    }

    internal void ClearPicture()
    {
        _picture?.Dispose();
        _picture = null;
    }

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear,
        HdrLyricFrameState idleHdrLift = default)
    {
        if (_picture is null || opacity <= 0.0001f) return;
        var save = canvas.Save();
        try
        {
            SKRect? layerBounds = null;
            if (destRect is { } dr && sourceRect is { } sr)
            {
                var clip = new SKRect((float)dr.X, (float)dr.Y, (float)dr.Right, (float)dr.Bottom);
                layerBounds = clip;
                canvas.ClipRect(clip);
                canvas.Translate((float)(dr.X - sr.X), (float)(dr.Y - sr.Y));
            }
            else if (destRect is { } dOnly)
            {
                canvas.Translate((float)dOnly.X, (float)dOnly.Y);
            }

            if (idleHdrLift.IsActive && SkiaHdrSupport.GetSharedIdleLiftPaint(opacity, idleHdrLift) is { } liftPaint)
            {
                if (layerBounds is { } lb && sourceRect is { } sr2 && destRect is { } dr2)
                {
                    var localBounds = new SKRect(
                        lb.Left - (float)(dr2.X - sr2.X),
                        lb.Top - (float)(dr2.Y - sr2.Y),
                        lb.Right - (float)(dr2.X - sr2.X),
                        lb.Bottom - (float)(dr2.Y - sr2.Y));
                    canvas.SaveLayer(localBounds, liftPaint);
                }
                else
                {
                    canvas.SaveLayer(liftPaint);
                }
                canvas.DrawPicture(_picture);
                canvas.Restore();
            }
            else if (opacity < 0.9999f)
            {
                canvas.SaveLayer(CanvasBitmap.GetSharedImagePaint(opacity));
                canvas.DrawPicture(_picture);
                canvas.Restore();
            }
            else
            {
                canvas.DrawPicture(_picture);
            }
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    public void Dispose()
    {
        ClearPicture();
        _recorder?.Dispose();
        _recorder = null;
    }
}

public sealed class GaussianBlurEffect : ICanvasImage
{
    private SKImageFilter? _cachedFilter;
    private float _cachedBlurAmount = float.NaN;
    private EffectBorderMode _cachedBorderMode;
    private readonly SKPaint _paint = new();

    public ICanvasImage? Source { get; set; }
    public float BlurAmount { get; set; } = 3f;
    public EffectBorderMode BorderMode { get; set; } = EffectBorderMode.Soft;

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear,
        HdrLyricFrameState idleHdrLift = default)
    {
        if (Source is null || opacity <= 0.0001f) return;
        if (BlurAmount <= 0.001f)
        {
            Source.RenderTo(canvas, grContext, opacity, sourceRect, destRect, interpolation, idleHdrLift);
            return;
        }

        if (_cachedFilter is null ||
            MathF.Abs(BlurAmount - _cachedBlurAmount) > 0.001f ||
            BorderMode != _cachedBorderMode)
        {
            _cachedFilter?.Dispose();
            var tileMode = BorderMode == EffectBorderMode.Hard ? SKShaderTileMode.Clamp : SKShaderTileMode.Decal;
            _cachedFilter = SKImageFilter.CreateBlur(BlurAmount, BlurAmount, tileMode);
            _cachedBlurAmount = BlurAmount;
            _cachedBorderMode = BorderMode;
        }

        SKImageFilter? hdrCombinedFilter = null;
        if (idleHdrLift.IsActive && SkiaHdrSupport.CreateIdleImageLiftColorFilter(opacity, idleHdrLift) is { } liftCf)
        {
            using (liftCf)
                hdrCombinedFilter = SKImageFilter.CreateColorFilter(liftCf, _cachedFilter);
            _paint.ImageFilter = hdrCombinedFilter ?? _cachedFilter;
            _paint.Color = SKColors.White;
            _paint.BlendMode = SKBlendMode.SrcOver;
        }
        else
        {
            _paint.ImageFilter = _cachedFilter;
            _paint.Color = new SKColor(255, 255, 255, (byte)Math.Clamp(MathF.Round(opacity * 255f), 0, 255));
            _paint.BlendMode = SKBlendMode.SrcOver;
        }

        var save = canvas.Save();
        try
        {
            if (destRect is { } dr && sourceRect is { } sr)
            {
                var dstSk = new SKRect((float)dr.X, (float)dr.Y, (float)dr.Right, (float)dr.Bottom);
                canvas.SaveLayer(dstSk, _paint);
                canvas.Translate((float)(dr.X - sr.X), (float)(dr.Y - sr.Y));
                Source.RenderTo(canvas, grContext, 1f, null, null, interpolation);
                canvas.Restore();
            }
            else if (destRect is { } drOnly)
            {
                var dstSk = new SKRect((float)drOnly.X, (float)drOnly.Y, (float)drOnly.Right, (float)drOnly.Bottom);
                canvas.SaveLayer(dstSk, _paint);
                Source.RenderTo(canvas, grContext, 1f, sourceRect, destRect, interpolation);
                canvas.Restore();
            }
            else
            {
                canvas.SaveLayer(_paint);
                Source.RenderTo(canvas, grContext, 1f, sourceRect, destRect, interpolation);
                canvas.Restore();
            }
        }
        finally
        {
            canvas.RestoreToCount(save);
            if (hdrCombinedFilter is not null)
            {
                _paint.ImageFilter = null;
                hdrCombinedFilter.Dispose();
            }
        }
    }

    public void Dispose()
    {
        Source = null;
        _paint.ImageFilter = null;
        _cachedFilter?.Dispose();
        _cachedFilter = null;
        _paint.Dispose();
    }
}

public sealed class ShadowEffect : ICanvasImage
{
    private const float OuterBloomWeight = 0.22f;
    private static readonly SKSamplingOptions LinearBloomSampling = new(SKFilterMode.Linear, SKMipmapMode.None);

    private SKImageFilter? _cachedFilter;
    private SKImageFilter? _cachedOuterBloomFilter;
    private SKBlender? _cachedInnerBlender;
    private SKBlender? _cachedOuterBlender;
    private float _cachedBlurAmount = float.NaN;
    private float _cachedHalfSigmaX = float.NaN;
    private float _cachedHalfSigmaY = float.NaN;
    private float _cachedQtrSigmaX = float.NaN;
    private float _cachedQtrSigmaY = float.NaN;
    private SKColor _cachedSkColor;
    private bool _cachedHdr;
    private bool _cachedLinearTarget;
    private bool _cachedBypassHdrThreshold;
    private Vector3 _cachedHdrGlowRgb;
    private readonly SKPaint _paint = new();
    private readonly SKPaint _bloomPassPaint = new();

    // Reusable half/quarter-res cascade surfaces for single-pass linear-light HDR bloom.
    private SKSurface? _bloomSrcHalf;
    private SKSurface? _bloomInnerHalf;
    private SKSurface? _bloomOuterQtr;
    private GRContext? _bloomGrContext;
    private int _bloomHalfCapW;
    private int _bloomHalfCapH;
    private int _bloomQtrCapW;
    private int _bloomQtrCapH;
    private SKRuntimeEffectUniforms? _combineUniforms;
    private SKRuntimeEffectChildren? _combineChildren;

    public ICanvasImage? Source { get; set; }
    public float BlurAmount { get; set; } = 3f;
    public Color ShadowColor { get; set; } = Colors.Black;
    public HdrLyricFrameState HdrState { get; set; }
    public float BloomMultiplier { get; set; } = 1f;
    public bool BypassHdrThreshold { get; set; }

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear,
        HdrLyricFrameState idleHdrLift = default)
    {
        if (Source is null || opacity <= 0.0001f) return;

        if (HdrState.IsActive)
        {
            var glowRgb = SkiaHdrSupport.ComputeLinearGlowRgb(ShadowColor, opacity, HdrState, BloomMultiplier);
            if (glowRgb.LengthSquared() <= 1e-8f) return;

            if (!_cachedHdr ||
                _cachedInnerBlender is null ||
                _cachedLinearTarget != HdrState.IsLinearTarget ||
                Vector3.DistanceSquared(glowRgb, _cachedHdrGlowRgb) > 1e-6f)
            {
                _cachedInnerBlender?.Dispose();
                _cachedOuterBlender?.Dispose();
                _cachedOuterBlender = null;
                _cachedInnerBlender = SkiaHdrSupport.CreateLinearBloomBlender(glowRgb, HdrState.IsLinearTarget);
                _cachedHdr = true;
                _cachedLinearTarget = HdrState.IsLinearTarget;
                _cachedHdrGlowRgb = glowRgb;
            }

            if (_cachedInnerBlender is null) return;

            if (destRect is { } dr &&
                dr.Width > 0.5 &&
                dr.Height > 0.5 &&
                TryRenderHdrCascade(canvas, grContext, sourceRect, dr, interpolation))
            {
                return;
            }

            // Fallback path when caller does not supply tight bounds: single SaveLayer pass.
            if (_cachedFilter is null ||
                _cachedBypassHdrThreshold != BypassHdrThreshold ||
                MathF.Abs(BlurAmount - _cachedBlurAmount) > 0.05f)
            {
                _cachedFilter?.Dispose();
                var sigma = SkiaHdrSupport.GetInnerBloomSigma(BlurAmount);
                _cachedFilter = BypassHdrThreshold
                    ? SkiaHdrSupport.CreateHdrDirectBlurFilter(sigma, sigma)
                    : SkiaHdrSupport.CreateHdrBloomBlurFilter(sigma);
                _cachedBlurAmount = BlurAmount;
                _cachedBypassHdrThreshold = BypassHdrThreshold;
            }

            if (_cachedFilter is not null)
                DrawFilterPass(canvas, grContext, _cachedFilter, _cachedInnerBlender, sourceRect, destRect, interpolation);
            return;
        }

        var alpha = (byte)Math.Clamp(MathF.Round(ShadowColor.A * opacity), 0, 255);
        if (alpha == 0) return;

        var skColor = new SKColor(ShadowColor.R, ShadowColor.G, ShadowColor.B, alpha);
        if (_cachedFilter is null ||
            _cachedHdr ||
            MathF.Abs(BlurAmount - _cachedBlurAmount) > 0.001f ||
            skColor != _cachedSkColor)
        {
            ReleaseHdrBloomSurfaces();
            _cachedFilter?.Dispose();
            _cachedOuterBloomFilter?.Dispose();
            _cachedOuterBloomFilter = null;
            _cachedInnerBlender?.Dispose();
            _cachedInnerBlender = null;
            _cachedOuterBlender?.Dispose();
            _cachedOuterBlender = null;
            _cachedHalfSigmaX = _cachedHalfSigmaY = _cachedQtrSigmaX = _cachedQtrSigmaY = float.NaN;
            _cachedFilter = SKImageFilter.CreateDropShadowOnly(0, 0, BlurAmount, BlurAmount, skColor);
            _cachedBlurAmount = BlurAmount;
            _cachedHdr = false;
            _cachedBypassHdrThreshold = false;
            _cachedSkColor = skColor;
        }

        if (_cachedFilter is not null)
            DrawFilterPass(canvas, grContext, _cachedFilter, null, sourceRect, destRect, interpolation);
    }

    private bool TryRenderHdrCascade(
        SKCanvas canvas,
        GRContext? grContext,
        Rect? sourceRect,
        Rect destRect,
        CanvasImageInterpolation interpolation)
    {
        var combineEffect = SkiaHdrSupport.GetBloomCombineEffect();
        if (combineEffect is null) return false;

        var dstSk = new SKRect((float)destRect.X, (float)destRect.Y, (float)destRect.Right, (float)destRect.Bottom);
        var mat = canvas.TotalMatrix;
        var scaleX = MathF.Sqrt(mat.ScaleX * mat.ScaleX + mat.SkewY * mat.SkewY);
        var scaleY = MathF.Sqrt(mat.ScaleY * mat.ScaleY + mat.SkewX * mat.SkewX);
        if (!float.IsFinite(scaleX) || scaleX <= 0.01f) scaleX = 1f;
        if (!float.IsFinite(scaleY) || scaleY <= 0.01f) scaleY = 1f;

        var halfW = Math.Clamp((int)MathF.Ceiling(dstSk.Width * scaleX * 0.5f), 2, 2048);
        var halfH = Math.Clamp((int)MathF.Ceiling(dstSk.Height * scaleY * 0.5f), 2, 2048);
        var qtrW = Math.Max(2, (halfW + 1) / 2);
        var qtrH = Math.Max(2, (halfH + 1) / 2);

        if (!EnsureHdrBloomSurfaces(grContext, halfW, halfH, qtrW, qtrH))
            return false;

        var innerSigmaDip = SkiaHdrSupport.GetInnerBloomSigma(BlurAmount);
        var outerSigmaDip = SkiaHdrSupport.GetOuterBloomSigma(BlurAmount);
        var remOuterDip = MathF.Sqrt(MathF.Max(0.25f, outerSigmaDip * outerSigmaDip - innerSigmaDip * innerSigmaDip));

        var halfScaleX = halfW / dstSk.Width;
        var halfScaleY = halfH / dstSk.Height;
        var qtrScaleX = qtrW / dstSk.Width;
        var qtrScaleY = qtrH / dstSk.Height;

        var innerSigmaX = MathF.Max(0.5f, innerSigmaDip * halfScaleX);
        var innerSigmaY = MathF.Max(0.5f, innerSigmaDip * halfScaleY);
        var outerSigmaX = MathF.Max(0.5f, remOuterDip * qtrScaleX);
        var outerSigmaY = MathF.Max(0.5f, remOuterDip * qtrScaleY);

        if (_cachedFilter is null ||
            _cachedBypassHdrThreshold != BypassHdrThreshold ||
            MathF.Abs(innerSigmaX - _cachedHalfSigmaX) > 0.08f ||
            MathF.Abs(innerSigmaY - _cachedHalfSigmaY) > 0.08f)
        {
            _cachedFilter?.Dispose();
            _cachedFilter = BypassHdrThreshold
                ? SkiaHdrSupport.CreateHdrDirectBlurFilter(innerSigmaX, innerSigmaY)
                : SkiaHdrSupport.CreateHdrBloomBlurFilter(innerSigmaX, innerSigmaY);
            _cachedHalfSigmaX = innerSigmaX;
            _cachedHalfSigmaY = innerSigmaY;
            _cachedBypassHdrThreshold = BypassHdrThreshold;
        }

        if (_cachedOuterBloomFilter is null ||
            MathF.Abs(outerSigmaX - _cachedQtrSigmaX) > 0.08f ||
            MathF.Abs(outerSigmaY - _cachedQtrSigmaY) > 0.08f)
        {
            _cachedOuterBloomFilter?.Dispose();
            _cachedOuterBloomFilter = SkiaHdrSupport.CreateHdrOuterCascadeBlurFilter(outerSigmaX, outerSigmaY);
            _cachedQtrSigmaX = outerSigmaX;
            _cachedQtrSigmaY = outerSigmaY;
        }

        if (_cachedFilter is null || _cachedOuterBloomFilter is null)
            return false;

        // 1. Render source once into half-resolution RgbaF16 scratch surface (4x fewer pixels).
        var sc = _bloomSrcHalf!.Canvas;
        sc.Clear(SKColors.Transparent);
        var scSave = sc.Save();
        try
        {
            sc.ClipRect(new SKRect(0, 0, halfW, halfH));
            sc.Scale(halfScaleX, halfScaleY);
            sc.Translate(-dstSk.Left, -dstSk.Top);
            if (sourceRect is { } sr)
            {
                sc.Translate((float)(destRect.X - sr.X), (float)(destRect.Y - sr.Y));
                Source!.RenderTo(sc, grContext, 1f, null, null, interpolation);
            }
            else
            {
                Source!.RenderTo(sc, grContext, 1f, null, destRect, interpolation);
            }
        }
        finally
        {
            sc.RestoreToCount(scSave);
        }

        // 2. Threshold + inner Gaussian blur at half resolution into scalar mask surface.
        using var srcSnap = _bloomSrcHalf.Snapshot();
        if (srcSnap is null) return false;
        var ic = _bloomInnerHalf!.Canvas;
        ic.Clear(SKColors.Transparent);
        var icSave = ic.Save();
        try
        {
            ic.ClipRect(new SKRect(0, 0, halfW, halfH));
            _bloomPassPaint.Reset();
            _bloomPassPaint.ImageFilter = _cachedFilter;
            ic.DrawImage(srcSnap, 0, 0, _bloomPassPaint);
            _bloomPassPaint.ImageFilter = null;
        }
        finally
        {
            ic.RestoreToCount(icSave);
        }

        // 3. Cascaded residual outer Gaussian blur at quarter resolution (16x fewer pixels).
        using var innerSnap = _bloomInnerHalf.Snapshot();
        if (innerSnap is null) return false;
        var oc = _bloomOuterQtr!.Canvas;
        oc.Clear(SKColors.Transparent);
        var ocSave = oc.Save();
        try
        {
            oc.ClipRect(new SKRect(0, 0, qtrW, qtrH));
            _bloomPassPaint.Reset();
            _bloomPassPaint.ImageFilter = _cachedOuterBloomFilter;
            oc.DrawImage(
                innerSnap,
                new SKRect(0, 0, halfW, halfH),
                new SKRect(0, 0, qtrW, qtrH),
                LinearBloomSampling,
                _bloomPassPaint);
            _bloomPassPaint.ImageFilter = null;
        }
        finally
        {
            oc.RestoreToCount(ocSave);
        }

        // 4. Composite inner + outer mask onto main HDR surface with a SINGLE strict linear-light SKBlender draw (no SaveLayer).
        using var outerSnap = _bloomOuterQtr.Snapshot();
        if (outerSnap is null) return false;
        var innerMat = SKMatrix.CreateScaleTranslation(dstSk.Width / halfW, dstSk.Height / halfH, dstSk.Left, dstSk.Top);
        var outerMat = SKMatrix.CreateScaleTranslation(dstSk.Width / qtrW, dstSk.Height / qtrH, dstSk.Left, dstSk.Top);
        using var innerSh = innerSnap.ToShader(SKShaderTileMode.Decal, SKShaderTileMode.Decal, LinearBloomSampling, innerMat);
        using var outerSh = outerSnap.ToShader(SKShaderTileMode.Decal, SKShaderTileMode.Decal, LinearBloomSampling, outerMat);
        if (innerSh is null || outerSh is null) return false;

        _combineUniforms ??= new SKRuntimeEffectUniforms(combineEffect);
        _combineUniforms["outerWeight"] = OuterBloomWeight;
        _combineChildren ??= new SKRuntimeEffectChildren(combineEffect);
        _combineChildren["innerMask"] = innerSh;
        _combineChildren["outerMask"] = outerSh;
        using var combinedShader = combineEffect.ToShader(_combineUniforms, _combineChildren);
        _combineChildren["innerMask"] = null;
        _combineChildren["outerMask"] = null;
        if (combinedShader is null) return false;

        _paint.Reset();
        _paint.Shader = combinedShader;
        _paint.Blender = _cachedInnerBlender;
        canvas.DrawRect(dstSk, _paint);
        _paint.Shader = null;
        _paint.Blender = null;
        return true;
    }

    private bool EnsureHdrBloomSurfaces(GRContext? grContext, int halfW, int halfH, int qtrW, int qtrH)
    {
        var contextChanged = !ReferenceEquals(_bloomGrContext, grContext);
        var needHalf = contextChanged ||
                       _bloomSrcHalf is null ||
                       _bloomInnerHalf is null ||
                       halfW > _bloomHalfCapW ||
                       halfH > _bloomHalfCapH ||
                       _bloomHalfCapW > halfW * 2 + 128 ||
                       _bloomHalfCapH > halfH * 2 + 128;
        var needQtr = contextChanged ||
                      _bloomOuterQtr is null ||
                      qtrW > _bloomQtrCapW ||
                      qtrH > _bloomQtrCapH ||
                      _bloomQtrCapW > qtrW * 2 + 128 ||
                      _bloomQtrCapH > qtrH * 2 + 128;

        if (!needHalf && !needQtr)
            return true;

        _bloomGrContext = grContext;

        if (needHalf)
        {
            _bloomSrcHalf?.Dispose();
            _bloomInnerHalf?.Dispose();
            var capW = RoundUp64(halfW);
            var capH = RoundUp64(halfH);
            var srcInfo = new SKImageInfo(capW, capH, SKColorType.RgbaF16, SKAlphaType.Premul);
            var maskInfo = new SKImageInfo(capW, capH, SKColorType.Rgba8888, SKAlphaType.Premul);
            _bloomSrcHalf = grContext is not null
                ? SKSurface.Create(grContext, true, srcInfo) ?? SKSurface.Create(srcInfo)
                : SKSurface.Create(srcInfo);
            _bloomInnerHalf = grContext is not null
                ? SKSurface.Create(grContext, true, maskInfo) ?? SKSurface.Create(maskInfo)
                : SKSurface.Create(maskInfo);
            _bloomHalfCapW = capW;
            _bloomHalfCapH = capH;
        }

        if (needQtr)
        {
            _bloomOuterQtr?.Dispose();
            var capW = RoundUp64(qtrW);
            var capH = RoundUp64(qtrH);
            var maskInfo = new SKImageInfo(capW, capH, SKColorType.Rgba8888, SKAlphaType.Premul);
            _bloomOuterQtr = grContext is not null
                ? SKSurface.Create(grContext, true, maskInfo) ?? SKSurface.Create(maskInfo)
                : SKSurface.Create(maskInfo);
            _bloomQtrCapW = capW;
            _bloomQtrCapH = capH;
        }

        return _bloomSrcHalf is not null && _bloomInnerHalf is not null && _bloomOuterQtr is not null;
    }

    private static int RoundUp64(int value) => ((Math.Max(1, value) + 63) / 64) * 64;

    private void ReleaseHdrBloomSurfaces()
    {
        _bloomSrcHalf?.Dispose();
        _bloomSrcHalf = null;
        _bloomInnerHalf?.Dispose();
        _bloomInnerHalf = null;
        _bloomOuterQtr?.Dispose();
        _bloomOuterQtr = null;
        _bloomGrContext = null;
        _bloomHalfCapW = _bloomHalfCapH = _bloomQtrCapW = _bloomQtrCapH = 0;
    }

    private void DrawFilterPass(
        SKCanvas canvas,
        GRContext? grContext,
        SKImageFilter filter,
        SKBlender? blender,
        Rect? sourceRect,
        Rect? destRect,
        CanvasImageInterpolation interpolation)
    {
        _paint.Reset();
        _paint.ImageFilter = filter;
        if (blender is not null)
            _paint.Blender = blender;
        else
            _paint.BlendMode = SKBlendMode.SrcOver;

        var save = canvas.Save();
        try
        {
            if (destRect is { } dr && sourceRect is { } sr)
            {
                var dstSk = new SKRect((float)dr.X, (float)dr.Y, (float)dr.Right, (float)dr.Bottom);
                canvas.SaveLayer(dstSk, _paint);
                canvas.Translate((float)(dr.X - sr.X), (float)(dr.Y - sr.Y));
                Source!.RenderTo(canvas, grContext, 1f, null, null, interpolation);
                canvas.Restore();
            }
            else if (destRect is { } drOnly)
            {
                var dstSk = new SKRect((float)drOnly.X, (float)drOnly.Y, (float)drOnly.Right, (float)drOnly.Bottom);
                canvas.SaveLayer(dstSk, _paint);
                Source!.RenderTo(canvas, grContext, 1f, sourceRect, destRect, interpolation);
                canvas.Restore();
            }
            else
            {
                canvas.SaveLayer(_paint);
                Source!.RenderTo(canvas, grContext, 1f, sourceRect, destRect, interpolation);
                canvas.Restore();
            }
        }
        finally
        {
            _paint.ImageFilter = null;
            _paint.Blender = null;
            canvas.RestoreToCount(save);
        }
    }

    public void Dispose()
    {
        Source = null;
        _paint.ImageFilter = null;
        _paint.Blender = null;
        _paint.Shader = null;
        _bloomPassPaint.ImageFilter = null;
        ReleaseHdrBloomSurfaces();
        _cachedFilter?.Dispose();
        _cachedFilter = null;
        _cachedOuterBloomFilter?.Dispose();
        _cachedOuterBloomFilter = null;
        _cachedInnerBlender?.Dispose();
        _cachedInnerBlender = null;
        _cachedOuterBlender?.Dispose();
        _cachedOuterBlender = null;
        _combineUniforms?.Dispose();
        _combineUniforms = null;
        _combineChildren?.Dispose();
        _combineChildren = null;
        _paint.Dispose();
        _bloomPassPaint.Dispose();
    }
}

public sealed class Transform2DEffect : ICanvasImage
{
    public ICanvasImage? Source { get; set; }
    public Matrix3x2 TransformMatrix { get; set; } = Matrix3x2.Identity;

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear,
        HdrLyricFrameState idleHdrLift = default)
    {
        if (Source is null || opacity <= 0.0001f) return;
        var save = canvas.Save();
        try
        {
            if (destRect is { } dr && sourceRect is { } sr)
            {
                canvas.ClipRect(new SKRect((float)dr.X, (float)dr.Y, (float)dr.Right, (float)dr.Bottom));
                canvas.Translate((float)(dr.X - sr.X), (float)(dr.Y - sr.Y));
            }
            var m = TransformMatrix;
            var sk = new SKMatrix(m.M11, m.M21, m.M31, m.M12, m.M22, m.M32, 0, 0, 1);
            canvas.Concat(in sk);
            Source.RenderTo(canvas, grContext, opacity, null, null, interpolation, idleHdrLift);
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    public void Dispose()
    {
        Source = null;
    }
}

public sealed class Transform3DEffect : ICanvasImage
{
    public ICanvasImage? Source { get; set; }
    public Matrix4x4 TransformMatrix { get; set; } = Matrix4x4.Identity;

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear,
        HdrLyricFrameState idleHdrLift = default)
    {
        if (Source is null || opacity <= 0.0001f) return;
        var save = canvas.Save();
        try
        {
            if (destRect is { } dr && sourceRect is { } sr)
            {
                canvas.Translate((float)(dr.X - sr.X), (float)(dr.Y - sr.Y));
            }
            var m = TransformMatrix;
            // Row-vector [x, y, 0, 1] * M projected onto 2D plane -> SKMatrix 3x3 homography.
            var sk = new SKMatrix(
                m.M11, m.M21, m.M41,
                m.M12, m.M22, m.M42,
                m.M14, m.M24, m.M44);
            canvas.Concat(in sk);
            // Preserve local source bounds so nested effects (e.g. GaussianBlurEffect) allocate a tight SaveLayer.
            if (sourceRect is { } localBounds)
                Source.RenderTo(canvas, grContext, opacity, localBounds, localBounds, interpolation, idleHdrLift);
            else
                Source.RenderTo(canvas, grContext, opacity, null, null, interpolation, idleHdrLift);
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    public void Dispose()
    {
        Source = null;
    }
}

public sealed class CrossFadeEffect : ICanvasImage
{
    public ICanvasImage? Source1 { get; set; }
    public ICanvasImage? Source2 { get; set; }
    public float CrossFade { get; set; } = 0.5f;

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear,
        HdrLyricFrameState idleHdrLift = default)
    {
        if (opacity <= 0.0001f) return;
        var mix = Math.Clamp(CrossFade, 0f, 1f);
        var w1 = opacity * (1f - mix);
        var w2 = opacity * mix;
        if (Source1 is not null && w1 > 0.0001f)
            Source1.RenderTo(canvas, grContext, w1, sourceRect, destRect, interpolation, idleHdrLift);
        if (Source2 is not null && w2 > 0.0001f)
            Source2.RenderTo(canvas, grContext, w2, sourceRect, destRect, interpolation, idleHdrLift);
    }

    public void Dispose()
    {
        Source1 = null;
        Source2 = null;
    }
}

public sealed class OpacityEffect : ICanvasImage
{
    public ICanvasImage? Source { get; set; }
    public float Opacity { get; set; } = 1f;

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear,
        HdrLyricFrameState idleHdrLift = default)
    {
        Source?.RenderTo(canvas, grContext, opacity * Opacity, sourceRect, destRect, interpolation, idleHdrLift);
    }

    public void Dispose() => Source = null;
}

public sealed class CropEffect : ICanvasImage
{
    public ICanvasImage? Source { get; set; }
    public Rect SourceRectangle { get; set; }
    public EffectBorderMode BorderMode { get; set; } = EffectBorderMode.Soft;

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear,
        HdrLyricFrameState idleHdrLift = default)
    {
        if (Source is null || opacity <= 0.0001f) return;
        var save = canvas.Save();
        try
        {
            canvas.ClipRect(new SKRect(
                (float)SourceRectangle.X, (float)SourceRectangle.Y,
                (float)SourceRectangle.Right, (float)SourceRectangle.Bottom));
            Source.RenderTo(canvas, grContext, opacity, sourceRect, destRect, interpolation, idleHdrLift);
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    public void Dispose() => Source = null;
}

public sealed class ColorMatrixEffect : ICanvasImage
{
    public ICanvasImage? Source { get; set; }
    public Matrix5x4 ColorMatrix { get; set; }

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear,
        HdrLyricFrameState idleHdrLift = default)
    {
        if (Source is null || opacity <= 0.0001f) return;
        var m = ColorMatrix;
        var mat = new float[20]
        {
            m.M11, m.M21, m.M31, m.M41, m.M51,
            m.M12, m.M22, m.M32, m.M42, m.M52,
            m.M13, m.M23, m.M33, m.M43, m.M53,
            m.M14, m.M24, m.M34, m.M44, m.M54
        };
        using var cf = SKColorFilter.CreateColorMatrix(mat);
        using var paint = new SKPaint
        {
            ColorFilter = cf,
            Color = new SKColor(255, 255, 255, (byte)Math.Clamp(MathF.Round(opacity * 255f), 0, 255))
        };
        canvas.SaveLayer(paint);
        Source.RenderTo(canvas, grContext, 1f, sourceRect, destRect, interpolation);
        canvas.Restore();
    }

    public void Dispose() => Source = null;
}

public sealed class VignetteEffect : ICanvasImage
{
    public ICanvasImage? Source { get; set; }
    public float Amount { get; set; }
    public float Curve { get; set; } = 1f;
    public Color Color { get; set; } = Colors.Black;

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear,
        HdrLyricFrameState idleHdrLift = default)
    {
        Source?.RenderTo(canvas, grContext, opacity, sourceRect, destRect, interpolation, idleHdrLift);
    }

    public void Dispose() => Source = null;
}

public sealed class CanvasPathBuilder : IDisposable
{
    internal SKPath Path { get; } = new();

    public CanvasPathBuilder(ICanvasResourceCreator _)
    {
    }

    public void BeginFigure(Vector2 startPoint) => Path.MoveTo(startPoint.X, startPoint.Y);
    public void AddLine(Vector2 endPoint) => Path.LineTo(endPoint.X, endPoint.Y);

    public void AddCubicBezier(Vector2 controlPoint1, Vector2 controlPoint2, Vector2 endPoint) =>
        Path.CubicTo(controlPoint1.X, controlPoint1.Y, controlPoint2.X, controlPoint2.Y, endPoint.X, endPoint.Y);

    public void EndFigure(CanvasFigureLoop loop)
    {
        if (loop == CanvasFigureLoop.Closed) Path.Close();
    }

    public void Dispose() => Path.Dispose();
}

public sealed class CanvasGeometry : IDisposable
{
    internal SKPath Path { get; }

    internal CanvasGeometry(SKPath path)
    {
        Path = path;
    }

    public static CanvasGeometry CreatePath(CanvasPathBuilder builder)
    {
        return new CanvasGeometry(new SKPath(builder.Path));
    }

    public static CanvasGeometry CreateRectangle(ICanvasResourceCreator _, float x, float y, float width, float height)
    {
        var path = new SKPath();
        path.AddRect(new SKRect(x, y, x + width, y + height));
        return new CanvasGeometry(path);
    }

    public static CanvasGeometry CreateRectangle(ICanvasResourceCreator creator, Rect rect) =>
        CreateRectangle(creator, (float)rect.X, (float)rect.Y, (float)rect.Width, (float)rect.Height);

    public static CanvasGeometry CreateGroup(ICanvasResourceCreator _, CanvasGeometry[] geometries)
    {
        var path = new SKPath();
        foreach (var g in geometries)
            path.AddPath(g.Path);
        return new CanvasGeometry(path);
    }

    public static CanvasGeometry CreateText(CanvasTextLayout layout)
    {
        return new CanvasGeometry(layout.CreateOutlinePath());
    }

    public CanvasGeometry CombineWith(CanvasGeometry other, Matrix3x2 transform, CanvasGeometryCombine combine)
    {
        var op = combine switch
        {
            CanvasGeometryCombine.Union => SKPathOp.Union,
            CanvasGeometryCombine.Intersect => SKPathOp.Intersect,
            CanvasGeometryCombine.Xor => SKPathOp.Xor,
            CanvasGeometryCombine.Exclude => SKPathOp.Difference,
            _ => SKPathOp.Union
        };
        using var rhs = new SKPath(other.Path);
        if (transform != Matrix3x2.Identity)
        {
            var sk = new SKMatrix(transform.M11, transform.M21, transform.M31, transform.M12, transform.M22, transform.M32, 0, 0, 1);
            rhs.Transform(sk);
        }
        var combined = Path.Op(rhs, op) ?? new SKPath();
        return new CanvasGeometry(combined);
    }

    public void Dispose() => Path.Dispose();
}
