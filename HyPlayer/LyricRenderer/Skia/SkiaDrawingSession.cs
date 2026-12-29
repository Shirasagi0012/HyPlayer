#nullable enable
using System;
using System.Numerics;
using Avalonia;
using Avalonia.Media;
using SkiaSharp;

namespace HyPlayer.LyricRenderer.Skia;

public sealed class CanvasDrawingSession : ICanvasResourceCreator, IDisposable
{
    private readonly SKCanvas _canvas;
    private readonly Action? _onDispose;
    private readonly SKMatrix _baseMatrix;
    private readonly bool _isCommandList;
    private Matrix3x2 _transform = Matrix3x2.Identity;
    private bool _disposed;

    public CanvasDrawingSession(
        SKCanvas canvas,
        CanvasDevice device,
        float dpi = 96f,
        Action? onDispose = null,
        bool isCommandList = false,
        HdrSurfaceContext hdrSurface = default,
        SKSurface? skSurface = null)
    {
        _canvas = canvas ?? throw new ArgumentNullException(nameof(canvas));
        Device = device ?? throw new ArgumentNullException(nameof(device));
        Dpi = dpi <= 0 ? 96f : dpi;
        _onDispose = onDispose;
        _isCommandList = isCommandList;
        HdrSurface = hdrSurface;
        SkSurface = skSurface;
        _baseMatrix = _canvas.TotalMatrix;
    }

    public CanvasDevice Device { get; }
    public float Dpi { get; }
    public SKCanvas SkCanvas => _canvas;
    public SKSurface? SkSurface { get; }
    public GRContext? GrContext => Device.GrContext;
    public HdrSurfaceContext HdrSurface { get; }
    public bool IsCommandList => _isCommandList;

    public Matrix3x2 Transform
    {
        get => _transform;
        set
        {
            _transform = value;
            var m = new SKMatrix(
                value.M11, value.M21, value.M31,
                value.M12, value.M22, value.M32,
                0, 0, 1);
            var combined = _baseMatrix.PreConcat(m);
            _canvas.SetMatrix(in combined);
        }
    }

    public void Clear(Color color)
    {
        if (_isCommandList)
        {
            // A recorded SKPicture (CanvasCommandList) starts empty/transparent.
            // Recording SKCanvas.Clear(Transparent) would replay SKBlendMode.Src onto
            // the target surface during DrawImage and erase/whiten pixels behind it.
            if (color.A == 0) return;
        }

        _canvas.Clear(color.A == 0 ? SKColors.Transparent : ToSKColor(color));
    }

    [ThreadStatic]
    private static SKPaint? _sharedPaint;

    private static SKPaint GetScratchPaint(SKPaintStyle style = SKPaintStyle.Fill)
    {
        var paint = _sharedPaint ??= new SKPaint();
        paint.Reset();
        paint.IsAntialias = true;
        paint.Style = style;
        return paint;
    }

    public void FillRectangle(float x, float y, float width, float height, Color color)
    {
        var paint = GetScratchPaint(SKPaintStyle.Fill);
        paint.Color = ToSKColor(color);
        _canvas.DrawRect(x, y, width, height, paint);
    }

    public void FillRectangle(Rect rect, Color color) =>
        FillRectangle((float)rect.X, (float)rect.Y, (float)rect.Width, (float)rect.Height, color);

    public void DrawRectangle(float x, float y, float width, float height, Color color, float strokeWidth = 1f)
    {
        var paint = GetScratchPaint(SKPaintStyle.Stroke);
        paint.StrokeWidth = strokeWidth;
        paint.Color = ToSKColor(color);
        _canvas.DrawRect(x, y, width, height, paint);
    }

    public void FillRoundedRectangle(float x, float y, float width, float height, float radiusX, float radiusY, Color color)
    {
        var paint = GetScratchPaint(SKPaintStyle.Fill);
        paint.Color = ToSKColor(color);
        _canvas.DrawRoundRect(new SKRect(x, y, x + width, y + height), radiusX, radiusY, paint);
    }

    public void FillRoundedRectangle(Rect rect, float radiusX, float radiusY, Color color) =>
        FillRoundedRectangle((float)rect.X, (float)rect.Y, (float)rect.Width, (float)rect.Height, radiusX, radiusY, color);

    public void FillRoundedRectangle(Rect rect, float radiusX, float radiusY, ICanvasBrush brush)
    {
        var paint = GetScratchPaint(SKPaintStyle.Fill);
        brush.ApplyToPaint(paint);
        _canvas.DrawRoundRect(new SKRect((float)rect.X, (float)rect.Y, (float)rect.Right, (float)rect.Bottom), radiusX, radiusY, paint);
    }

    public void FillRoundedRectangleHdr(Rect rect, float radiusX, float radiusY, Vector4 premul)
    {
        var paint = SkiaHdrSupport.GetSharedPremulPaint(premul, SKPaintStyle.Fill);
        if (paint is null) return;
        _canvas.DrawRoundRect(new SKRect((float)rect.X, (float)rect.Y, (float)rect.Right, (float)rect.Bottom), radiusX, radiusY, paint);
    }

    public void DrawLine(float x0, float y0, float x1, float y1, Color color, float strokeWidth = 1f)
    {
        var paint = GetScratchPaint(SKPaintStyle.Stroke);
        paint.StrokeWidth = strokeWidth;
        paint.Color = ToSKColor(color);
        _canvas.DrawLine(x0, y0, x1, y1, paint);
    }

    public void DrawLineHdr(float x0, float y0, float x1, float y1, Vector4 premul, float strokeWidth = 1f)
    {
        var paint = SkiaHdrSupport.GetSharedPremulPaint(premul, SKPaintStyle.Stroke, strokeWidth);
        if (paint is null) return;
        _canvas.DrawLine(x0, y0, x1, y1, paint);
    }

    public void DrawText(string text, float x, float y, Color color)
    {
        if (string.IsNullOrEmpty(text)) return;
        var face = CanvasFontFace.Resolve(null, FontWeight.Normal, FontStyle.Normal);
        var font = face.GetCachedSkFont(13f);
        var paint = GetScratchPaint(SKPaintStyle.Fill);
        paint.Color = ToSKColor(color);
        _canvas.DrawText(text, x, y - font.Metrics.Ascent, font, paint);
    }

    public void DrawTextLayout(CanvasTextLayout layout, float x, float y, Color color)
    {
        var paint = GetScratchPaint(SKPaintStyle.Fill);
        paint.Color = ToSKColor(color);
        layout.Draw(_canvas, x, y, paint);
    }

    public void DrawTextLayoutHdr(CanvasTextLayout layout, float x, float y, Vector4 premul)
    {
        var paint = SkiaHdrSupport.GetSharedPremulPaint(premul, SKPaintStyle.Fill);
        if (paint is null) return;
        layout.Draw(_canvas, x, y, paint);
    }

    public void DrawGlyphRun(
        Vector2 origin,
        CanvasFontFace fontFace,
        float fontSize,
        ReadOnlySpan<CanvasGlyph> glyphs,
        bool isSideways,
        uint bidiLevel,
        ICanvasBrush brush,
        CanvasTextMeasuringMode measuringMode)
    {
        if (glyphs.IsEmpty) return;
        var paint = GetScratchPaint(SKPaintStyle.Fill);
        brush.ApplyToPaint(paint);
        CanvasTextLayout.DrawRun(_canvas, fontFace, fontSize, glyphs, origin, paint);
    }

    public void DrawGlyphRunWithShader(
        Vector2 origin,
        CanvasFontFace fontFace,
        float fontSize,
        ReadOnlySpan<CanvasGlyph> glyphs,
        SKShader shader)
    {
        if (glyphs.IsEmpty) return;
        var paint = GetScratchPaint(SKPaintStyle.Fill);
        paint.BlendMode = SKBlendMode.SrcOver;
        paint.Shader = shader;
        CanvasTextLayout.DrawRun(_canvas, fontFace, fontSize, glyphs, origin, paint);
    }

    public void FillGeometry(CanvasGeometry geometry, Color color)
    {
        var paint = GetScratchPaint(SKPaintStyle.Fill);
        paint.Color = ToSKColor(color);
        _canvas.DrawPath(geometry.Path, paint);
    }

    public void DrawImage(ICanvasImage? image)
    {
        image?.RenderTo(_canvas, Device.GrContext, 1f, null, null);
    }

    public void DrawImage(ICanvasImage? image, float x, float y)
    {
        if (image is null) return;
        var save = _canvas.Save();
        try
        {
            _canvas.Translate(x, y);
            image.RenderTo(_canvas, Device.GrContext, 1f, null, null);
        }
        finally
        {
            _canvas.RestoreToCount(save);
        }
    }

    public void DrawImage(ICanvasImage? image, float x, float y, Rect sourceRectangle, float opacity = 1f)
    {
        if (image is null || opacity <= 0.0001f) return;
        var dest = new Rect(x, y, sourceRectangle.Width, sourceRectangle.Height);
        image.RenderTo(_canvas, Device.GrContext, opacity, sourceRectangle, dest);
    }

    public void DrawImage(
        ICanvasImage? image,
        float x,
        float y,
        Rect sourceRectangle,
        float opacity,
        in HdrLyricFrameState idleHdrLift)
    {
        if (image is null || opacity <= 0.0001f) return;
        var dest = new Rect(x, y, sourceRectangle.Width, sourceRectangle.Height);
        image.RenderTo(_canvas, Device.GrContext, opacity, sourceRectangle, dest, CanvasImageInterpolation.Linear, idleHdrLift);
    }

    public void DrawImageWithIdleHdrLift(ICanvasImage? image, float x, float y, in HdrLyricFrameState idleHdrLift)
    {
        if (image is null) return;
        var save = _canvas.Save();
        try
        {
            _canvas.Translate(x, y);
            image.RenderTo(_canvas, Device.GrContext, 1f, null, null, CanvasImageInterpolation.Linear, idleHdrLift);
        }
        finally
        {
            _canvas.RestoreToCount(save);
        }
    }

    public void DrawImage(ICanvasImage? image, Rect destinationRectangle)
    {
        image?.RenderTo(_canvas, Device.GrContext, 1f, null, destinationRectangle);
    }

    public void DrawImage(ICanvasImage? image, Rect destinationRectangle, Rect sourceRectangle, float opacity = 1f,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear)
    {
        image?.RenderTo(_canvas, Device.GrContext, opacity, sourceRectangle, destinationRectangle, interpolation);
    }

    public IDisposable CreateLayer(float opacity)
    {
        var saveCount = _canvas.Save();
        if (opacity < 0.9999f)
            _canvas.SaveLayer(CanvasBitmap.GetSharedImagePaint(opacity));
        return new LayerScope(_canvas, saveCount);
    }

    public IDisposable CreateLayer(float opacity, Rect clipRectangle)
    {
        var saveCount = _canvas.Save();
        var skRect = new SKRect((float)clipRectangle.X, (float)clipRectangle.Y,
            (float)clipRectangle.Right, (float)clipRectangle.Bottom);
        _canvas.ClipRect(skRect);
        if (opacity < 0.9999f)
            _canvas.SaveLayer(skRect, CanvasBitmap.GetSharedImagePaint(opacity));
        return new LayerScope(_canvas, saveCount);
    }

    public static SKColor ToSKColor(Color color) => new(color.R, color.G, color.B, color.A);

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _onDispose?.Invoke();
    }

    private sealed class LayerScope(SKCanvas canvas, int saveCount) : IDisposable
    {
        private bool _disposed;
        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            canvas.RestoreToCount(saveCount);
        }
    }
}
