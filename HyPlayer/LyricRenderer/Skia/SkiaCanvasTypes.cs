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
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear);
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
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear)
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
        canvas.DrawImage(_image, src, dst, sampling, GetSharedImagePaint(opacity));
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
    {
        Device = device;
        Dpi = dpi <= 0 ? 96f : dpi;
        var pixelWidth = Math.Max(1, (int)MathF.Ceiling(widthInDips * Dpi / 96f));
        var pixelHeight = Math.Max(1, (int)MathF.Ceiling(heightInDips * Dpi / 96f));
        PixelWidth = pixelWidth;
        PixelHeight = pixelHeight;
        Size = new Size(widthInDips, heightInDips);
        var info = new SKImageInfo(pixelWidth, pixelHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        _surface = device.GrContext is { } gr
            ? SKSurface.Create(gr, true, info) ?? SKSurface.Create(info)
            : SKSurface.Create(info);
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

    public CanvasDrawingSession CreateDrawingSession()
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
            _surface?.Flush();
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
            _surface.Flush();
        }
    }

    public SKImage? GetSnapshot()
    {
        if (_surface is null) return null;
        return _snapshot ??= _surface.Snapshot();
    }

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear)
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
        canvas.DrawImage(image, src, dst, CanvasBitmap.ToSampling(interpolation), CanvasBitmap.GetSharedImagePaint(opacity));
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

    public CanvasCommandList(ICanvasResourceCreator creator)
    {
        Device = creator.Device;
        Dpi = creator.Dpi;
    }

    public CanvasDevice Device { get; }
    public float Dpi { get; }

    public CanvasDrawingSession CreateDrawingSession()
    {
        _picture?.Dispose();
        _picture = null;
        var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(new SKRect(-16384, -16384, 16384, 16384));
        return new CanvasDrawingSession(canvas, Device, Dpi, () =>
        {
            _picture = recorder.EndRecording();
            recorder.Dispose();
        }, isCommandList: true);
    }

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear)
    {
        if (_picture is null || opacity <= 0.0001f) return;
        var save = canvas.Save();
        try
        {
            if (destRect is { } dr && sourceRect is { } sr)
            {
                canvas.ClipRect(new SKRect((float)dr.X, (float)dr.Y, (float)dr.Right, (float)dr.Bottom));
                canvas.Translate((float)(dr.X - sr.X), (float)(dr.Y - sr.Y));
            }
            else if (destRect is { } dOnly)
            {
                canvas.Translate((float)dOnly.X, (float)dOnly.Y);
            }

            if (opacity < 0.9999f)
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
        _picture?.Dispose();
        _picture = null;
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
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear)
    {
        if (Source is null || opacity <= 0.0001f) return;
        if (BlurAmount <= 0.001f)
        {
            Source.RenderTo(canvas, grContext, opacity, sourceRect, destRect, interpolation);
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

        _paint.ImageFilter = _cachedFilter;
        _paint.Color = new SKColor(255, 255, 255, (byte)Math.Clamp(MathF.Round(opacity * 255f), 0, 255));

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
    private SKImageFilter? _cachedFilter;
    private float _cachedBlurAmount = float.NaN;
    private SKColor _cachedSkColor;
    private readonly SKPaint _paint = new();

    public ICanvasImage? Source { get; set; }
    public float BlurAmount { get; set; } = 3f;
    public Color ShadowColor { get; set; } = Colors.Black;

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear)
    {
        if (Source is null || opacity <= 0.0001f) return;
        var alpha = (byte)Math.Clamp(MathF.Round(ShadowColor.A * opacity), 0, 255);
        if (alpha == 0) return;

        var skColor = new SKColor(ShadowColor.R, ShadowColor.G, ShadowColor.B, alpha);
        if (_cachedFilter is null ||
            MathF.Abs(BlurAmount - _cachedBlurAmount) > 0.001f ||
            skColor != _cachedSkColor)
        {
            _cachedFilter?.Dispose();
            _cachedFilter = SKImageFilter.CreateDropShadowOnly(0, 0, BlurAmount, BlurAmount, skColor);
            _cachedBlurAmount = BlurAmount;
            _cachedSkColor = skColor;
        }

        _paint.ImageFilter = _cachedFilter;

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

public sealed class Transform2DEffect : ICanvasImage
{
    public ICanvasImage? Source { get; set; }
    public Matrix3x2 TransformMatrix { get; set; } = Matrix3x2.Identity;

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear)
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
            Source.RenderTo(canvas, grContext, opacity, null, null, interpolation);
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
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear)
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
                Source.RenderTo(canvas, grContext, opacity, localBounds, localBounds, interpolation);
            else
                Source.RenderTo(canvas, grContext, opacity, null, null, interpolation);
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
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear)
    {
        if (opacity <= 0.0001f) return;
        var mix = Math.Clamp(CrossFade, 0f, 1f);
        var w1 = opacity * (1f - mix);
        var w2 = opacity * mix;
        if (Source1 is not null && w1 > 0.0001f)
            Source1.RenderTo(canvas, grContext, w1, sourceRect, destRect, interpolation);
        if (Source2 is not null && w2 > 0.0001f)
            Source2.RenderTo(canvas, grContext, w2, sourceRect, destRect, interpolation);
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
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear)
    {
        Source?.RenderTo(canvas, grContext, opacity * Opacity, sourceRect, destRect, interpolation);
    }

    public void Dispose() => Source = null;
}

public sealed class CropEffect : ICanvasImage
{
    public ICanvasImage? Source { get; set; }
    public Rect SourceRectangle { get; set; }
    public EffectBorderMode BorderMode { get; set; } = EffectBorderMode.Soft;

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear)
    {
        if (Source is null || opacity <= 0.0001f) return;
        var save = canvas.Save();
        try
        {
            canvas.ClipRect(new SKRect(
                (float)SourceRectangle.X, (float)SourceRectangle.Y,
                (float)SourceRectangle.Right, (float)SourceRectangle.Bottom));
            Source.RenderTo(canvas, grContext, opacity, sourceRect, destRect, interpolation);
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
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear)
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
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear)
    {
        Source?.RenderTo(canvas, grContext, opacity, sourceRect, destRect, interpolation);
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
