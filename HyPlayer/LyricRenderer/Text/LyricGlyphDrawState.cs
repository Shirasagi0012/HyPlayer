#nullable enable

using HyPlayer.LyricRenderer.Skia;
using System.Numerics;

namespace HyPlayer.LyricRenderer.Text;

/// <summary>Only the shaped run needed by DrawGlyphRun.</summary>
public struct LyricGlyphDrawState
{
    public CanvasFontFace FontFace;
    public float FontSize;
    public CanvasGlyph[] Glyphs;
    public Vector2 Origin;
    public bool IsSideways;
    public uint BidiLevel;
    public CanvasTextMeasuringMode MeasuringMode;
}
