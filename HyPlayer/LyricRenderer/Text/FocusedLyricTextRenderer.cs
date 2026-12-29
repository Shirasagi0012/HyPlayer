#nullable enable
using Avalonia;
using Avalonia.Media;
using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.Skia;
using SkiaSharp;
using System;
using System.Buffers;
using System.Collections.Generic;
using System.Numerics;

namespace HyPlayer.LyricRenderer.Text;

/// <summary>Draws cached glyph runs directly with unified dual-stage acoustic resonance, inverse-speed feathering, and numeric motion.</summary>
public sealed class FocusedLyricTextRenderer : IDisposable
{
    private const double PaceSmoothHalfWindowMs = 140.0;
    private const float SegmentOpenDurationMs = 110f;
    private const float ZeroSpillLocalOpenMs = 90f;
    private const int StackGlyphLimit = 128;

    private CanvasSolidColorBrush? _solid;
    private LyricTextLayoutSnapshot? _brushLayout;
    private Color _solidColor;
    private int _runGlyphCount;
    private CanvasCommandList? _fastGlyphs;
    private CanvasCommandList? _sustainGlyphs;
    private readonly List<SKShader> _maskShaders = [];
    private ShadowEffect? _activeHighlightGlow;
    private ShadowEffect? _sustainResonanceGlow;
    private LyricGlyphCluster? _runFirst;
    private LyricGlyphCluster? _runLast;
    private int _runLength;
    private Color _runColor;
    private Vector4 _runHdrPremul;
    private bool _runUseHdr;
    private Vector2 _runOffset;

    // Frame-local HDR/SDR compositing state and cached SKShaders (dedicated slots prevent per-run thrashing).
    private HdrLyricFrameState _frameHdr;
    private Color _frameFocusColor;
    private float _frameOpacity = 1f;
    private Vector4 _frameIdlePremul;
    private Vector4 _frameFocusPremul;
    private Vector4 _frameHighlightPremul;
    private Vector4 _frameSustainPremul;
    private Vector4 _frameTransFocusPremul;
    private Vector4 _frameTransHighlightPremul;
    private bool _drawingTransliteration;
    private bool _suppressEmphasisGlow;
    private readonly SkiaHdrSupport.ShaderParameters _parameters = new();
    private SKShader? _hdrFocusShader;
    private Vector4 _hdrFocusShaderKey;
    private bool _hasHdrFocusShader;
    private SKShader? _hdrIdleShader;
    private Vector4 _hdrIdleShaderKey;
    private bool _hasHdrIdleShader;
    private SKShader? _hdrTransFocusShader;
    private Vector4 _hdrTransFocusShaderKey;
    private bool _hasHdrTransFocusShader;
    private SKShader? _hdrSolidShader;
    private Vector4 _hdrSolidShaderKey;
    private bool _hasHdrSolidShader;
    private SKShader? _spatialRevealShader;
    private SpatialRevealShaderKey _spatialRevealKey;
    private bool _hasSpatialRevealShader;

    internal int LastFrameGlyphRunCount { get; private set; }

    private readonly record struct SpatialRevealShaderKey(
        float X0,
        float Dir,
        float InvFeather,
        float Gate,
        Vector4 IdlePremul,
        Vector4 LitPremul);

    private readonly record struct LayerPaceState(
        bool HasActiveSegment,
        int ActiveSegmentIndex,
        long ActiveSegmentStartMs,
        long ActiveSegmentEndMs,
        float FeatherDip);

    private enum ClusterRevealKind : byte
    {
        Idle,
        SolidLit,
        SpatialRamp
    }

    private readonly record struct ClusterRevealMask(
        ClusterRevealKind Kind,
        float X0,
        bool Rtl,
        float FeatherDip,
        float Gate);

    /// <summary>Draws all three text layers. Translation remains independent of the scan.</summary>
    public void Render(CanvasDrawingSession session, LyricTextLayoutSnapshot layout, RenderContext context, Color? focusColor = null)
    {
        EnsureBrushes(session, layout);
        BeginFrame(layout, context, focusColor ?? layout.FocusingColor);
        LastFrameGlyphRunCount = 0;
        if (layout.HasStaticContent) DrawPersistCache(session, layout.StaticPersistCache, 0, 0, layout.SizePixelRect);
        var settings = context.Settings.Focused;
        DrawLayer(session, layout, layout.LyricGlyphClusters, layout.LyricVisualLines, layout.LyricPaceLayer,
            context.PreciseLyricTime, settings, false, context.Effects.TransliterationScanning);
        if (context.EnableTransliteration)
            DrawLayer(session, layout, layout.TransliterationGlyphClusters, layout.TransliterationVisualLines,
                layout.TransliterationPaceLayer, context.PreciseLyricTime, settings, true, context.Effects.TransliterationScanning);
        if (context.EnableTranslation)
            DrawTranslation(session, layout);
    }

    /// <summary>
    /// Draws unified dual-band acoustic resonance glows (Stage-1 tight micro-glow + Stage-2 wide sustain bloom)
    /// directly onto the target session so they never nest inside line-level bloom passes.
    /// </summary>
    public void RenderEmphasisGlows(CanvasDrawingSession session, LyricTextLayoutSnapshot layout, RenderContext context, float tailFocus = 1f, Color? focusColor = null)
    {
        var settings = context.Settings.Focused;
        var resonance = settings.LongNoteEmphasis ? layout.Resonance : null;
        var time = context.PreciseLyricTime;
        var effectiveTime = AdjustLineRevealTimeUnclamped(time, layout.StartTimeMs, layout.EndTimeMs, settings.RevealTimeOffsetMs);
        var isTail = tailFocus < 0.9999f;
        var clampedTail = isTail ? Math.Clamp(tailFocus, 0f, 1f) : 1f;
        var useWords = layout.HasRealWords || settings.UntimedHighlight == UntimedHighlightMode.InferWords;
        var wantFastGlow = clampedTail > 0.001f &&
                           useWords &&
                           settings.RevealMode == HighlightRevealMode.RectangleClip &&
                           settings.ActiveHighlightGlow > 0.001f;
        var wantSustainGlow = resonance is not null && resonance.IsActiveAt(effectiveTime, settings);

        if (!wantFastGlow && !wantSustainGlow) return;

        EnsureBrushes(session, layout);
        BeginFrame(layout, context, focusColor ?? layout.FocusingColor);

        var pace = ComputeLayerPaceState(layout.LyricPaceLayer, effectiveTime, settings);
        DrawUnifiedResonanceGlows(session, layout, effectiveTime, time, settings, pace, resonance, clampedTail, isTail);
    }

    private void DrawTranslation(CanvasDrawingSession session, LyricTextLayoutSnapshot layout)
    {
        if (_frameHdr.IsActive && layout.TranslationLayout is not null)
        {
            if (_frameIdlePremul.W > 0.0001f || _frameIdlePremul.X > 0.0001f || _frameIdlePremul.Y > 0.0001f || _frameIdlePremul.Z > 0.0001f)
                session.DrawTextLayoutHdr(layout.TranslationLayout, layout.DrawOffsetX, layout.TranslationRenderActualTop, _frameIdlePremul);
            return;
        }
        if (layout.TranslationLayout is not null)
            DrawPersistCache(session, layout.GetLayerImage(session, LyricTextLayer.Translation), 0, layout.TranslationRenderActualTop, layout.SizePixelRect);
    }

    private void BeginFrame(LyricTextLayoutSnapshot layout, RenderContext context, Color focusColor)
    {
        _frameHdr = context.HdrState;
        _frameFocusColor = focusColor;
        _frameOpacity = context.ActiveLineOpacity;
        _suppressEmphasisGlow = context.SuppressEmphasisGlow;
        var settings = context.Settings.Focused;
        var boost = settings.ActiveHighlightBoost;
        var sustainIntensity = settings.LongNoteEmphasis ? settings.LongNoteIntensity : 0f;
        if (_frameHdr.IsActive)
        {
            _frameIdlePremul = SkiaHdrSupport.ComputeIdlePremul(layout.IdleColor, _frameHdr, _frameOpacity);
            _frameFocusPremul = SkiaHdrSupport.ComputeFocusPremul(focusColor, _frameHdr, _frameOpacity);
            _frameHighlightPremul = SkiaHdrSupport.ComputeActiveHighlightFocusPremul(focusColor, _frameHdr, _frameOpacity, boost);
            _frameSustainPremul = SkiaHdrSupport.ComputeSustainHighlightFocusPremul(focusColor, _frameHdr, _frameOpacity, boost, sustainIntensity);
            // Keep small-font transliteration/romanji noticeably softer in HDR excess than the main lyric
            // so it stays crisp and readable over bright fluid without foggy glow or stealing visual focus.
            var mainBaseLin = HdrLyricFrameState.ExtendedSrgbToLinear(_frameHdr.FocusBaseEncoded);
            var transBaseLin = 1f + (mainBaseLin - 1f) * 0.45f;
            var transHdr = _frameHdr with
            {
                FocusBaseEncoded = HdrLyricFrameState.LinearToExtendedSrgb(transBaseLin),
                FocusBlendAlpha = MathF.Min(1f, _frameHdr.FocusBlendAlpha + (1f - _frameHdr.FocusBlendAlpha) * 0.35f)
            };
            _frameTransFocusPremul = SkiaHdrSupport.ComputeFocusPremul(focusColor, transHdr, _frameOpacity);
            _frameTransHighlightPremul = SkiaHdrSupport.ComputeActiveHighlightFocusPremul(focusColor, transHdr, _frameOpacity, boost * 0.35f);
        }
        else
        {
            _frameIdlePremul = SkiaHdrSupport.ComputeSdrPremul(layout.IdleColor, _frameOpacity);
            _frameFocusPremul = SkiaHdrSupport.ComputeSdrPremul(focusColor, _frameOpacity);
            _frameHighlightPremul = SkiaHdrSupport.ComputeSdrActiveHighlightPremul(focusColor, _frameOpacity, boost);
            _frameSustainPremul = SkiaHdrSupport.ComputeSdrActiveHighlightPremul(focusColor, _frameOpacity, MathF.Min(1f, boost + 0.48f * sustainIntensity));
            _frameTransFocusPremul = _frameFocusPremul;
            _frameTransHighlightPremul = SkiaHdrSupport.ComputeSdrActiveHighlightPremul(focusColor, _frameOpacity, boost * 0.35f);
        }
    }

    private void DrawPersistCache(CanvasDrawingSession session, ICanvasImage? image, float x, float y, Rect rect)
    {
        if (_frameHdr.IsActive)
            session.DrawImage(image, x, y, rect, _frameOpacity, _frameHdr);
        else
            session.DrawImage(image, x, y, rect, _frameOpacity);
    }

    private void EnsureBrushes(CanvasDrawingSession session, LyricTextLayoutSnapshot layout)
    {
        if (ReferenceEquals(layout, _brushLayout)) return;
        Dispose();
        _solid = new CanvasSolidColorBrush(session, layout.IdleColor);
        _solidColor = layout.IdleColor;
        _brushLayout = layout;
    }

    private void DrawLayer(CanvasDrawingSession session, LyricTextLayoutSnapshot layout,
        IReadOnlyList<LyricGlyphCluster> clusters, DirectLyricVisualLine[] lines, DirectLyricPaceLayer paceLayer,
        double time, FocusedTextSettings settings, bool transliteration, bool scanTransliteration)
    {
        var useWords = layout.HasRealWords || settings.UntimedHighlight == UntimedHighlightMode.InferWords;
        var wholeLine = transliteration && (settings.Transliteration == TransliterationProgressMode.WholeLine || !scanTransliteration);
        var resonance = transliteration || !settings.LongNoteEmphasis ? null : layout.Resonance;
        var effectiveTime = AdjustLineRevealTimeUnclamped(time, layout.StartTimeMs, layout.EndTimeMs, settings.RevealTimeOffsetMs);
        var pace = ComputeLayerPaceState(paceLayer, effectiveTime, settings);
        var hasBodyBoost = settings.ActiveHighlightBoost > 0.001f;

        if (!transliteration && !_suppressEmphasisGlow)
        {
            var wantFast = useWords && settings.RevealMode == HighlightRevealMode.RectangleClip && settings.ActiveHighlightGlow > 0.001f;
            var wantSustain = resonance is not null && resonance.IsActiveAt(effectiveTime, settings);
            if (wantFast || wantSustain)
                DrawUnifiedResonanceGlows(session, layout, effectiveTime, time, settings, pace, resonance, 1f, isTail: false);
        }

        var baseTransform = session.Transform;
        var transformed = false;
        _drawingTransliteration = transliteration;
        foreach (var line in lines)
        {
            var timeline = line.Timeline;
            var lineSample = SampleVisualLineReveal(timeline, effectiveTime, pace, settings);
            for (var index = line.Start; index < line.End; index++)
            {
                if (transformed)
                {
                    FlushSolid(session);
                    session.Transform = baseTransform;
                    transformed = false;
                }
                var cluster = clusters[index];
                var tokenIndex = cluster.TokenStartIndex;
                var token = (uint)tokenIndex < (uint)layout.Tokens.Count ? layout.Tokens[tokenIndex] : null;
                var lift = transliteration ? 0 : CalculateLift(cluster, token, layout, time, settings);
                var origin = cluster.BaseState.Origin - new Vector2(0, lift);
                var sustainLight = 0f;
                if (resonance is not null && resonance.TrySample(index, effectiveTime, cluster.BaseState.FontSize, settings, out var res))
                {
                    sustainLight = res.LightEnergy;
                    if (res.HasTransform)
                    {
                        FlushSolid(session);
                        session.Transform = CreateResonanceTransform(cluster, res) * baseTransform;
                        transformed = true;
                    }
                }
                if (wholeLine || !useWords || token is null)
                {
                    var isFocused = wholeLine || settings.UntimedHighlight == UntimedHighlightMode.WholeLine;
                    DrawSolid(session, cluster, origin, isFocused ? _frameFocusColor : layout.IdleColor, isFocused ? 1f : 0f);
                    continue;
                }
                if (settings.RevealMode != HighlightRevealMode.RectangleClip)
                {
                    var progress = GetRevealWordProgress(time, token.StartTime, token.EndTime, settings.RevealTimeOffsetMs);
                    progress = FocusedTextProgress.GetRevealProgress(settings.RevealMode, progress,
                        cluster.TokenClusterIndex, cluster.TokenClusterCount);
                    if (progress <= 0 || progress >= 1)
                    {
                        if (progress >= 1)
                            DrawSolidLit(session, cluster, origin, layout, 0f, sustainLight, settings);
                        else
                            DrawSolid(session, cluster, origin, layout.IdleColor, 0f);
                        continue;
                    }

                    if (_frameHdr.IsActive)
                    {
                        DrawSolid(session, cluster, origin, Blend(layout.IdleColor, _frameFocusColor, progress), progress, 0f, sustainLight);
                        continue;
                    }

                    FlushSolid(session);
                    LastFrameGlyphRunCount += 2;
                    SetSolidColor(layout.IdleColor);
                    _solid!.Opacity = 1 - progress;
                    DrawGlyphRun(session, cluster.BaseState, origin, _solid);
                    SetSolidColor(ComputeSdrLitColor(_frameFocusColor, 0f, sustainLight, settings));
                    _solid.Opacity = progress;
                    DrawGlyphRun(session, cluster.BaseState, origin, _solid);
                    _solid.Opacity = 1;
                    continue;
                }

                var span = timeline.Spans[line.SpanIndexes[index - line.Start]];
                DrawShapeAReveal(session, cluster, origin, layout, timeline, lineSample, span,
                    paceLayer, effectiveTime, pace, hasBodyBoost, sustainLight, settings);
            }
        }
        FlushSolid(session);
        if (transformed) session.Transform = baseTransform;
    }

    private void DrawShapeAReveal(
        CanvasDrawingSession session,
        LyricGlyphCluster cluster,
        Vector2 origin,
        LyricTextLayoutSnapshot layout,
        FocusedLineRevealTimeline timeline,
        in FocusedLineRevealSample lineSample,
        in FocusedLineRevealSpan span,
        DirectLyricPaceLayer paceLayer,
        double effectiveTime,
        in LayerPaceState pace,
        bool hasBodyBoost,
        float sustainLight,
        FocusedTextSettings settings)
    {
        var mask = EvaluateClusterRevealMask(cluster, timeline, lineSample, span, paceLayer, effectiveTime, pace, settings);
        if (mask.Kind == ClusterRevealKind.Idle)
        {
            DrawSolid(session, cluster, origin, layout.IdleColor, 0f);
            return;
        }

        // Stage-1 fast acoustic energy + Stage-2A sustain light resonance share the exact same
        // reveal mask so neither body lift nor bloom ever spills past the revealed wavefront.
        var fastEnergy = hasBodyBoost ? EvalTokenBaseEnergy(span, effectiveTime, settings) : 0f;
        if (mask.Kind == ClusterRevealKind.SolidLit)
        {
            DrawSolidLit(session, cluster, origin, layout, fastEnergy, sustainLight, settings);
            return;
        }

        DrawSpatialRevealCluster(session, cluster, origin, layout, mask.X0, mask.Rtl, mask.FeatherDip, mask.Gate, fastEnergy, sustainLight, fallbackLit: false);
    }

    private static ClusterRevealMask EvaluateClusterRevealMask(
        LyricGlyphCluster cluster,
        FocusedLineRevealTimeline timeline,
        in FocusedLineRevealSample lineSample,
        in FocusedLineRevealSpan span,
        DirectLyricPaceLayer paceLayer,
        double effectiveTime,
        in LayerPaceState pace,
        FocusedTextSettings settings)
    {
        if (!timeline.IsSpatiallyMonotone)
        {
            var rtlSpan = span.Trailing < span.Leading;
            if (effectiveTime >= span.EndTimeMs)
                return new ClusterRevealMask(ClusterRevealKind.SolidLit, 0f, rtlSpan, 0f, 1f);
            if (effectiveTime < span.StartTimeMs)
                return new ClusterRevealMask(ClusterRevealKind.Idle, 0f, rtlSpan, 0f, 0f);
            var xSpan = timeline.SampleSpan(span, effectiveTime).Position;
            var distSpan = rtlSpan
                ? MathF.Max(span.Leading, span.Trailing) - xSpan
                : xSpan - MathF.Min(span.Leading, span.Trailing);
            var fSpan = MathF.Min(pace.FeatherDip, MathF.Max(0f, distSpan));
            return EvaluateSpatialMaskBounds(cluster, xSpan, rtlSpan, fSpan, 1f);
        }

        var rtl = timeline.IsRightToLeft;
        if (lineSample.Progress <= 0f)
            return new ClusterRevealMask(ClusterRevealKind.Idle, 0f, rtl, 0f, 0f);
        if (lineSample.Progress >= 1f)
            return new ClusterRevealMask(ClusterRevealKind.SolidLit, 0f, rtl, 0f, 1f);

        // Strictly isolate pause-separated segments so pauses never drift or bleed feathering.
        if (settings.PauseFeatherCut && (uint)span.SegmentIndex < (uint)paceLayer.Segments.Length)
        {
            var seg = paceLayer.Segments[span.SegmentIndex];
            if (effectiveTime >= seg.EndTimeMs)
                return new ClusterRevealMask(ClusterRevealKind.SolidLit, 0f, rtl, 0f, 1f);
            if (effectiveTime < seg.StartTimeMs)
                return new ClusterRevealMask(ClusterRevealKind.Idle, 0f, rtl, 0f, 0f);
        }

        // Inside the active continuous singing segment: drive reveal with the segment-smoothed
        // wavefront xNow + inverse-speed FeatherDip so fast<->slow seams glide without snapping.
        var xNow = lineSample.Position;
        var distFromLineStart = rtl ? timeline.Right - xNow : xNow - timeline.Left;
        var f = MathF.Min(pace.FeatherDip, MathF.Max(0f, distFromLineStart));

        if (effectiveTime < span.StartTimeMs)
        {
            if (settings.FeatherSpillLeadMs <= 0.5f)
                return new ClusterRevealMask(ClusterRevealKind.Idle, 0f, rtl, 0f, 0f);
            var waitMs = (float)(span.StartTimeMs - effectiveTime);
            if (waitMs >= settings.FeatherSpillLeadMs)
                return new ClusterRevealMask(ClusterRevealKind.Idle, 0f, rtl, 0f, 0f);
            var timeGate = SmoothStep(settings.FeatherSpillLeadMs, 0f, waitMs);
            return EvaluateSpatialMaskBounds(cluster, xNow, rtl, f, timeGate);
        }

        var gate = 1f;
        if (settings.FeatherSpillLeadMs <= 0.5f)
        {
            var isSegmentHead = settings.PauseFeatherCut &&
                                (uint)span.SegmentIndex < (uint)paceLayer.Segments.Length &&
                                span.StartTimeMs <= paceLayer.Segments[span.SegmentIndex].StartTimeMs;
            if (!isSegmentHead)
            {
                var openDur = MathF.Min(ZeroSpillLocalOpenMs, MathF.Max(25f, (span.EndTimeMs - span.StartTimeMs) * 0.6f));
                gate = SmoothStep(0f, openDur, (float)(effectiveTime - span.StartTimeMs));
                if (gate <= 0.0001f)
                    return new ClusterRevealMask(ClusterRevealKind.Idle, 0f, rtl, 0f, 0f);
            }
        }

        return EvaluateSpatialMaskBounds(cluster, xNow, rtl, f, gate);
    }

    private static ClusterRevealMask EvaluateSpatialMaskBounds(
        LyricGlyphCluster cluster,
        float xNow,
        bool rtl,
        float f,
        float gate)
    {
        var rampEnd = rtl ? xNow - f : xNow + f;
        var rampLeft = MathF.Min(xNow, rampEnd);
        var rampRight = MathF.Max(xNow, rampEnd);

        if (rtl ? cluster.VisualRight <= rampLeft : cluster.VisualLeft >= rampRight)
            return new ClusterRevealMask(ClusterRevealKind.Idle, xNow, rtl, f, 0f);
        if (gate >= 0.9999f && (rtl ? cluster.VisualLeft >= rampRight : cluster.VisualRight <= rampLeft))
            return new ClusterRevealMask(ClusterRevealKind.SolidLit, xNow, rtl, f, 1f);
        return new ClusterRevealMask(ClusterRevealKind.SpatialRamp, xNow, rtl, f, gate);
    }

    private Color ComputeSdrLitColor(Color focusingColor, float fastEnergy, float sustainLight, FocusedTextSettings settings)
    {
        var boostScale = _drawingTransliteration ? settings.ActiveHighlightBoost * 0.35f : settings.ActiveHighlightBoost;
        var sustainScale = _drawingTransliteration || !settings.LongNoteEmphasis ? 0f : 0.48f * settings.LongNoteIntensity;
        var totalBoost = boostScale * Math.Clamp(fastEnergy, 0f, 1f) + sustainScale * Math.Clamp(sustainLight, 0f, 1f);
        return totalBoost <= 0.001f
            ? focusingColor
            : SkiaHdrSupport.ComputeSdrActiveHighlightColor(focusingColor, Math.Clamp(totalBoost, 0f, 1f));
    }

    private Vector4 ComputeLitPremul(float fastEnergy, float sustainLight)
    {
        var activeFocusPremul = _drawingTransliteration ? _frameTransFocusPremul : _frameFocusPremul;
        var activeHighlightPremul = _drawingTransliteration ? _frameTransHighlightPremul : _frameHighlightPremul;
        var lit = activeFocusPremul;
        if (fastEnergy > 0.0001f)
            lit += (activeHighlightPremul - activeFocusPremul) * Math.Clamp(fastEnergy, 0f, 1f);
        if (!_drawingTransliteration && sustainLight > 0.0001f)
            lit += (_frameSustainPremul - activeHighlightPremul) * Math.Clamp(sustainLight, 0f, 1f);
        return lit;
    }

    private void DrawSolidLit(
        CanvasDrawingSession session,
        LyricGlyphCluster cluster,
        Vector2 origin,
        LyricTextLayoutSnapshot layout,
        float fastEnergy,
        float sustainLight,
        FocusedTextSettings settings)
    {
        if (fastEnergy <= 0.001f && sustainLight <= 0.001f)
        {
            DrawSolid(session, cluster, origin, _frameFocusColor, 1f, 0f, 0f);
            return;
        }

        var sdrColor = _frameHdr.IsActive
            ? _frameFocusColor
            : ComputeSdrLitColor(_frameFocusColor, fastEnergy, sustainLight, settings);
        DrawSolid(session, cluster, origin, sdrColor, 1f, fastEnergy, sustainLight);
    }

    private void DrawSpatialRevealCluster(
        CanvasDrawingSession session,
        LyricGlyphCluster cluster,
        Vector2 origin,
        LyricTextLayoutSnapshot layout,
        float xNow,
        bool rtl,
        float featherDip,
        float gate,
        float fastEnergy,
        float sustainLight,
        bool fallbackLit)
    {
        var litPremul = ComputeLitPremul(fastEnergy, sustainLight);
        var dir = rtl ? -1f : 1f;
        var invFeather = featherDip > 0.01f ? 1f / featherDip : 0f;
        var shader = GetOrCreateSpatialRevealShader(xNow, dir, invFeather, gate, _frameIdlePremul, litPremul);
        if (shader is not null)
        {
            FlushSolid(session);
            LastFrameGlyphRunCount++;
            session.DrawGlyphRunWithShader(origin, cluster.BaseState.FontFace, cluster.BaseState.FontSize,
                cluster.BaseState.Glyphs, shader);
            return;
        }

        DrawSolid(session, cluster, origin, fallbackLit ? _frameFocusColor : layout.IdleColor, fallbackLit ? 1f : 0f);
    }

    private void DrawUnifiedResonanceGlows(
        CanvasDrawingSession session,
        LyricTextLayoutSnapshot layout,
        double effectiveTime,
        double time,
        FocusedTextSettings settings,
        in LayerPaceState pace,
        LyricResonancePlan? resonance,
        float tailFocus,
        bool isTail)
    {
        var useWords = layout.HasRealWords || settings.UntimedHighlight == UntimedHighlightMode.InferWords;
        var fastGlowAlpha = Math.Clamp(settings.ActiveHighlightGlow * tailFocus * _frameOpacity, 0f, 1f);
        var wantFastBand = fastGlowAlpha > 0.002f &&
                           useWords &&
                           settings.RevealMode == HighlightRevealMode.RectangleClip;
        var sustainGlowAlpha = Math.Clamp(0.64f * _frameOpacity, 0f, 1f);
        var wantSustainBand = sustainGlowAlpha > 0.002f &&
                              resonance is not null &&
                              settings.LongNoteEmphasis &&
                              settings.LongNoteIntensity > 0.001f;
        if (!wantFastBand && !wantSustainBand) return;

        var clusters = layout.LyricGlyphClusters;
        var lines = layout.LyricVisualLines;
        var paceLayer = layout.LyricPaceLayer;
        var useSpatialMask = settings.RevealMode == HighlightRevealMode.RectangleClip;

        CanvasCommandList? fastGlyphs = null;
        CanvasDrawingSession? fastSession = null;
        var fastMinL = float.PositiveInfinity;
        var fastMinT = float.PositiveInfinity;
        var fastMaxR = float.NegativeInfinity;
        var fastMaxB = float.NegativeInfinity;
        var fastMaxFont = 0f;

        CanvasCommandList? sustainGlyphs = null;
        CanvasDrawingSession? sustainSession = null;
        var sustainMinL = float.PositiveInfinity;
        var sustainMinT = float.PositiveInfinity;
        var sustainMaxR = float.NegativeInfinity;
        var sustainMaxB = float.NegativeInfinity;
        var sustainMaxFont = 0f;
        var maxSustainLight = 0f;

        try
        {
            foreach (var line in lines)
            {
                var timeline = line.Timeline;
                var lineSample = useSpatialMask
                    ? SampleVisualLineReveal(timeline, effectiveTime, pace, settings)
                    : default;
                for (var index = line.Start; index < line.End; index++)
                {
                    var span = timeline.Spans[line.SpanIndexes[index - line.Start]];
                    var fastEnergy = wantFastBand ? EvalTokenBaseEnergy(span, effectiveTime, settings) : 0f;
                    var cluster = clusters[index];
                    LyricResonanceSample res = default;
                    var hasRes = wantSustainBand &&
                                 resonance!.TrySample(index, effectiveTime, cluster.BaseState.FontSize, settings, out res);
                    var sustainLight = hasRes ? res.LightEnergy : 0f;
                    if (fastEnergy <= 0.005f && sustainLight <= 0.005f) continue;

                    ClusterRevealMask mask;
                    if (useSpatialMask)
                    {
                        mask = EvaluateClusterRevealMask(cluster, timeline, lineSample, span, paceLayer, effectiveTime, pace, settings);
                        if (mask.Kind == ClusterRevealKind.Idle) continue;
                    }
                    else
                    {
                        if (effectiveTime < span.StartTimeMs) continue;
                        mask = new ClusterRevealMask(ClusterRevealKind.SolidLit, 0f, false, 0f, 1f);
                    }

                    // Band 1 eases slightly as Band 2 blooms in so the core stays crisp with zero cutoff cliff.
                    var fastStrength = wantFastBand
                        ? Math.Clamp(fastEnergy * (1f - 0.35f * MathF.Min(1f, sustainLight)) * mask.Gate, 0f, 1f)
                        : 0f;
                    var sustainStrength = wantSustainBand
                        ? Math.Clamp(sustainLight * mask.Gate, 0f, 1f)
                        : 0f;
                    if (fastStrength <= 0.005f && sustainStrength <= 0.005f) continue;

                    var tokenIndex = cluster.TokenStartIndex;
                    var token = (uint)tokenIndex < (uint)layout.Tokens.Count ? layout.Tokens[tokenIndex] : null;
                    var lift = isTail && tailFocus <= 0.001f
                        ? 0f
                        : CalculateLift(cluster, token, layout, time, settings) * tailFocus;
                    var origin = cluster.BaseState.Origin - new Vector2(0, lift);
                    var hasTransform = hasRes && res.HasTransform;
                    var xform = hasTransform ? CreateResonanceTransform(cluster, res) : Matrix3x2.Identity;
                    var pad = hasTransform ? cluster.BaseState.FontSize * 0.22f : 0f;
                    var l = MathF.Min(cluster.VisualLeft, cluster.VisualRight) - pad;
                    var r = MathF.Max(cluster.VisualLeft, cluster.VisualRight) + pad;
                    var t = MathF.Min(cluster.VisualTop, cluster.VisualBottom) - lift - pad;
                    var b = MathF.Max(cluster.VisualTop, cluster.VisualBottom) - lift + pad;

                    if (fastStrength > 0.005f)
                    {
                        var shader = CreateRevealMaskGlowShader(mask, fastStrength);
                        if (shader is not null)
                        {
                            _maskShaders.Add(shader);
                            if (fastGlyphs is null)
                            {
                                fastGlyphs = CanvasCommandList.GetReusable(session, ref _fastGlyphs);
                                fastSession = fastGlyphs.CreateDrawingSession();
                            }
                            if (hasTransform) fastSession!.Transform = xform;
                            fastSession!.DrawGlyphRunWithShader(origin, cluster.BaseState.FontFace, cluster.BaseState.FontSize,
                                cluster.BaseState.Glyphs, shader);
                            if (hasTransform) fastSession.Transform = Matrix3x2.Identity;
                            fastMinL = MathF.Min(fastMinL, l);
                            fastMinT = MathF.Min(fastMinT, t);
                            fastMaxR = MathF.Max(fastMaxR, r);
                            fastMaxB = MathF.Max(fastMaxB, b);
                            fastMaxFont = MathF.Max(fastMaxFont, cluster.BaseState.FontSize);
                        }
                    }

                    if (sustainStrength > 0.005f)
                    {
                        var shader = CreateRevealMaskGlowShader(mask, sustainStrength);
                        if (shader is not null)
                        {
                            _maskShaders.Add(shader);
                            if (sustainGlyphs is null)
                            {
                                sustainGlyphs = CanvasCommandList.GetReusable(session, ref _sustainGlyphs);
                                sustainSession = sustainGlyphs.CreateDrawingSession();
                            }
                            if (hasTransform) sustainSession!.Transform = xform;
                            sustainSession!.DrawGlyphRunWithShader(origin, cluster.BaseState.FontFace, cluster.BaseState.FontSize,
                                cluster.BaseState.Glyphs, shader);
                            if (hasTransform) sustainSession.Transform = Matrix3x2.Identity;
                            sustainMinL = MathF.Min(sustainMinL, l);
                            sustainMinT = MathF.Min(sustainMinT, t);
                            sustainMaxR = MathF.Max(sustainMaxR, r);
                            sustainMaxB = MathF.Max(sustainMaxB, b);
                            sustainMaxFont = MathF.Max(sustainMaxFont, cluster.BaseState.FontSize);
                            maxSustainLight = MathF.Max(maxSustainLight, sustainLight);
                        }
                    }
                }
            }

            // Band 2: Wide sustain resonance bloom (drawn first underneath the tighter inner rim).
            if (sustainGlyphs is not null && float.IsFinite(sustainMinL))
            {
                sustainSession?.Dispose();
                sustainSession = null;

                var blurRadius = Math.Clamp(sustainMaxFont * (0.22f + 0.14f * MathF.Min(1f, maxSustainLight)), 6f, 18f);
                var outset = (_frameHdr.IsActive
                    ? MathF.Max(blurRadius * 3f, SkiaHdrSupport.GetOuterBloomOutset(blurRadius))
                    : MathF.Ceiling(blurRadius * 3f)) + 8f;
                var glowRect = new Rect(
                    sustainMinL - outset,
                    sustainMinT - outset,
                    MathF.Max(1f, sustainMaxR - sustainMinL) + 2f * outset,
                    MathF.Max(1f, sustainMaxB - sustainMinT) + 2f * outset);

                _sustainResonanceGlow ??= new ShadowEffect { BypassHdrThreshold = true };
                _sustainResonanceGlow.Source = sustainGlyphs;
                _sustainResonanceGlow.BlurAmount = blurRadius;
                _sustainResonanceGlow.ShadowColor = Color.FromArgb(
                    (byte)Math.Clamp(MathF.Round(sustainGlowAlpha * 255f), 0, 255),
                    _frameFocusColor.R,
                    _frameFocusColor.G,
                    _frameFocusColor.B);
                _sustainResonanceGlow.HdrState = _frameHdr;
                _sustainResonanceGlow.BloomMultiplier = 1.45f;
                session.DrawImage(_sustainResonanceGlow, glowRect, glowRect, 1f);
                _sustainResonanceGlow.Source = null;
            }

            // Band 1: Tight active-singing inner micro-glow.
            if (fastGlyphs is not null && float.IsFinite(fastMinL))
            {
                fastSession?.Dispose();
                fastSession = null;

                var blurRadius = Math.Clamp(fastMaxFont * 0.18f, 4f, 10f);
                var outset = (_frameHdr.IsActive
                    ? MathF.Max(blurRadius * 3f, SkiaHdrSupport.GetOuterBloomOutset(blurRadius))
                    : MathF.Ceiling(blurRadius * 3f)) + 6f;
                var glowRect = new Rect(
                    fastMinL - outset,
                    fastMinT - outset,
                    MathF.Max(1f, fastMaxR - fastMinL) + 2f * outset,
                    MathF.Max(1f, fastMaxB - fastMinT) + 2f * outset);

                _activeHighlightGlow ??= new ShadowEffect { BypassHdrThreshold = true };
                _activeHighlightGlow.Source = fastGlyphs;
                _activeHighlightGlow.BlurAmount = blurRadius;
                _activeHighlightGlow.ShadowColor = Color.FromArgb(
                    (byte)Math.Clamp(MathF.Round(fastGlowAlpha * 255f), 0, 255),
                    _frameFocusColor.R,
                    _frameFocusColor.G,
                    _frameFocusColor.B);
                _activeHighlightGlow.HdrState = _frameHdr;
                _activeHighlightGlow.BloomMultiplier = 0.50f;
                session.DrawImage(_activeHighlightGlow, glowRect, glowRect, 1f);
                _activeHighlightGlow.Source = null;
            }
        }
        finally
        {
            fastSession?.Dispose();
            sustainSession?.Dispose();
            if (_activeHighlightGlow is not null) _activeHighlightGlow.Source = null;
            if (_sustainResonanceGlow is not null) _sustainResonanceGlow.Source = null;
            fastGlyphs?.ClearPicture();
            sustainGlyphs?.ClearPicture();
            foreach (var shader in _maskShaders) shader.Dispose();
            _maskShaders.Clear();
        }
    }

    private SKShader? CreateRevealMaskGlowShader(in ClusterRevealMask mask, float strength)
    {
        if (mask.Kind == ClusterRevealKind.SolidLit)
            return _parameters.CreateConstantPremulShader(new Vector4(strength, strength, strength, strength));
        var dir = mask.Rtl ? -1f : 1f;
        var invFeather = mask.FeatherDip > 0.01f ? 1f / mask.FeatherDip : 0f;
        return _parameters.CreateSpatialGlowMaskShader(mask.X0, dir, invFeather, strength);
    }

    internal static bool HasActiveEmphasis(LyricTextLayoutSnapshot layout, RenderContext context)
    {
        var settings = context.Settings.Focused;
        if (!settings.LongNoteEmphasis || layout.Resonance is null) return false;
        var effectiveTime = AdjustLineRevealTimeUnclamped(
            context.CurrentLyricTime, layout.StartTimeMs, layout.EndTimeMs, settings.RevealTimeOffsetMs);
        return layout.Resonance.IsActiveAt(effectiveTime, settings);
    }

    internal void RenderTail(CanvasDrawingSession session, LyricTextLayoutSnapshot layout, RenderContext context, float focus, Color? focusColor = null)
    {
        EnsureBrushes(session, layout);
        BeginFrame(layout, context, focusColor ?? layout.FocusingColor);
        LastFrameGlyphRunCount = 0;
        if (layout.HasStaticContent) DrawPersistCache(session, layout.StaticPersistCache, 0, 0, layout.SizePixelRect);
        var settings = context.Settings.Focused;
        var time = context.PreciseLyricTime;
        focus = focus > 0.001f ? Math.Min(focus, 1) : 0;
        if (focus > 0 && context.EnableTransliteration && layout.TransliterationGlyphClusters.Count > 0)
            DrawTailLayer(session, layout, layout.TransliterationGlyphClusters, time, settings, true,
                context.Effects.TransliterationScanning, focus);
        else if (context.EnableTransliteration && layout.TransliterationLayout is { } phonetic)
        {
            if (_frameHdr.IsActive)
                session.DrawTextLayoutHdr(phonetic, layout.DrawOffsetX, layout.DrawingOffsetY, _frameIdlePremul);
            else
                DrawPersistCache(session, layout.GetLayerImage(session, LyricTextLayer.Transliteration), 0, 0, layout.SizePixelRect);
        }
        DrawTailLayer(session, layout, layout.LyricGlyphClusters, time, settings, false,
            context.Effects.TransliterationScanning, focus);
        if (context.EnableTranslation)
            DrawTranslation(session, layout);
    }

    private void DrawTailLayer(CanvasDrawingSession session, LyricTextLayoutSnapshot layout,
        IReadOnlyList<LyricGlyphCluster> clusters, double time, FocusedTextSettings settings, bool transliteration,
        bool scanTransliteration, float focus)
    {
        var useWords = layout.HasRealWords || settings.UntimedHighlight == UntimedHighlightMode.InferWords;
        var wholeLine = transliteration && (settings.Transliteration == TransliterationProgressMode.WholeLine || !scanTransliteration);
        var resonance = transliteration || !settings.LongNoteEmphasis ? null : layout.Resonance;
        var effectiveTime = AdjustLineRevealTimeUnclamped(time, layout.StartTimeMs, layout.EndTimeMs, settings.RevealTimeOffsetMs);

        if (!transliteration && !_suppressEmphasisGlow)
        {
            var wantFast = focus > 0.001f && useWords && settings.RevealMode == HighlightRevealMode.RectangleClip && settings.ActiveHighlightGlow > 0.001f;
            var wantSustain = resonance is not null && resonance.IsActiveAt(effectiveTime, settings);
            if (wantFast || wantSustain)
            {
                var pace = ComputeLayerPaceState(layout.LyricPaceLayer, effectiveTime, settings);
                DrawUnifiedResonanceGlows(session, layout, effectiveTime, time, settings, pace, resonance, focus, isTail: true);
            }
        }

        var baseTransform = session.Transform;
        _drawingTransliteration = transliteration;
        for (var index = 0; index < clusters.Count; index++)
        {
            var cluster = clusters[index];
            var origin = cluster.BaseState.Origin;
            var color = layout.IdleColor;
            var focusWeight = 0f;
            var lift = 0f;
            if (focus > 0)
            {
                var tokenIndex = cluster.TokenStartIndex;
                var token = (uint)tokenIndex < (uint)layout.Tokens.Count ? layout.Tokens[tokenIndex] : null;
                float highlight;
                if (wholeLine || !useWords || token is null)
                    highlight = wholeLine || settings.UntimedHighlight == UntimedHighlightMode.WholeLine ? 1 : 0;
                else
                    highlight = FocusedTextProgress.GetRevealProgress(settings.RevealMode,
                        GetRevealWordProgress(time, token.StartTime, token.EndTime, settings.RevealTimeOffsetMs),
                        cluster.TokenClusterIndex, cluster.TokenClusterCount);
                focusWeight = highlight * focus;
                color = Blend(layout.IdleColor, _frameFocusColor, focusWeight);
                if (!transliteration)
                {
                    lift = CalculateLift(cluster, token, layout, time, settings) * focus;
                    origin -= new Vector2(0, lift);
                }
            }
            if (resonance is null || !resonance.TrySample(index, effectiveTime, cluster.BaseState.FontSize, settings, out var res))
            {
                DrawSolid(session, cluster, origin, color, focusWeight);
                continue;
            }
            var tailSustain = res.LightEnergy * focus;
            if (!_frameHdr.IsActive && tailSustain > 0.001f)
                color = Blend(layout.IdleColor, ComputeSdrLitColor(_frameFocusColor, 0f, tailSustain, settings), focusWeight);
            if (!res.HasTransform)
            {
                DrawSolid(session, cluster, origin, color, focusWeight, 0f, tailSustain);
                continue;
            }
            FlushSolid(session);
            session.Transform = CreateResonanceTransform(cluster, res) * baseTransform;
            DrawSolid(session, cluster, origin, color, focusWeight, 0f, tailSustain);
            FlushSolid(session);
            session.Transform = baseTransform;
        }
        FlushSolid(session);
    }

    internal static Color Blend(Color from, Color to, float amount)
    {
        if (amount <= 0) return from;
        if (amount >= 1) return to;
        var alpha = from.A + (to.A - from.A) * amount;
        if (alpha <= 0) return Color.FromArgb(0, to.R, to.G, to.B);
        return Color.FromArgb(
            (byte)MathF.Round(alpha),
            BlendChannel(from.R, from.A, to.R, to.A, amount, alpha),
            BlendChannel(from.G, from.A, to.G, to.A, amount, alpha),
            BlendChannel(from.B, from.A, to.B, to.A, amount, alpha));
    }

    private static byte BlendChannel(byte from, byte fromAlpha, byte to, byte toAlpha, float amount, float alpha)
    {
        var start = from * (float)fromAlpha;
        var end = to * (float)toAlpha;
        return (byte)Math.Clamp(MathF.Round((start + (end - start) * amount) / alpha), 0, 255);
    }

    private static Matrix3x2 CreateResonanceTransform(LyricGlyphCluster cluster, in LyricResonanceSample sample)
    {
        var center = new Vector2((cluster.VisualLeft + cluster.VisualRight) / 2, (cluster.VisualTop + cluster.VisualBottom) / 2);
        return Matrix3x2.CreateScale(sample.Scale, center) * Matrix3x2.CreateTranslation(sample.OffsetX, sample.OffsetY);
    }

    private static float CalculateLift(LyricGlyphCluster cluster, LyricTextToken? token,
        LyricTextLayoutSnapshot layout, double time, FocusedTextSettings settings)
    {
        if (!settings.LiftEnabled || settings.LiftHeight == 0) return 0;
        if (!layout.HasRealWords && settings.UntimedLift == UntimedLiftMode.DoNotLift) return 0;
        var asLine = !layout.HasRealWords && settings.UntimedLift == UntimedLiftMode.WholeLine;
        if (!asLine && token is null) return 0;
        var start = asLine ? layout.StartTimeMs : token!.StartTime;
        var end = asLine ? layout.EndTimeMs : token!.EndTime;
        var raw = FocusedTextProgress.GetTimedProgress(time, start, end, settings.LiftTimeOffsetMs,
            settings.LiftFinishDurationMs, settings.LiftMotion);
        var progress = FocusedTextProgress.GetLiftProgress(raw, end - start, cluster.TokenClusterIndex,
            cluster.TokenClusterCount, settings.LiftOverlap, settings.WholeWordThresholdMs,
            asLine ? GlyphLiftUnit.Word : settings.LiftUnit, settings.LiftMotion);
        return settings.LiftHeight * progress;
    }

    private SKShader? GetOrCreateHdrSolidShader(Vector4 premul)
    {
        if (Vector4.DistanceSquared(premul, _frameFocusPremul) <= 1e-8f)
            return GetOrUpdateShaderSlot(ref _hdrFocusShader, ref _hdrFocusShaderKey, ref _hasHdrFocusShader, premul);
        if (Vector4.DistanceSquared(premul, _frameIdlePremul) <= 1e-8f)
            return GetOrUpdateShaderSlot(ref _hdrIdleShader, ref _hdrIdleShaderKey, ref _hasHdrIdleShader, premul);
        if (Vector4.DistanceSquared(premul, _frameTransFocusPremul) <= 1e-8f)
            return GetOrUpdateShaderSlot(ref _hdrTransFocusShader, ref _hdrTransFocusShaderKey, ref _hasHdrTransFocusShader, premul);
        return GetOrUpdateShaderSlot(ref _hdrSolidShader, ref _hdrSolidShaderKey, ref _hasHdrSolidShader, premul);
    }

    private SKShader? GetOrUpdateShaderSlot(ref SKShader? shader, ref Vector4 key, ref bool hasKey, Vector4 premul)
    {
        if (!hasKey || shader is null || Vector4.DistanceSquared(key, premul) > 1e-8f)
        {
            shader?.Dispose();
            shader = _parameters.CreateConstantPremulShader(premul);
            key = premul;
            hasKey = shader is not null;
        }
        return shader;
    }

    private SKShader? GetOrCreateSpatialRevealShader(
        float x0,
        float dir,
        float invFeather,
        float gate,
        Vector4 idlePremul,
        Vector4 litPremul)
    {
        var key = new SpatialRevealShaderKey(x0, dir, invFeather, gate, idlePremul, litPremul);
        if (!_hasSpatialRevealShader || _spatialRevealShader is null || !IsClose(key, _spatialRevealKey))
        {
            _spatialRevealShader?.Dispose();
            _spatialRevealShader = _parameters.CreateSpatialRevealShader(
                x0,
                dir,
                invFeather,
                gate,
                idlePremul,
                litPremul);
            _spatialRevealKey = key;
            _hasSpatialRevealShader = _spatialRevealShader is not null;
        }
        return _spatialRevealShader;
    }

    private static bool IsClose(in SpatialRevealShaderKey a, in SpatialRevealShaderKey b) =>
        MathF.Abs(a.X0 - b.X0) <= 0.01f &&
        a.Dir == b.Dir &&
        MathF.Abs(a.InvFeather - b.InvFeather) <= 1e-4f &&
        MathF.Abs(a.Gate - b.Gate) <= 1e-4f &&
        Vector4.DistanceSquared(a.IdlePremul, b.IdlePremul) <= 1e-8f &&
        Vector4.DistanceSquared(a.LitPremul, b.LitPremul) <= 1e-8f;

    private void DrawSolid(CanvasDrawingSession session, LyricGlyphCluster cluster, Vector2 origin, Color color, float focusWeight, float highlightWeight = 0f, float sustainLight = 0f)
    {
        var offset = origin - cluster.BaseState.Origin;
        var useHdr = _frameHdr.IsActive;
        var activeLitPremul = useHdr ? ComputeLitPremul(highlightWeight, sustainLight) : Vector4.Zero;
        var hdrPremul = useHdr ? Vector4.Lerp(_frameIdlePremul, activeLitPremul, Math.Clamp(focusWeight, 0f, 1f)) : Vector4.Zero;
        if (_runLast is { } last && cluster.ContinuesRun && cluster.Layer == last.Layer &&
            cluster.LayerClusterIndex == last.LayerClusterIndex + 1 && offset == _runOffset &&
            useHdr == _runUseHdr &&
            (useHdr ? Vector4.DistanceSquared(hdrPremul, _runHdrPremul) <= 1e-8f : color == _runColor))
        {
            _runLast = cluster;
            _runGlyphCount += cluster.BaseState.Glyphs.Length;
            _runLength++;
            return;
        }

        FlushSolid(session);
        _runFirst = _runLast = cluster;
        _runGlyphCount = cluster.BaseState.Glyphs.Length;
        _runLength = 1;
        _runColor = color;
        _runHdrPremul = hdrPremul;
        _runUseHdr = useHdr;
        _runOffset = offset;
    }

    private void FlushSolid(CanvasDrawingSession session)
    {
        if (_runFirst is not { } first) return;
        var length = _runLength;
        var glyphCount = _runGlyphCount;
        _runFirst = _runLast = null;
        _runLength = 0;
        _runGlyphCount = 0;
        if (glyphCount <= 0) return;
        LastFrameGlyphRunCount++;
        var state = first.BaseState;
        if (length == 1)
        {
            DrawFlushedRun(session, state, state.Glyphs);
            return;
        }

        CanvasGlyph[]? rented = null;
        try
        {
            Span<CanvasGlyph> buffer = glyphCount <= StackGlyphLimit
                ? stackalloc CanvasGlyph[glyphCount]
                : (rented = ArrayPool<CanvasGlyph>.Shared.Rent(glyphCount));
            var count = CopyMergedGlyphs(first, length, buffer);
            DrawFlushedRun(session, state, buffer[..count]);
        }
        finally
        {
            if (rented is not null)
                ArrayPool<CanvasGlyph>.Shared.Return(rented);
        }
    }

    private void DrawFlushedRun(CanvasDrawingSession session, LyricGlyphDrawState state, ReadOnlySpan<CanvasGlyph> glyphs)
    {
        var origin = state.Origin + _runOffset;
        if (_runUseHdr && GetOrCreateHdrSolidShader(_runHdrPremul) is { } hdrShader)
        {
            session.DrawGlyphRunWithShader(origin, state.FontFace, state.FontSize, glyphs, hdrShader);
            return;
        }

        SetSolidColor(_runColor);
        session.DrawGlyphRun(origin, state.FontFace, state.FontSize, glyphs,
            state.IsSideways, state.BidiLevel, _solid!, state.MeasuringMode);
    }

    private int CopyMergedGlyphs(LyricGlyphCluster first, int length, Span<CanvasGlyph> destination)
    {
        var clusters = first.Layer == LyricTextLayer.Transliteration
            ? _brushLayout!.TransliterationGlyphClusters
            : _brushLayout!.LyricGlyphClusters;
        var position = 0;
        for (var index = 0; index < length; index++)
        {
            var glyphs = clusters[first.LayerClusterIndex + index].BaseState.Glyphs;
            if (glyphs.Length == 1)
                destination[position] = glyphs[0];
            else
                glyphs.AsSpan().CopyTo(destination[position..]);
            position += glyphs.Length;
        }

        return position;
    }

    private void SetSolidColor(Color color)
    {
        if (_solidColor == color) return;
        _solid!.Color = color;
        _solidColor = color;
    }

    internal static void DrawGlyphRun(CanvasDrawingSession session, LyricGlyphDrawState state, Vector2 origin, ICanvasBrush brush) =>
        session.DrawGlyphRun(origin, state.FontFace, state.FontSize, state.Glyphs, state.IsSideways,
            state.BidiLevel, brush, state.MeasuringMode);

    private static float GetRevealWordProgress(double time, long start, long end, float offset)
    {
        var adjustedStart = offset < 0 ? start - (double)offset : start;
        var adjustedEnd = offset > 0 ? end - (double)offset : end;
        return adjustedEnd <= adjustedStart ? time >= adjustedEnd ? 1 : 0 : (float)Math.Clamp((time - adjustedStart) / (adjustedEnd - adjustedStart), 0, 1);
    }

    private static double AdjustLineRevealTimeUnclamped(double timeMs, long startMs, long endMs, float offset)
    {
        if (MathF.Abs(offset) < 0.001f || endMs <= startMs) return timeMs;
        var adjustedStart = offset < 0 ? startMs - (double)offset : startMs;
        var adjustedEnd = offset > 0 ? endMs - (double)offset : endMs;
        if (adjustedEnd <= adjustedStart) return timeMs >= adjustedEnd ? endMs : startMs;
        var progress = (timeMs - adjustedStart) / (adjustedEnd - adjustedStart);
        return startMs + (endMs - startMs) * progress;
    }

    internal static float ComputeFeatherDipForPace(float msPerEm, float fastDip, float slowDip)
    {
        var slowFactor = SmoothStep(100f, 880f, msPerEm);
        var maxDip = MathF.Max(fastDip, slowDip);
        return fastDip + (maxDip - fastDip) * slowFactor;
    }

    internal static float EvalTokenBaseEnergy(FocusedLineRevealSpan span, double effectiveTime, FocusedTextSettings settings) =>
        EvalAcousticEnergy(span.StartTimeMs, span.EndTimeMs, effectiveTime, settings.HighlightAttackMs, settings.HighlightReleaseMs);

    internal static float EvalAcousticEnergy(long startMs, long endMs, double timeMs, float attackMs, float releaseMs)
    {
        if (timeMs < startMs) return 0f;
        var tau = MathF.Max(20f, attackMs);
        if (timeMs <= endMs)
            return 1f - MathF.Exp(-(float)(timeMs - startMs) / tau);

        var after = (float)(timeMs - endMs);
        var rel = MathF.Max(20f, releaseMs);
        if (after >= rel) return 0f;
        var peak = 1f - MathF.Exp(-MathF.Max(1f, endMs - startMs) / tau);
        var c = MathF.Cos((after / rel) * (MathF.PI * 0.5f));
        return peak * c * c;
    }

    private static FocusedLineRevealSample SampleVisualLineReveal(
        FocusedLineRevealTimeline timeline,
        double effectiveTime,
        in LayerPaceState pace,
        FocusedTextSettings settings)
    {
        if (settings.RevealSmoothingMs <= 0.5f)
            return timeline.Sample(effectiveTime);
        if (!settings.PauseFeatherCut)
            return timeline.SampleSmooth(effectiveTime, settings.RevealSmoothingMs, timeline.StartTimeMs, timeline.EndTimeMs);
        if (pace.HasActiveSegment)
            return timeline.SampleSmooth(effectiveTime, settings.RevealSmoothingMs, pace.ActiveSegmentStartMs, pace.ActiveSegmentEndMs);
        return timeline.Sample(effectiveTime);
    }

    private static LayerPaceState ComputeLayerPaceState(
        DirectLyricPaceLayer paceLayer,
        double effectiveTime,
        FocusedTextSettings settings)
    {
        var spans = paceLayer.AllSpans;
        var segments = paceLayer.Segments;
        if (spans.Length == 0 || segments.Length == 0)
            return default;

        if (!settings.PauseFeatherCut)
        {
            var wholeStart = segments[0].StartTimeMs;
            var wholeEnd = segments[0].EndTimeMs;
            for (var i = 1; i < segments.Length; i++)
            {
                if (segments[i].StartTimeMs < wholeStart) wholeStart = segments[i].StartTimeMs;
                if (segments[i].EndTimeMs > wholeEnd) wholeEnd = segments[i].EndTimeMs;
            }
            if (effectiveTime < wholeStart || effectiveTime > wholeEnd)
                return default;
            var wholeSeg = new SingingPaceSegment(wholeStart, wholeEnd, 0, spans.Length);
            var smoothTarget = SampleSmoothFeatherInSegment(spans, wholeSeg, effectiveTime, settings.FastFeatherDip, settings.SlowFeatherDip);
            var openFactor = SmoothStep(0f, SegmentOpenDurationMs, (float)Math.Max(0.0, effectiveTime - wholeStart));
            return new LayerPaceState(true, 0, wholeStart, wholeEnd, smoothTarget * openFactor);
        }

        for (var i = 0; i < segments.Length; i++)
        {
            var seg = segments[i];
            if (effectiveTime >= seg.StartTimeMs && effectiveTime <= seg.EndTimeMs)
            {
                var smoothTarget = SampleSmoothFeatherInSegment(spans, seg, effectiveTime, settings.FastFeatherDip, settings.SlowFeatherDip);
                var openFactor = SmoothStep(0f, SegmentOpenDurationMs, (float)Math.Max(0.0, effectiveTime - seg.StartTimeMs));
                return new LayerPaceState(true, i, seg.StartTimeMs, seg.EndTimeMs, smoothTarget * openFactor);
            }
        }

        return default;
    }

    private static float SampleSmoothFeatherInSegment(
        FocusedLineRevealSpan[] spans,
        in SingingPaceSegment seg,
        double timeMs,
        float fastDip,
        float slowDip)
    {
        var t0 = Math.Max(seg.StartTimeMs, timeMs - PaceSmoothHalfWindowMs);
        var t1 = Math.Min(seg.EndTimeMs, timeMs + PaceSmoothHalfWindowMs);
        var spanLen = t1 - t0;
        if (spanLen > 0.001)
        {
            var integral = 0.0;
            var covered = 0.0;
            for (var i = seg.FirstSpanIndex; i < seg.EndSpanIndex; i++)
            {
                var s = spans[i];
                var a = Math.Max(t0, s.StartTimeMs);
                var b = Math.Min(t1, s.EndTimeMs);
                if (b > a)
                {
                    var d = b - a;
                    integral += d * ComputeFeatherDipForPace(s.MsPerEm, fastDip, slowDip);
                    covered += d;
                }
            }
            if (covered > 0.001)
                return (float)(integral / covered);
        }

        var nearestIndex = seg.FirstSpanIndex;
        var bestDistance = double.PositiveInfinity;
        for (var i = seg.FirstSpanIndex; i < seg.EndSpanIndex; i++)
        {
            var s = spans[i];
            var dist = timeMs < s.StartTimeMs ? s.StartTimeMs - timeMs : (timeMs > s.EndTimeMs ? timeMs - s.EndTimeMs : 0.0);
            if (dist < bestDistance)
            {
                bestDistance = dist;
                nearestIndex = i;
            }
        }
        return ComputeFeatherDipForPace(spans[nearestIndex].MsPerEm, fastDip, slowDip);
    }

    private static float SmoothStep(float e0, float e1, float x)
    {
        if (MathF.Abs(e1 - e0) < 1e-6f) return x >= e1 ? 1f : 0f;
        var t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    /// <summary>Releases device brushes; the next draw creates them for the current layout.</summary>
    public void Dispose()
    {
        _solid?.Dispose(); _solid = null;
        _hdrFocusShader?.Dispose(); _hdrFocusShader = null;
        _hasHdrFocusShader = false;
        _hdrIdleShader?.Dispose(); _hdrIdleShader = null;
        _hasHdrIdleShader = false;
        _hdrTransFocusShader?.Dispose(); _hdrTransFocusShader = null;
        _hasHdrTransFocusShader = false;
        _hdrSolidShader?.Dispose(); _hdrSolidShader = null;
        _hasHdrSolidShader = false;
        _spatialRevealShader?.Dispose(); _spatialRevealShader = null;
        _hasSpatialRevealShader = false;
        _fastGlyphs?.Dispose(); _fastGlyphs = null;
        _sustainGlyphs?.Dispose(); _sustainGlyphs = null;
        _activeHighlightGlow?.Dispose(); _activeHighlightGlow = null;
        _sustainResonanceGlow?.Dispose(); _sustainResonanceGlow = null;
        _brushLayout = null;
        _runFirst = _runLast = null;
        _runLength = 0;
        _runGlyphCount = 0;
    }

    internal static FocusedRevealClip? GetLineVectorContributionClip(
        float clusterLeft,
        float clusterRight,
        float boundary,
        bool highlighted,
        bool isRightToLeft,
        float renderingHeight)
    {
        clusterRight = Math.Max(clusterRight, clusterLeft);
        var visibleLeft = highlighted == isRightToLeft ? boundary : clusterLeft;
        var visibleRight = highlighted == isRightToLeft ? clusterRight : boundary;
        visibleLeft = Math.Clamp(visibleLeft, clusterLeft, clusterRight);
        visibleRight = Math.Clamp(visibleRight, clusterLeft, clusterRight);
        if (visibleLeft <= clusterLeft && visibleRight >= clusterRight) return null;
        var height = Math.Max(renderingHeight, 1);
        return new FocusedRevealClip(visibleLeft, -height, Math.Max(visibleRight - visibleLeft, 0), height * 3);
    }
}
