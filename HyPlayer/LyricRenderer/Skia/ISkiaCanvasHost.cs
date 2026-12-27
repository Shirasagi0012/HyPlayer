#nullable enable
using Avalonia;

namespace HyPlayer.LyricRenderer.Skia;

/// <summary>
/// Minimal host contract consumed by SkiaSharp canvas layers, decoupling rendering
/// from Avalonia's <see cref="SkiaCanvasControl"/> so offscreen and desktop-widget
/// surfaces can reuse the exact same layer pipeline.
/// </summary>
public interface ISkiaCanvasHost
{
    CanvasDevice Device { get; }
    float Dpi { get; }
    Size CanvasSize { get; }

    int ConvertDipsToPixels(float dips, CanvasDpiRounding rounding = CanvasDpiRounding.Round);
}
