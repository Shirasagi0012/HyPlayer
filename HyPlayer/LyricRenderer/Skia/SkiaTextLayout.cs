#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Text;
using Avalonia;
using Avalonia.Media;
using SkiaSharp;

namespace HyPlayer.LyricRenderer.Skia;

public struct CanvasGlyph
{
    public ushort Index;
    public float Advance;
    public float AdvanceOffset;
    public float AscenderOffset;
}

public readonly struct CanvasTextLayoutRegion
{
    public CanvasTextLayoutRegion(int characterIndex, int characterCount, Rect layoutBounds)
    {
        CharacterIndex = characterIndex;
        CharacterCount = characterCount;
        LayoutBounds = layoutBounds;
    }

    public int CharacterIndex { get; }
    public int CharacterCount { get; }
    public Rect LayoutBounds { get; }
}

public interface ICanvasTextInlineObject
{
}

public interface ICanvasTextRenderer
{
    float Dpi { get; }
    bool PixelSnappingDisabled { get; }
    Matrix3x2 Transform { get; }

    void DrawGlyphRun(
        Vector2 point,
        CanvasFontFace fontFace,
        float fontSize,
        CanvasGlyph[] glyphs,
        bool isSideways,
        uint bidiLevel,
        object? brush,
        CanvasTextMeasuringMode measuringMode,
        string localeName,
        string textString,
        int[] clusterMap,
        uint characterIndex,
        CanvasGlyphOrientation glyphOrientation);

    void DrawStrikethrough(
        Vector2 point,
        float strikethroughWidth,
        float strikethroughThickness,
        float strikethroughOffset,
        CanvasTextDirection textDirection,
        object? brush,
        CanvasTextMeasuringMode measuringMode,
        string localeName,
        CanvasGlyphOrientation glyphOrientation);

    void DrawUnderline(
        Vector2 point,
        float underlineWidth,
        float underlineThickness,
        float underlineOffset,
        float runHeight,
        CanvasTextDirection textDirection,
        object? brush,
        CanvasTextMeasuringMode measuringMode,
        string localeName,
        CanvasGlyphOrientation glyphOrientation);

    void DrawInlineObject(
        Vector2 point,
        ICanvasTextInlineObject inlineObject,
        bool isSideways,
        bool isRightToLeft,
        object? brush,
        CanvasGlyphOrientation glyphOrientation);
}

public sealed class CanvasFontFace
{
    private static readonly ConcurrentDictionary<(string Family, int Weight, int Slant), CanvasFontFace> Cache = new();
    private static readonly ConcurrentDictionary<(IntPtr Handle, int Codepoint), CanvasFontFace> FallbackCache = new();
    private static readonly string[] DefaultFallbackFamilies =
    [
        "Microsoft YaHei UI",
        "Noto Sans CJK SC",
        "Noto Sans CJK JP",
        "Noto Sans",
        "WenQuanYi Micro Hei",
        "DejaVu Sans"
    ];

    internal CanvasFontFace(SKTypeface typeface)
    {
        Typeface = typeface;
        using var font = new SKFont(typeface, 100f)
        {
            Edging = SKFontEdging.Antialias,
            Subpixel = true,
            LinearMetrics = true,
            BaselineSnap = false,
            Hinting = SKFontHinting.None
        };
        var m = font.Metrics;
        // DirectWrite Ascent & Descent are positive design-unit metrics.
        Ascent = Math.Max(1f, -m.Ascent);
        Descent = Math.Max(1f, m.Descent);
        LineGap = Math.Max(0f, m.Leading);
    }

    public SKTypeface Typeface { get; }

    // A single coverage channel cannot represent intrinsic colour glyphs.
    private bool? _hasColorGlyphs;
    internal bool HasColorGlyphs => _hasColorGlyphs ??=
        Typeface.GetTableSize(0x434F4C52) > 0 || // COLR
        Typeface.GetTableSize(0x43424454) > 0 || // CBDT
        Typeface.GetTableSize(0x73626978) > 0 || // sbix
        Typeface.GetTableSize(0x53564720) > 0;   // SVG

    public float Ascent { get; }
    public float Descent { get; }
    public float LineGap { get; }

    public static CanvasFontFace Resolve(string? familyName, FontWeight weight, FontStyle style)
    {
        var normalizedFamily = string.IsNullOrWhiteSpace(familyName) ? string.Empty : familyName.Trim();
        var skWeight = (int)weight;
        var skSlant = style switch
        {
            FontStyle.Italic => (int)SKFontStyleSlant.Italic,
            FontStyle.Oblique => (int)SKFontStyleSlant.Oblique,
            _ => (int)SKFontStyleSlant.Upright
        };

        return Cache.GetOrAdd((normalizedFamily, skWeight, skSlant), static key =>
        {
            var skStyle = new SKFontStyle(key.Weight, (int)SKFontStyleWidth.Normal, (SKFontStyleSlant)key.Slant);
            SKTypeface? typeface = null;
            if (!string.IsNullOrEmpty(key.Family))
            {
                typeface = SKTypeface.FromFamilyName(key.Family, skStyle);
                // If Skia fell back to a generic font that doesn't match the requested name, try our CJK-safe defaults.
                if (typeface is not null &&
                    !string.Equals(typeface.FamilyName, key.Family, StringComparison.OrdinalIgnoreCase) &&
                    !typeface.ContainsGlyph('汉'))
                {
                    typeface.Dispose();
                    typeface = null;
                }
            }

            if (typeface is null)
            {
                foreach (var fallback in DefaultFallbackFamilies)
                {
                    var candidate = SKTypeface.FromFamilyName(fallback, skStyle);
                    if (candidate is not null && candidate.ContainsGlyph('汉'))
                    {
                        typeface = candidate;
                        break;
                    }
                    candidate?.Dispose();
                }
            }

            typeface ??= SKTypeface.FromFamilyName(null, skStyle) ?? SKTypeface.Default;
            return new CanvasFontFace(typeface);
        });
    }

    public CanvasFontFace ResolveForRune(Rune rune, FontWeight weight, FontStyle style)
    {
        if (Typeface.GetGlyph(rune.Value) != 0)
            return this;

        return FallbackCache.GetOrAdd((Typeface.Handle, rune.Value), key =>
        {
            var skStyle = new SKFontStyle((int)weight, (int)SKFontStyleWidth.Normal, style switch
            {
                FontStyle.Italic => SKFontStyleSlant.Italic,
                FontStyle.Oblique => SKFontStyleSlant.Oblique,
                _ => SKFontStyleSlant.Upright
            });
            var matched = SKFontManager.Default.MatchCharacter(Typeface.FamilyName, skStyle, null, key.Codepoint)
                          ?? SKFontManager.Default.MatchCharacter(key.Codepoint);
            return matched is not null ? new CanvasFontFace(matched) : this;
        });
    }

    private readonly ConcurrentDictionary<int, SKFont> _fontCache = new();

    public SKFont GetCachedSkFont(float fontSize)
    {
        var key = (int)MathF.Round(Math.Clamp(fontSize, 1f, 512f) * 16f);
        return _fontCache.GetOrAdd(key, static (k, face) => face.CreateSkFont(k / 16f), this);
    }

    public SKFont CreateSkFont(float fontSize) =>
        new(Typeface, fontSize)
        {
            Edging = SKFontEdging.Antialias,
            Subpixel = true,
            LinearMetrics = true,
            BaselineSnap = false,
            Hinting = SKFontHinting.None
        };

    public Rect GetGlyphRunBounds(
        ICanvasResourceCreator _,
        Vector2 origin,
        float fontSize,
        CanvasGlyph[] glyphs,
        bool isSideways,
        uint bidiLevel,
        CanvasTextMeasuringMode measuringMode)
    {
        if (glyphs.Length == 0)
            return new Rect(origin.X, origin.Y, 0, 0);

        using var font = CreateSkFont(fontSize);
        var ids = new ushort[glyphs.Length];
        for (var i = 0; i < glyphs.Length; i++) ids[i] = glyphs[i].Index;
        var bounds = new SKRect[glyphs.Length];
        font.GetGlyphWidths(ids, null, bounds);

        var minX = float.PositiveInfinity;
        var minY = float.PositiveInfinity;
        var maxX = float.NegativeInfinity;
        var maxY = float.NegativeInfinity;
        var x = origin.X;
        var y = origin.Y;
        for (var i = 0; i < glyphs.Length; i++)
        {
            var gx = x + glyphs[i].AdvanceOffset;
            var gy = y - glyphs[i].AscenderOffset;
            var b = bounds[i];
            if (!b.IsEmpty)
            {
                minX = Math.Min(minX, gx + b.Left);
                minY = Math.Min(minY, gy + b.Top);
                maxX = Math.Max(maxX, gx + b.Right);
                maxY = Math.Max(maxY, gy + b.Bottom);
            }
            x += glyphs[i].Advance;
        }

        if (!float.IsFinite(minX) || maxX <= minX || maxY <= minY)
        {
            var m = font.Metrics;
            return new Rect(origin.X, origin.Y + m.Ascent, Math.Max(0, x - origin.X), Math.Max(1, m.Descent - m.Ascent));
        }

        return new Rect(minX, minY, maxX - minX, maxY - minY);
    }
}

public sealed class CanvasTextFormat : IDisposable
{
    public float FontSize { get; set; } = 24f;
    public CanvasHorizontalAlignment HorizontalAlignment { get; set; } = CanvasHorizontalAlignment.Left;
    public CanvasVerticalAlignment VerticalAlignment { get; set; } = CanvasVerticalAlignment.Top;
    public CanvasWordWrapping WordWrapping { get; set; } = CanvasWordWrapping.Wrap;
    public CanvasTextDirection Direction { get; set; } = CanvasTextDirection.LeftToRightThenTopToBottom;
    public CanvasDrawTextOptions Options { get; set; } = CanvasDrawTextOptions.Default;
    public string? FontFamily { get; set; }
    public FontWeight FontWeight { get; set; } = FontWeight.Normal;
    public FontStyle FontStyle { get; set; } = FontStyle.Normal;

    public void Dispose()
    {
    }
}

public sealed class CanvasTextLayout : IDisposable
{
    private sealed record CharCell(
        int CharStart,
        int CharLength,
        CanvasFontFace FontFace,
        CanvasGlyph[] Glyphs,
        float Advance);

    private sealed class VisualRun(
        int lineIndex,
        Vector2 baselineOrigin,
        CanvasFontFace fontFace,
        CanvasGlyph[] glyphs,
        string textString,
        int[] clusterMap,
        int characterIndex,
        float width)
    {
        public int LineIndex { get; } = lineIndex;
        public Vector2 BaselineOrigin { get; } = baselineOrigin;
        public CanvasFontFace FontFace { get; } = fontFace;
        public CanvasGlyph[] Glyphs { get; } = glyphs;
        public string TextString { get; } = textString;
        public int[] ClusterMap { get; } = clusterMap;
        public int CharacterIndex { get; } = characterIndex;
        public float Width { get; } = width;
        public SKTextBlob? CachedBlob;
    }

    private sealed record VisualLineInfo(
        int CharStart,
        int CharEnd,
        float Left,
        float Top,
        float Width,
        float Height,
        float BaselineY,
        List<VisualRun> Runs);

    private readonly string _text;
    private readonly float _fontSize;
    private readonly List<VisualLineInfo> _lines = [];
    internal bool HasColorGlyphs { get; }
    private readonly (int LineIndex, float Left, float Right)[] _charMetrics;

    public CanvasTextLayout(
        ICanvasResourceCreator _,
        string text,
        CanvasTextFormat format,
        float requestedWidth,
        float requestedHeight)
    {
        _text = text ?? string.Empty;
        _fontSize = Math.Max(1f, format.FontSize);
        _charMetrics = new (int, float, float)[_text.Length];

        var baseFace = CanvasFontFace.Resolve(format.FontFamily, format.FontWeight, format.FontStyle);
        using var baseFont = baseFace.CreateSkFont(_fontSize);
        var metrics = baseFont.Metrics;
        var ascent = Math.Max(1f, -metrics.Ascent);
        var descent = Math.Max(1f, metrics.Descent);
        var leading = Math.Max(0f, metrics.Leading);
        var lineHeight = MathF.Ceiling(ascent + descent + leading + _fontSize * 0.14f);

        var maxWidth = format.WordWrapping == CanvasWordWrapping.NoWrap || requestedWidth <= 0 || float.IsInfinity(requestedWidth) || requestedWidth >= 1e7f
            ? float.PositiveInfinity
            : requestedWidth;

        // 1. Split into explicit paragraphs on '\n' and build grapheme cells per paragraph.
        var paragraphs = SplitParagraphs(_text);
        var visualLineRanges = new List<(int Start, int End, List<CharCell> Cells)>();

        foreach (var (pStart, pEnd) in paragraphs)
        {
            var cells = ShapeParagraph(_text, pStart, pEnd, baseFace, _fontSize, format.FontWeight, format.FontStyle);
            if (cells.Count == 0)
            {
                visualLineRanges.Add((pStart, pEnd, cells));
                continue;
            }

            if (float.IsPositiveInfinity(maxWidth))
            {
                visualLineRanges.Add((pStart, pEnd, cells));
                continue;
            }

            WrapCellsIntoLines(cells, maxWidth, format.WordWrapping, visualLineRanges);
        }

        if (visualLineRanges.Count == 0)
        {
            visualLineRanges.Add((0, 0, []));
        }

        // 2. Position visual lines vertically & horizontally and group consecutive cells with the same font into runs.
        var minLeft = float.PositiveInfinity;
        var maxRight = 0f;
        var currentTop = 0f;
        var layoutRefWidth = float.IsFinite(maxWidth) ? maxWidth : 0f;

        if (!float.IsFinite(maxWidth))
        {
            foreach (var (_, _, cells) in visualLineRanges)
            {
                var w = 0f;
                for (var i = 0; i < cells.Count; i++) w += cells[i].Advance;
                layoutRefWidth = Math.Max(layoutRefWidth, w);
            }
        }

        for (var lineIdx = 0; lineIdx < visualLineRanges.Count; lineIdx++)
        {
            var (lStart, lEnd, cells) = visualLineRanges[lineIdx];
            var lineWidth = 0f;
            for (var i = 0; i < cells.Count; i++) lineWidth += cells[i].Advance;

            var lineLeft = format.HorizontalAlignment switch
            {
                CanvasHorizontalAlignment.Center => Math.Max(0f, (layoutRefWidth - lineWidth) * 0.5f),
                CanvasHorizontalAlignment.Right => Math.Max(0f, layoutRefWidth - lineWidth),
                _ => 0f
            };

            var baselineY = currentTop + ascent;
            var runs = BuildRunsForLine(lineIdx, cells, lineLeft, baselineY);
            foreach (var run in runs)
                HasColorGlyphs |= run.FontFace.HasColorGlyphs;
            _lines.Add(new VisualLineInfo(lStart, lEnd, lineLeft, currentTop, lineWidth, lineHeight, baselineY, runs));

            var cursorX = lineLeft;
            for (var i = 0; i < cells.Count; i++)
            {
                var cell = cells[i];
                for (var c = cell.CharStart; c < cell.CharStart + cell.CharLength && c < _charMetrics.Length; c++)
                {
                    _charMetrics[c] = (lineIdx, cursorX, cursorX + cell.Advance);
                }
                cursorX += cell.Advance;
            }

            if (cells.Count > 0 || visualLineRanges.Count == 1)
            {
                minLeft = Math.Min(minLeft, lineLeft);
                maxRight = Math.Max(maxRight, lineLeft + lineWidth);
            }

            currentTop += lineHeight;
        }

        if (!float.IsFinite(minLeft)) minLeft = 0f;
        var totalHeight = Math.Max(lineHeight, currentTop);
        LayoutBounds = new Rect(minLeft, 0, Math.Max(0, maxRight - minLeft), totalHeight);
        DrawBounds = LayoutBounds;
        LineCount = _lines.Count;
    }

    public Rect LayoutBounds { get; }
    public Rect DrawBounds { get; }
    public int LineCount { get; }

    public CanvasTextLayoutRegion[] GetCharacterRegions(int characterPosition, int characterLength)
    {
        if (characterLength <= 0 || _text.Length == 0 || characterPosition >= _text.Length)
            return [];

        var start = Math.Clamp(characterPosition, 0, _text.Length - 1);
        var endExclusive = Math.Clamp(characterPosition + characterLength, start, _text.Length);
        if (endExclusive <= start) return [];

        var regions = new List<CanvasTextLayoutRegion>();
        var i = start;
        while (i < endExclusive)
        {
            if (_text[i] == '\n' || _text[i] == '\r')
            {
                i++;
                continue;
            }

            var lineIdx = _charMetrics[i].LineIndex;
            var segStart = i;
            var left = _charMetrics[i].Left;
            var right = _charMetrics[i].Right;
            i++;
            while (i < endExclusive && _text[i] != '\n' && _text[i] != '\r' && _charMetrics[i].LineIndex == lineIdx)
            {
                left = Math.Min(left, _charMetrics[i].Left);
                right = Math.Max(right, _charMetrics[i].Right);
                i++;
            }

            var line = _lines[Math.Clamp(lineIdx, 0, _lines.Count - 1)];
            regions.Add(new CanvasTextLayoutRegion(
                segStart,
                i - segStart,
                new Rect(left, line.Top, Math.Max(0, right - left), line.Height)));
        }

        return regions.ToArray();
    }

    public void DrawToTextRenderer(ICanvasTextRenderer renderer, float offsetX, float offsetY)
    {
        for (var lineIdx = 0; lineIdx < _lines.Count; lineIdx++)
        {
            var runs = _lines[lineIdx].Runs;
            for (var runIdx = 0; runIdx < runs.Count; runIdx++)
            {
                var run = runs[runIdx];
                renderer.DrawGlyphRun(
                    new Vector2(run.BaselineOrigin.X + offsetX, run.BaselineOrigin.Y + offsetY),
                    run.FontFace,
                    _fontSize,
                    run.Glyphs,
                    isSideways: false,
                    bidiLevel: 0,
                    brush: null,
                    measuringMode: CanvasTextMeasuringMode.Natural,
                    localeName: string.Empty,
                    textString: run.TextString,
                    clusterMap: run.ClusterMap,
                    characterIndex: (uint)run.CharacterIndex,
                    glyphOrientation: CanvasGlyphOrientation.Upright);
            }
        }
    }

    [ThreadStatic]
    private static SKTextBlobBuilder? _sharedBlobBuilder;

    internal void Draw(SKCanvas canvas, float offsetX, float offsetY, SKPaint paint)
    {
        for (var lineIdx = 0; lineIdx < _lines.Count; lineIdx++)
        {
            var runs = _lines[lineIdx].Runs;
            for (var runIdx = 0; runIdx < runs.Count; runIdx++)
            {
                var run = runs[runIdx];
                var blob = run.CachedBlob ??= BuildTextBlob(run.FontFace, _fontSize, run.Glyphs, run.BaselineOrigin);
                if (blob is not null)
                    canvas.DrawText(blob, offsetX, offsetY, paint);
            }
        }
    }

    internal static void DrawRun(SKCanvas canvas, CanvasFontFace fontFace, float fontSize, ReadOnlySpan<CanvasGlyph> glyphs,
        Vector2 origin, SKPaint paint)
    {
        if (glyphs.IsEmpty) return;
        using var blob = BuildTextBlob(fontFace, fontSize, glyphs, origin);
        if (blob is not null)
            canvas.DrawText(blob, 0, 0, paint);
    }

    private static SKTextBlob? BuildTextBlob(CanvasFontFace fontFace, float fontSize, ReadOnlySpan<CanvasGlyph> glyphs, Vector2 origin)
    {
        if (glyphs.IsEmpty) return null;
        var font = fontFace.GetCachedSkFont(fontSize);
        var builder = _sharedBlobBuilder ??= new SKTextBlobBuilder();
        var buffer = builder.AllocatePositionedRun(font, glyphs.Length);
        var glyphSpan = buffer.Glyphs;
        var posSpan = buffer.Positions;
        var x = origin.X;
        var y = origin.Y;
        for (var i = 0; i < glyphs.Length; i++)
        {
            glyphSpan[i] = glyphs[i].Index;
            posSpan[i] = new SKPoint(x + glyphs[i].AdvanceOffset, y - glyphs[i].AscenderOffset);
            x += glyphs[i].Advance;
        }
        return builder.Build();
    }

    internal SKPath CreateOutlinePath()
    {
        var combined = new SKPath();
        for (var lineIdx = 0; lineIdx < _lines.Count; lineIdx++)
        {
            var runs = _lines[lineIdx].Runs;
            for (var runIdx = 0; runIdx < runs.Count; runIdx++)
            {
                var run = runs[runIdx];
                using var font = run.FontFace.CreateSkFont(_fontSize);
                var x = run.BaselineOrigin.X;
                var y = run.BaselineOrigin.Y;
                for (var g = 0; g < run.Glyphs.Length; g++)
                {
                    using var gp = font.GetGlyphPath(run.Glyphs[g].Index);
                    if (gp is not null && !gp.IsEmpty)
                    {
                        combined.AddPath(gp, x + run.Glyphs[g].AdvanceOffset, y - run.Glyphs[g].AscenderOffset);
                    }
                    x += run.Glyphs[g].Advance;
                }
            }
        }
        return combined;
    }

    private static List<(int Start, int End)> SplitParagraphs(string text)
    {
        var result = new List<(int, int)>();
        var start = 0;
        for (var i = 0; i < text.Length; i++)
        {
            if (text[i] == '\n')
            {
                var end = i > start && text[i - 1] == '\r' ? i - 1 : i;
                result.Add((start, end));
                start = i + 1;
            }
        }
        result.Add((start, text.Length));
        return result;
    }

    private static List<CharCell> ShapeParagraph(
        string text,
        int start,
        int end,
        CanvasFontFace baseFace,
        float fontSize,
        FontWeight weight,
        FontStyle style)
    {
        var cells = new List<CharCell>();
        if (end <= start) return cells;

        var fontCache = new Dictionary<CanvasFontFace, SKFont>();
        try
        {
            var slice = text.Substring(start, end - start);
            var starts = StringInfo.ParseCombiningCharacters(slice);
            for (var i = 0; i < starts.Length; i++)
            {
                var relStart = starts[i];
                var relEnd = i + 1 < starts.Length ? starts[i + 1] : slice.Length;
                var elemLen = relEnd - relStart;
                var charStart = start + relStart;
                if (elemLen <= 0) continue;

                Rune.DecodeFromUtf16(slice.AsSpan(relStart, elemLen), out var firstRune, out _);
                var face = baseFace.ResolveForRune(firstRune, weight, style);
                if (!fontCache.TryGetValue(face, out var skFont))
                {
                    skFont = face.CreateSkFont(fontSize);
                    fontCache[face] = skFont;
                }

                var elemSpan = slice.AsSpan(relStart, elemLen);
                var glyphIds = skFont.GetGlyphs(elemSpan);
                var widths = skFont.GetGlyphWidths(glyphIds);
                var glyphs = new CanvasGlyph[glyphIds.Length];
                var totalAdvance = 0f;
                for (var g = 0; g < glyphIds.Length; g++)
                {
                    var adv = float.IsFinite(widths[g]) ? widths[g] : 0f;
                    glyphs[g] = new CanvasGlyph { Index = glyphIds[g], Advance = adv };
                    totalAdvance += adv;
                }

                cells.Add(new CharCell(charStart, elemLen, face, glyphs, totalAdvance));
            }
        }
        finally
        {
            foreach (var f in fontCache.Values) f.Dispose();
        }

        return cells;
    }

    private void WrapCellsIntoLines(
        List<CharCell> cells,
        float maxWidth,
        CanvasWordWrapping wrapping,
        List<(int Start, int End, List<CharCell> Cells)> output)
    {
        var lineCells = new List<CharCell>();
        var lineWidth = 0f;
        var lastBreakCandidate = -1;

        for (var i = 0; i < cells.Count; i++)
        {
            var cell = cells[i];
            var ch = _text[cell.CharStart];
            var isWhitespace = ch is ' ' or '\t' or '　';

            if (lineCells.Count > 0 && lineWidth + cell.Advance > maxWidth && !isWhitespace)
            {
                if (lastBreakCandidate >= 0 && wrapping != CanvasWordWrapping.Character)
                {
                    var splitAt = lastBreakCandidate + 1;
                    var head = lineCells.GetRange(0, splitAt);
                    var tail = lineCells.GetRange(splitAt, lineCells.Count - splitAt);
                    EmitLine(head, output);
                    lineCells = tail;
                    lineWidth = 0f;
                    for (var t = 0; t < lineCells.Count; t++) lineWidth += lineCells[t].Advance;
                    lastBreakCandidate = -1;
                    // Re-check if tail + current still overflows (single huge word).
                    if (lineCells.Count > 0 && lineWidth + cell.Advance > maxWidth)
                    {
                        EmitLine(lineCells, output);
                        lineCells = [];
                        lineWidth = 0f;
                    }
                }
                else
                {
                    EmitLine(lineCells, output);
                    lineCells = [];
                    lineWidth = 0f;
                    lastBreakCandidate = -1;
                }
            }

            lineCells.Add(cell);
            lineWidth += cell.Advance;

            if (CanBreakAfter(ch))
                lastBreakCandidate = lineCells.Count - 1;
        }

        if (lineCells.Count > 0)
            EmitLine(lineCells, output);
    }

    private static void EmitLine(List<CharCell> lineCells, List<(int Start, int End, List<CharCell> Cells)> output)
    {
        // Trim trailing regular space so centered/right lines align naturally.
        var start = lineCells[0].CharStart;
        var last = lineCells[^1];
        output.Add((start, last.CharStart + last.CharLength, lineCells));
    }

    private static bool CanBreakAfter(char ch)
    {
        if (ch is ' ' or '\t' or '　' or '-' or '/' or '—' or '、' or '，' or '。' or '！' or '？' or '；' or '：')
            return true;
        // CJK Unified Ideographs, Hiragana, Katakana, Hangul Syllables, Fullwidth forms.
        return ch is (>= '\u3040' and <= '\u30FF')
            or (>= '\u3400' and <= '\u9FFF')
            or (>= '\uAC00' and <= '\uD7AF')
            or (>= '\uF900' and <= '\uFAFF');
    }

    private List<VisualRun> BuildRunsForLine(int lineIdx, List<CharCell> cells, float lineLeft, float baselineY)
    {
        var runs = new List<VisualRun>();
        if (cells.Count == 0) return runs;

        var cursorX = lineLeft;
        var runStartCell = 0;
        while (runStartCell < cells.Count)
        {
            var face = cells[runStartCell].FontFace;
            var runStartX = cursorX;
            var runEndCell = runStartCell;
            var glyphCount = 0;
            var charLength = 0;
            var runWidth = 0f;

            while (runEndCell < cells.Count && ReferenceEquals(cells[runEndCell].FontFace, face))
            {
                // Keep runs contiguous in source text.
                if (runEndCell > runStartCell &&
                    cells[runEndCell].CharStart != cells[runEndCell - 1].CharStart + cells[runEndCell - 1].CharLength)
                    break;
                glyphCount += cells[runEndCell].Glyphs.Length;
                charLength += cells[runEndCell].CharLength;
                runWidth += cells[runEndCell].Advance;
                runEndCell++;
            }

            var runCharStart = cells[runStartCell].CharStart;
            var runText = _text.Substring(runCharStart, charLength);
            var glyphs = new CanvasGlyph[glyphCount];
            var clusterMap = new int[charLength];
            var gPos = 0;
            var cPos = 0;

            for (var ci = runStartCell; ci < runEndCell; ci++)
            {
                var cell = cells[ci];
                var glyphStartIndex = gPos;
                for (var k = 0; k < cell.CharLength; k++)
                    clusterMap[cPos++] = glyphStartIndex;
                for (var g = 0; g < cell.Glyphs.Length; g++)
                    glyphs[gPos++] = cell.Glyphs[g];
            }

            runs.Add(new VisualRun(
                lineIdx,
                new Vector2(runStartX, baselineY),
                face,
                glyphs,
                runText,
                clusterMap,
                runCharStart,
                runWidth));

            cursorX += runWidth;
            runStartCell = runEndCell;
        }

        return runs;
    }

    public void Dispose()
    {
        for (var i = 0; i < _lines.Count; i++)
        {
            var runs = _lines[i].Runs;
            for (var j = 0; j < runs.Count; j++)
            {
                runs[j].CachedBlob?.Dispose();
                runs[j].CachedBlob = null;
            }
        }
    }
}
