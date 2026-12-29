#nullable enable

using Avalonia;
using Avalonia.Media;
using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.Abstraction.Render;
using HyPlayer.LyricRenderer.Animator;
using HyPlayer.LyricRenderer.Animator.EaseFunctions;
using HyPlayer.LyricRenderer.Skia;
using HyPlayer.LyricRenderer.Text;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace HyPlayer.LyricRenderer.LyricLineRenderers;

public partial class TextRenderingLyricLine : RenderingLyricLine
{
    private readonly ILyricTextLayouter _layouter;
    private FocusedLyricTextRenderer? _focusedTextRenderer;
    private FocusedLyricTextRenderer FocusedRenderer => _focusedTextRenderer ??= new();
    private float _stableWidth = float.PositiveInfinity;

    internal bool CanVirtualize => _layouter is Win2DLyricTextLayouter;
    internal bool HasLayout => _layout is not null;
    private CanvasCommandList? _idleLineCache;
    private CanvasCommandList? _idleCoverage;
    private Recording? _recording;

    private readonly record struct ContentKey(
        double Time,
        int Phase,
        bool Active,
        float Focus,
        Color Color,
        bool Translation,
        bool Transliteration,
        bool Scan,
        bool SuppressEmphasisGlow,
        float ActiveLineOpacity,
        HdrLyricFrameState HdrState,
        FocusedTextSettings Settings);
    private sealed record Recording(ContentKey Key, CanvasCommandList Image);

    private LyricTextLayoutSnapshot? _layout;
    private int _planFailures;
    private bool _wasActive;
    private bool _tail;
    private float _tailFocus;
    private LyricScalarTransition _focusTransition;

    public TextRenderingLyricLine()
        : this(new Win2DLyricTextLayouter())
    {
    }

    public TextRenderingLyricLine(
        ILyricTextLayouter layouter)
    {
        ArgumentNullException.ThrowIfNull(layouter);
        _layouter = layouter;
    }

    public const float TextPadding = 16;
    public const float LiftAmount = 3;
    private const float FocusFadeDurationMs = 300;

    public string? Text { get; set; }
    public override bool IsTextLine => true;
    internal int LastFrameGlyphRunCount => _focusedTextRenderer?.LastFrameGlyphRunCount ?? 0;
    public List<LyricTextToken> Tokens { get; set; } = [];
    public string? Transliteration { get; set; }
    public string? Translation { get; set; }
    public EaseFunctionBase EaseFunction { get; set; } = new CustomCircleEase { EasingMode = EasingMode.EaseOut };

    protected override bool RenderCore(CanvasDrawingSession session, RenderContext context)
    {
        if (_layout is null) return true;
        if ((IsActive || _tail) && !_layout.NeedsAnimationPlan)
            DrawAnimated(session, _layout, context);
        else
            DrawIdle(session, _layout, context);
        return true;
    }

    protected override void RenderEmphasisGlows(CanvasDrawingSession session, RenderContext context)
    {
        if (_layout is null || _layout.NeedsAnimationPlan) return;
        var focusColor = TypographySelector(static t => t?.FocusingColor, context) ?? _layout.FocusingColor;
        if (IsActive)
            FocusedRenderer.RenderEmphasisGlows(session, _layout, context, focusColor: focusColor);
        else if (_tail)
            FocusedRenderer.RenderEmphasisGlows(session, _layout, context, _tailFocus, focusColor);
    }

    private void DrawAnimated(CanvasDrawingSession session, LyricTextLayoutSnapshot layout, RenderContext context)
    {
        var focusColor = TypographySelector(static t => t?.FocusingColor, context) ?? layout.FocusingColor;
        if (IsActive)
            FocusedRenderer.Render(session, layout, context, focusColor);
        else
            FocusedRenderer.RenderTail(session, layout, context, _tailFocus, focusColor);
    }

    private static void DrawIdle(CanvasDrawingSession session, LyricTextLayoutSnapshot layout, RenderContext? context = null, bool flatten = false)
    {
        var opacity = context?.ActiveLineOpacity ?? 1f;
        var hdr = context?.HdrState ?? HdrLyricFrameState.Inactive;
        if (hdr.IsActive && !flatten)
        {
            if (layout.HasStaticContent) session.DrawImage(layout.StaticPersistCache, 0, 0, layout.SizePixelRect, opacity, hdr);
            var idlePremul = SkiaHdrSupport.ComputeIdlePremul(layout.IdleColor, hdr, opacity);
            if (idlePremul != Vector4.Zero)
                DrawIdleGlyphs(session, layout, idlePremul, context);
            return;
        }

        if (layout.HasStaticContent) session.DrawImage(layout.StaticPersistCache, 0, 0, layout.SizePixelRect, opacity);
        if (context?.EnableTransliteration ?? true)
            DrawLayer(LyricTextLayer.Transliteration, layout.TransliterationLayout, 0, layout.DrawingOffsetY);
        DrawLayer(LyricTextLayer.Lyric, layout.TextLayout, layout.TextRenderActualTop, 0);
        if (context?.EnableTranslation ?? true)
            DrawLayer(LyricTextLayer.Translation, layout.TranslationLayout, layout.TranslationRenderActualTop, 0);

        void DrawLayer(LyricTextLayer layer, CanvasTextLayout? text, float top, float textTop)
        {
            if (text is null) return;
            var size = layout.SizePixelRect;
            // Preserve the existing fractional positioning and bitmap sampling. Integral
            // command-list layers can be drawn straight into the combined idle list.
            if (!flatten || !layout.CanFlatten(top))
            {
                layout.DrawLayerImage(session, layer, top, opacity);
                return;
            }

            using var clip = session.CreateLayer(1, new Rect(size.X, size.Y + top, size.Width, size.Height));
            session.DrawTextLayout(text, layout.DrawOffsetX, top + textTop, layout.IdleColor);
        }
    }

    protected override void PrepareVisual(CanvasDrawingSession session, RenderContext context)
    {
        if (_layout is null) return;
        if (context.IsPlaying && _recording?.Key.Phase == -1) ReleaseRecording();
        var focus = _focusTransition.Update(IsActive ? 1 : 0, context.CurrentLyricTime,
            IsActive ? 0 : FocusFadeDurationMs, context.IsSeek);
        if (IsActive)
        {
            PrepareAnimation(session, _layout);
            return;
        }

        _tailFocus = focus > 0.001f ? focus : 0;
        var tail = _tailFocus > 0 || FocusedLyricTextRenderer.HasActiveEmphasis(_layout, context);
        if (tail && _layout.NeedsAnimationPlan)
        {
            PrepareAnimation(session, _layout);
            // Binding can exclude a provisional group made entirely of whitespace.
            tail = _tailFocus > 0 || FocusedLyricTextRenderer.HasActiveEmphasis(_layout, context);
        }

        if (!tail)
        {
            ReleaseRecording();
            if (_tail) _focusedTextRenderer?.Dispose();
        }
        _tail = tail;
    }

    private void PrepareAnimation(CanvasDrawingSession session, LyricTextLayoutSnapshot layout)
    {
        if (!layout.NeedsAnimationPlan || _planFailures >= 2) return;
        try
        {
            layout.EnsureAnimationPlan(session);
        }
        catch (Exception error)
        {
            // The idle image is already complete. Keep it visible and retry once
            // instead of aborting the entire frame on a deferred shaping failure.
            _planFailures++;
            System.Diagnostics.Debug.WriteLine($"Lyric animation {RuntimeIndex} failed (0x{error.HResult:X8}).");
        }
    }

    private bool TryGetPlaybackPhase(RenderContext context, out int phase)
    {
        phase = 0;
        if (!IsActive || _layout is null) return false;
        var settings = context.Settings.Focused;
        return !_layout.HasRealWords && !settings.InferWords &&
               (!settings.LiftEnabled || settings.UntimedLift == UntimedLiftMode.DoNotLift);
    }

    // Only reuse content on the path which would already record a command list.
    // Scrolling, scale, blur and opacity remain live in the outer line renderer.
    protected override bool TryGetRecordedImage(CanvasDrawingSession session, RenderContext context,
        out ICanvasImage image)
    {
        image = null!;
        if (_layout is null || _layout.NeedsAnimationPlan || (!IsActive && !_tail)) return false;
        var phase = -1;
        if (context.IsPlaying && !TryGetPlaybackPhase(context, out phase))
        {
            ReleaseRecording();
            return false;
        }

        var time = context.IsPlaying ? 0 : context.PreciseLyricTime;
        var focusColor = TypographySelector(static t => t?.FocusingColor, context) ?? _layout.FocusingColor;
        var key = new ContentKey(
            time,
            phase,
            IsActive,
            IsActive ? 1 : _tailFocus,
            focusColor,
            context.EnableTranslation,
            context.EnableTransliteration,
            context.Effects.TransliterationScanning,
            context.SuppressEmphasisGlow,
            context.ActiveLineOpacity,
            context.HdrState,
            context.Settings.Focused);
        if (_recording is null || _recording.Key != key)
        {
            ReleaseRecording();
            var recording = new CanvasCommandList(session);
            try
            {
                RecordContent(session, recording, context);
            }
            catch
            {
                recording.Dispose();
                throw;
            }
            _recording = new Recording(key, recording);
        }

        image = _recording.Image;
        return true;
    }

    private void ReleaseRecording()
    {
        _recording?.Image.Dispose();
        _recording = null;
    }

    protected override bool TryGetStaticSourceImage(
        CanvasDrawingSession session,
        RenderContext context,
        out ICanvasImage image)
    {
        if (_layout is not null && (_layout.NeedsAnimationPlan || (!IsActive && !_tail)))
        {
            image = _idleLineCache ??= CreateIdleLineCache(session, _layout);
            return true;
        }

        image = null!;
        return false;
    }

    private static void DrawIdleGlyphs(CanvasDrawingSession session, LyricTextLayoutSnapshot layout,
        Vector4 premul, RenderContext? context = null)
    {
        if (layout.TransliterationLayout is { } phonetic && (context?.EnableTransliteration ?? true))
            session.DrawTextLayoutHdr(phonetic, layout.DrawOffsetX, layout.DrawingOffsetY, premul);
        session.DrawTextLayoutHdr(layout.TextLayout, layout.DrawOffsetX, layout.TextRenderActualTop, premul);
        if (layout.TranslationLayout is { } translation && (context?.EnableTranslation ?? true))
            session.DrawTextLayoutHdr(translation, layout.DrawOffsetX, layout.TranslationRenderActualTop, premul);
    }

    private protected override bool TryGetIdleCoverage(CanvasDrawingSession session,
        out ICanvasImage coverage, out Color color)
    {
        var layout = _layout;
        if (layout is null || layout.HasStaticContent || layout.TextLayout.HasColorGlyphs ||
            layout.TranslationLayout?.HasColorGlyphs == true || layout.TransliterationLayout?.HasColorGlyphs == true)
        {
            coverage = null!;
            color = default;
            return false;
        }

        if (_idleCoverage is null || _idleCoverage.Dpi != session.Dpi ||
            !ReferenceEquals(_idleCoverage.Device, session.Device))
        {
            var mask = CreateIdleLineCache(session, layout, coverage: true);
            _idleCoverage?.Dispose();
            _idleCoverage = mask;
        }
        coverage = _idleCoverage;
        color = layout.IdleColor;
        return true;
    }

    protected override void OnRenderingChanged(bool rendering)
    {
        if (!rendering) ReleaseVisuals(keepIdle: _layout?.CacheRenderTarget == false);
    }

    private void ReleaseVisuals(bool keepIdle = false)
    {
        ReleaseRecording();
        ReleaseDrawingResources();
        _idleCoverage?.Dispose();
        _idleCoverage = null;
        _focusTransition = default;
        _focusedTextRenderer?.Dispose();
        _focusedTextRenderer = null;
        if (!keepIdle)
        {
            _idleLineCache?.Dispose();
            _idleLineCache = null;
        }
        _layout?.ReleaseTransientImages();
    }

    protected override void OnKeyFrameCore(CanvasDrawingSession session, RenderContext context)
    {
        if (_wasActive && !IsActive)
        {
            if (Hidden) _focusedTextRenderer?.Dispose();
            else _tail = true;
        }
        _wasActive = IsActive;
    }

    public override void OnRenderSizeChanged(CanvasDrawingSession session, RenderContext context)
    {
        if (HiddenOnBlur && !IsActive)
        {
            Hidden = true;
        }

        if (!KeepsLayoutAt(context.ItemWidth - TextPadding)) OnTypographyChanged(session, context);
    }

    internal bool KeepsLayoutAt(float requestedWidth) => requestedWidth >= _stableWidth;

    // Geometry remains valid for rolling, scroll limits and hit testing after eviction.
    internal void MeasureOffscreen(CanvasDrawingSession session, RenderContext context, bool sizeOnly)
    {
        if (sizeOnly && KeepsLayoutAt(context.ItemWidth - TextPadding)) return;
        var size = Win2DLyricTextLayouter.Measure(CreateRequest(session, context));
        RenderingHeight = size.Height;
        RenderingWidth = size.Width;
        _stableWidth = size.StableWidth;
    }

    private LyricTextLayoutRequest CreateRequest(CanvasDrawingSession session, RenderContext context) =>
        new()
        {
            Session = session,
            Context = context,
            Typography = Typography ?? context.PreferTypography,
            Text = Text ?? string.Empty,
            Tokens = Tokens,
            LineStartTime = StartTime,
            LineEndTime = EndTime,
            Translation = Translation,
            Transliteration = Transliteration,
            DeferAnimation = !IsActive && CanVirtualize && LyricLayoutQueue.UsesVirtualization(context),
            HiddenOnBlur = HiddenOnBlur,
            TextPadding = TextPadding,
            LiftAmount = LiftAmount,
            IdleColor = TypographySelector(static t => t?.IdleColor, context)!.Value,
            FocusingColor = TypographySelector(static t => t?.FocusingColor, context)!.Value,
            CanvasHeight = context.ViewHeight,
            Alignment = TypographySelector(static t => t?.Alignment, context)!.Value,
            LyricFontSize = TypographySelector(static t => t?.LyricFontSize, context)!.Value,
            TranslationFontSize = TypographySelector(static t => t?.TranslationFontSize, context)!.Value,
            TransliterationFontSize = TypographySelector(static t => t?.TransliterationFontSize, context)!.Value,
            FontFamily = TypographySelector(static t => t?.Font, context)
        };

    public override void OnTypographyChanged(CanvasDrawingSession session, RenderContext context)
    {
        var replacement = _layouter.CreateLayout(CreateRequest(session, context));

        // In command mode this list replaces separate integral layers. Record once
        // under the layout budget instead of re-recording text on every re-entry.
        CanvasCommandList? idle = null;
        try
        {
            if (!replacement.CacheRenderTarget) idle = CreateIdleLineCache(session, replacement);
        }
        catch
        {
            replacement.Dispose();
            throw;
        }

        ReleaseVisuals();
        _layout?.Dispose();
        _layout = replacement;
        _planFailures = 0;
        _stableWidth = replacement.StableMinimumWidth;
        _idleLineCache = idle;
        RenderingHeight = _layout.RenderingHeight;
        RenderingWidth = _layout.RenderingWidth;
    }

    private static CanvasCommandList CreateIdleLineCache(
        CanvasDrawingSession session,
        LyricTextLayoutSnapshot layout, bool coverage = false)
    {
        var cache = new CanvasCommandList(session);
        try
        {
            using var idleSession = cache.CreateDrawingSession();
            // Use the live HDR shader with unit alpha. A solid white paint
            // produces different antialiasing at the cache boundary.
            if (coverage) DrawIdleGlyphs(idleSession, layout, Vector4.One);
            else DrawIdle(idleSession, layout, flatten: true);
            return cache;
        }
        catch
        {
            cache.Dispose();
            throw;
        }
    }

    internal void EvictLayout()
    {
        ReleaseVisuals();
        _layout?.Dispose();
        _layout = null;
    }

    public override void Dispose() => EvictLayout();
}
