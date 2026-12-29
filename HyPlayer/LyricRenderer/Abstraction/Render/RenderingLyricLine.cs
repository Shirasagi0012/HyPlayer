#nullable enable
using ALRC.Abstraction;
using Avalonia;
using Avalonia.Media;
using HyPlayer.LyricRenderer.Animator;
using HyPlayer.LyricRenderer.Skia;
using System;
using System.Collections.Generic;
using System.Numerics;

namespace HyPlayer.LyricRenderer.Abstraction.Render;

public abstract class RenderingLyricLine : IDisposable
{
    public int RuntimeIndex { get; set; }

    public int FactoIndex { get; set; }

    public int GroupIndex { get; set; }

    public long GroupStartTime { get; set; }

    public long GroupEndTime { get; set; }

    public ALRCLine? SourceLine { get; set; }

    public ALRCStyle? SourceStyle { get; set; }

    public IReadOnlyDictionary<string, ALRCStyle> StyleTable { get; set; } =
        new Dictionary<string, ALRCStyle>(StringComparer.Ordinal);

    public Color? SourceStyleColor { get; set; }

    public RenderTypography? Typography { get; set; }

    public float RenderingHeight { get; set; }

    public float RenderingWidth { get; set; }

    private bool _rendering;

    public bool Rendering
    {
        get => _rendering;
        set
        {
            if (_rendering == value) return;
            _rendering = value;
            OnRenderingChanged(value);
        }
    }

    public ReactionState ReactionState { get; set; }

    public bool Hidden { get; set; }

    public bool HiddenOnBlur { get; set; }

    public List<long>? KeyFrames { get; set; }

    public long StartTime { get; set; }

    public long EndTime { get; set; }

    public bool IsActive { get; private set; }

    public bool IsStarted { get; private set; }

    public bool IsFinished { get; private set; }

    private CanvasCommandList? _command;
    private GaussianBlurEffect? _blur;
    private CanvasRenderTarget? _idleSurface;
    private ICanvasImage? _idleSource;
    private float _idleAmount;
    private float _idlePadding;
    private SkiaSharp.GRContext? _idleContext;
    private ShadowEffect? _glow;
    private Transform3DEffect? _perspective;
    private LyricScalarTransition _opacityTransition;
    private LyricScalarTransition _scaleTransition;
    private LyricScalarTransition _blurTransition;
    private LyricScalarTransition _glowTransition;
    private LyricScalarTransition _angleTransition;
    private RenderScalarTransition _opacityMotion;
    private RenderScalarTransition _scaleMotion;
    private RenderScalarTransition _blurMotion;
    private CanvasRenderTarget? _blurCache;
    private CanvasRenderTarget? _blurCacheNext;
    private float _blurCacheAmount;
    private float _blurCacheNextAmount;
    private long _blurFadeStartTick;
    private bool _blurLevelValid;
    private bool _blurFading;
    private CrossFadeEffect? _blurCrossFade;
    private Transform2DEffect? _blurFadeFrom;
    private Transform2DEffect? _blurFadeTo;

    private const float MinimumIdleBlur = 3f;
    private const float IdleBlurTolerance = 0.05f;
    private const float BlurStep = 0.25f;
    private const float MinimumCachedBlur = 0.3f;
    private const float BlurFadeTicks = 300 * TimeSpan.TicksPerMillisecond;

    public virtual bool IsTextLine => false;

    protected virtual float ContentTop => 0;

    internal float RestDistance { get; set; }

    internal int LastFrameCommandListCount { get; private set; }

    internal bool LastFrameUsedBlurCache { get; private set; }

    internal int BlurCacheBuildCount { get; private set; }

    internal float LastFrameOpacity { get; private set; }

    internal float LastFrameScale { get; private set; }

    internal float LastFrameBlur { get; private set; }

    internal float LastFrameGlow { get; private set; }

    private float OpacityTarget(LyricLineEffectSettings settings, float distance, bool scrolling)
    {
        if (settings.Preset == LyricLinePreset.None) return 1;
        var target = IsActive ? 1 : Math.Clamp(settings.NearOpacity + (settings.FarOpacity - settings.NearOpacity) * distance, settings.FarOpacity, 1);
        return settings.Preset == LyricLinePreset.Layered && scrolling ? Math.Max(target, 0.4f) : target;
    }

    private static float ScaleTarget(LyricLineEffectSettings settings, float distance, bool scrolling)
    {
        var target = settings.Preset != LyricLinePreset.None ? Math.Max(0.1f, 1 + (settings.DistantScale - 1) * distance) : 1;
        return scrolling ? Math.Max(target, 0.8f) : target;
    }

    /// <summary>Draws a line directly; only spatial image effects record its content.</summary>
    public bool Render(CanvasDrawingSession session, LineRenderOffset offset, RenderContext context)
    {
        PrepareVisual(session, context);
        LastFrameCommandListCount = 0;
        LastFrameUsedBlurCache = false;
        var settings = context.Settings.Line;
        var perLine = context.PerLineMotion;
        var tick = context.RenderTick;
        var currentY = (uint)context.CurrentLyricLineIndex < (uint)context.RenderOffsets.Count
            ? context.RenderOffsets[context.CurrentLyricLineIndex].Y : offset.Y;
        var distance = IsActive || context.ViewHeight <= 0 ? 0
            : perLine ? RestDistance : Math.Abs((currentY - offset.Y) / context.ViewHeight);
        var time = context.CurrentLyricTime;
        var enabled = settings.Preset != LyricLinePreset.None;
        var opacityTarget = OpacityTarget(settings, distance, context.IsScrolling);
        var opacity = perLine
            ? _opacityMotion.Update(opacityTarget, tick, IsActive ? 300 : 400, context.IsSeek)
            : _opacityTransition.Update(opacityTarget, time, IsActive ? 300 : 500, context.IsSeek);
        var scaleTarget = ScaleTarget(settings, distance, context.IsScrolling);
        var scale = perLine
            ? _scaleMotion.Update(scaleTarget, tick, 450, context.IsSeek)
            : _scaleTransition.Update(scaleTarget, time, 500, context.IsSeek);
        var preview = context.PreviewFocus;
        if (preview > 0 && context.ViewHeight > 0)
        {
            var previewDistance = Math.Max(0, Math.Abs(offset.Y + RenderingHeight / 2 - context.ViewHeight / 2) - RenderingHeight / 2) / context.ViewHeight;
            opacity += (OpacityTarget(settings, previewDistance, context.IsScrolling) - opacity) * preview;
            scale += (ScaleTarget(settings, previewDistance, context.IsScrolling) - scale) * preview;
        }
        var blurTarget = enabled && !context.IsScrolling ? Math.Min(250, settings.MaximumBlur * distance) * (1 - preview) : 0;
        var blur = perLine ? 0 : _blurTransition.Update(blurTarget, time, 500, context.IsSeek);
        var glow = _glowTransition.Update(enabled && IsTextLine && IsActive ? settings.GlowOpacity : 0, time, 500, context.IsSeek);
        var relativeIndex = GroupIndex - (context.CurrentLyricLine?.GroupIndex ?? GroupIndex);
        var angle = _angleTransition.Update(settings.Preset == LyricLinePreset.Layered && !context.IsScrolling && !IsActive
            ? Math.Clamp(-15 * relativeIndex, -60, 60) : 0, time, 1000, context.IsSeek);
        var alignment = TypographySelector(static t => t?.Alignment, context)!.Value;
        var anchor = new Vector2(alignment switch { TextAlignment.Center => RenderingWidth / 2, TextAlignment.Right => RenderingWidth, _ => 0 }, RenderingHeight / 2);
        var originalTransform = session.Transform;
        var transform = Matrix3x2.CreateScale(scale, anchor) * Matrix3x2.CreateTranslation(offset.X, offset.Y) * originalTransform;
        CanvasCommandList? recorded = null;
        try
        {
            session.Transform = transform;
            if (settings.Background)
                session.FillRoundedRectangle(0, 0, RenderingWidth, RenderingHeight, 6, 6, Color.FromArgb(10, 255, 255, 255));

            var hasStatic = TryGetStaticSourceImage(session, context, out var cached);
            var canCacheIdleBlur = hasStatic && !IsActive && !perLine && blur >= MinimumIdleBlur &&
                glow <= 0.001f && Math.Abs(angle) <= 0.001f && session.GrContext is not null &&
                !context.HdrState.IsActive && !context.IsScrolling;
            if (!canCacheIdleBlur && _idleSurface is not null) ReleaseIdleBlur();

            var canUseBlurCache = perLine && hasStatic && !(glow > 0.001f && settings.GlowRadius > 0);
            var cachedBlur = false;
            if (canUseBlurCache)
            {
                if (Math.Abs(angle) > 0.001f)
                {
                    var canvas = session.SkCanvas;
                    var save = canvas.Save();
                    try
                    {
                        var sk = CreatePerspectiveSkMatrix(anchor, angle);
                        canvas.Concat(in sk);
                        cachedBlur = DrawBlurLevels(session, context, cached, blurTarget, opacity);
                    }
                    finally
                    {
                        canvas.RestoreToCount(save);
                    }
                }
                else
                {
                    cachedBlur = DrawBlurLevels(session, context, cached, blurTarget, opacity);
                }
            }
            if (perLine && !cachedBlur)
            {
                ReleaseBlurLevels();
                blur = _blurMotion.Update(blurTarget, tick, 400, context.IsSeek);
            }

            LastFrameOpacity = opacity;
            LastFrameScale = scale;
            LastFrameBlur = blur;
            LastFrameGlow = glow;
            var needsImage = blur > 0.001f || glow > 0.001f && settings.GlowRadius > 0 || Math.Abs(angle) > 0.001f;
            bool result;
            if (cachedBlur || !hasStatic && !HasContent(context))
            {
                result = true;
            }
            else if (canCacheIdleBlur && TryDrawIdleBlur(session, cached, blur, opacity))
            {
                result = true;
            }
            else if (needsImage)
            {
                // Avoid recording emphasis glows inside the line-level CommandList when line glow
                // is active, otherwise _glow replays them nested inside its own blur pass.
                var deferredEmphasisGlow = !hasStatic && IsTextLine && glow > 0.001f && settings.GlowRadius > 0;
                var prevSuppressEmphasis = context.SuppressEmphasisGlow;
                ICanvasImage content;
                if (deferredEmphasisGlow) context.SuppressEmphasisGlow = true;
                try
                {
                    if (hasStatic) { content = cached; result = true; }
                    else if (TryGetRecordedImage(session, context, out var prerecorded))
                    {
                        content = prerecorded;
                        result = true;
                    }
                    else
                    {
                        recorded = CanvasCommandList.GetReusable(session, ref _command);
                        LastFrameCommandListCount = 1;
                        result = RecordContent(session, recorded, context);
                        content = recorded;
                    }
                }
                finally
                {
                    context.SuppressEmphasisGlow = prevSuppressEmphasis;
                }
                if (glow > 0.001f && settings.GlowRadius > 0)
                {
                    _glow ??= new ShadowEffect();
                    _glow.Source = content;
                    _glow.BlurAmount = settings.GlowRadius;
                    _glow.ShadowColor = TypographySelector(static t => t?.FocusingColor, context)!.Value;
                    _glow.HdrState = context.HdrState;
                    var glowOutset = context.HdrState.IsActive
                        ? MathF.Max(settings.GlowRadius * 3f, SkiaHdrSupport.GetOuterBloomOutset(settings.GlowRadius))
                        : settings.GlowRadius * 3f;
                    session.DrawImage(_glow, -glowOutset, -glowOutset,
                        new Rect(-glowOutset, -glowOutset, RenderingWidth + 2 * glowOutset, RenderingHeight + 2 * glowOutset), opacity * glow);
                }
                if (deferredEmphasisGlow)
                {
                    var prevOpacity = context.ActiveLineOpacity;
                    try
                    {
                        context.ActiveLineOpacity = opacity;
                        RenderEmphasisGlows(session, context);
                    }
                    finally
                    {
                        context.ActiveLineOpacity = prevOpacity;
                    }
                }
                ICanvasImage image = content;
                if (blur > 0.001f)
                {
                    _blur ??= new GaussianBlurEffect { BorderMode = EffectBorderMode.Soft };
                    _blur.Source = image;
                    _blur.BlurAmount = blur;
                    image = _blur;
                }
                if (Math.Abs(angle) > 0.001f)
                {
                    _perspective ??= new Transform3DEffect();
                    _perspective.Source = image;
                    _perspective.TransformMatrix = CreatePerspectiveMatrix(anchor, angle);
                    image = _perspective;
                }
                // SourceRectangle must include filter outsets; a tight text rectangle clips glow/blur.
                var outset = Math.Max(blur, settings.GlowRadius) * 3;
                var drawRect = new Rect(-outset, -outset, RenderingWidth + 2 * outset, RenderingHeight + 2 * outset);
                if (hasStatic && context.HdrState.IsActive)
                {
                    session.DrawImage(image, -outset, -outset, drawRect, opacity, context.HdrState);
                }
                else if (!hasStatic && IsTextLine && context.HdrState.IsActive &&
                         blur <= 0.001f && Math.Abs(angle) <= 0.001f && opacity < 0.9999f)
                {
                    // Render text directly with ActiveLineOpacity instead of wrapping recorded SKPicture
                    // in a clamping SaveLayer during opacity transitions (e.g. active fade-in / tail fade-out).
                    var prevOpacity = context.ActiveLineOpacity;
                    var prevDirectSuppressEmphasis = context.SuppressEmphasisGlow;
                    try
                    {
                        context.ActiveLineOpacity = opacity;
                        if (deferredEmphasisGlow) context.SuppressEmphasisGlow = true;
                        result = RenderCore(session, context);
                    }
                    finally
                    {
                        context.ActiveLineOpacity = prevOpacity;
                        context.SuppressEmphasisGlow = prevDirectSuppressEmphasis;
                    }
                }
                else
                {
                    session.DrawImage(image, -outset, -outset, drawRect, opacity);
                }
            }
            else if (hasStatic)
            {
                if (context.HdrState.IsActive && IsTextLine)
                {
                    // Draw unblurred idle text directly via DrawTextLayoutHdr to avoid SaveLayer overhead on CanvasCommandList.
                    var prevOpacity = context.ActiveLineOpacity;
                    try
                    {
                        context.ActiveLineOpacity = opacity;
                        result = RenderCore(session, context);
                    }
                    finally
                    {
                        context.ActiveLineOpacity = prevOpacity;
                    }
                }
                else if (context.HdrState.IsActive)
                {
                    session.DrawImage(cached, 0, 0, new Rect(0, 0, RenderingWidth, RenderingHeight), opacity, context.HdrState);
                    result = true;
                }
                else
                {
                    session.DrawImage(cached, 0, 0, new Rect(0, 0, RenderingWidth, RenderingHeight), opacity);
                    result = true;
                }
            }
            else
            {
                // Avoid wrapping HDR text lines in an 8-bit clamping SaveLayer when only opacity varies;
                // pass ActiveLineOpacity directly into RenderCore so HDR shaders scale cleanly.
                var directOpacityInHdr = IsTextLine && context.HdrState.IsActive;
                var prevOpacity = context.ActiveLineOpacity;
                var layer = !directOpacityInHdr && opacity < 0.9999f ? session.CreateLayer(opacity) : null;
                try
                {
                    if (directOpacityInHdr) context.ActiveLineOpacity = opacity;
                    result = RenderCore(session, context);
                }
                finally
                {
                    context.ActiveLineOpacity = prevOpacity;
                    layer?.Dispose();
                }
            }
            if (settings.HoverBackground && ReactionState == ReactionState.Enter && !Hidden)
                session.FillRoundedRectangle(0, ContentTop, RenderingWidth + 2, RenderingHeight + 8 - ContentTop, 6, 6, Color.FromArgb(10, 255, 255, 255));
            if (settings.ProgressUnderline && IsActive)
            {
                var progress = EndTime <= StartTime ? 1 : Math.Clamp((time - StartTime) / (float)(EndTime - StartTime), 0, 1);
                var underlineColor = Color.FromArgb(204, 255, 255, 255);
                if (context.HdrState.IsActive)
                    session.DrawLineHdr(0, RenderingHeight + 4, RenderingWidth * progress, RenderingHeight + 4,
                        SkiaHdrSupport.ComputeFocusPremul(underlineColor, context.HdrState), 2);
                else
                    session.DrawLine(0, RenderingHeight + 4, RenderingWidth * progress, RenderingHeight + 4, underlineColor, 2);
            }
            if (context.Debug)
            {
                session.DrawText(RuntimeIndex.ToString(), 0, 15, Colors.Red);
                session.DrawRectangle(0, 0, RenderingWidth, RenderingHeight, Colors.Yellow);
            }
            return result;
        }
        finally
        {
            session.Transform = originalTransform;
            if (_glow is not null) _glow.Source = null;
            if (_blur is not null) _blur.Source = null;
            if (_perspective is not null) _perspective.Source = null;
            recorded?.ClearPicture();
        }
    }

    private void ReleaseIdleBlur()
    {
        _idleSurface?.Dispose();
        _idleSurface = null;
        _idleSource = null;
        _idleContext = null;
    }

    private bool TryDrawIdleBlur(CanvasDrawingSession session, ICanvasImage content, float amount, float opacity)
    {
        // Rasterize only the defocused, static text. Keep the active line, tail,
        // glow and HDR composition on their original paths.
        // Half the pixel density keeps the same blur radius in DIPs. Round up
        // the filter margin so a changing radius rarely needs a larger surface.
        var dpi = session.Dpi * 0.5f;
        var pad = MathF.Ceiling(BlurOutset(amount) / 8) * 8;
        var width = RenderingWidth + pad * 2;
        var height = RenderingHeight + pad * 2;
        var limit = session.Device.MaximumBitmapSizeInPixels;
        if (!(width >= 1 && height >= 1 && width * dpi / 96 <= limit && height * dpi / 96 <= limit))
            return false;
        if (_idleSurface is null || _idlePadding < pad || _idleSurface.Dpi != dpi ||
            !ReferenceEquals(_idleContext, session.Device.GrContext) ||
            _idleSurface.Size.Width < width || _idleSurface.Size.Height < height ||
            !ReferenceEquals(_idleSource, content) || !ReferenceEquals(_idleSurface.Device, session.Device))
        {
            var replacement = new CanvasRenderTarget(session, width, height, dpi);
            if (replacement.Surface is null)
            {
                replacement.Dispose();
                return false;
            }
            _idleSurface?.Dispose();
            _idleSurface = replacement;
            _idleContext = session.Device.GrContext;
            _idlePadding = pad;
            _idleSource = content;
            _idleAmount = -1;
        }
        pad = _idlePadding;
        var rect = new Rect(-pad, -pad, RenderingWidth + 2 * pad, RenderingHeight + 2 * pad);
        if (Math.Abs(amount - _idleAmount) > IdleBlurTolerance)
        {
            using var ds = _idleSurface.CreateDrawingSession(flush: false);
            ds.Clear(Colors.Transparent);
            _blur ??= new GaussianBlurEffect { BorderMode = EffectBorderMode.Soft };
            _blur.Source = content;
            _blur.BlurAmount = amount;
            ds.DrawImage(_blur, 0, 0, rect);
            _idleAmount = amount;
            BlurCacheBuildCount++;
        }
        LastFrameUsedBlurCache = true;
        session.DrawImage(_idleSurface, -pad, -pad, new Rect(0, 0, rect.Width, rect.Height), opacity);
        return true;
    }

    private bool DrawBlurLevels(CanvasDrawingSession session, RenderContext context, ICanvasImage content,
        float blurTarget, float opacity)
    {
        var tick = context.RenderTick;
        var target = MathF.Round(blurTarget / BlurStep) * BlurStep;
        if (context.IsSeek) ReleaseBlurLevels();
        if (_blurFading && (tick - _blurFadeStartTick >= BlurFadeTicks || tick < _blurFadeStartTick))
        {
            _blurCache?.Dispose();
            _blurCache = _blurCacheNext;
            _blurCacheAmount = _blurCacheNextAmount;
            _blurCacheNext = null;
            _blurFading = false;
        }

        if (!_blurLevelValid)
        {
            if (!TryCreateBlurLevel(session, context, content, target, out _blurCache)) return false;
            _blurCacheAmount = target;
            _blurLevelValid = true;
        }
        else if (!_blurFading && Math.Abs(target - _blurCacheAmount) >= BlurStep &&
                 TryCreateBlurLevel(session, context, content, target, out _blurCacheNext))
        {
            _blurCacheNextAmount = target;
            _blurFadeStartTick = tick;
            _blurFading = true;
        }

        LastFrameUsedBlurCache = true;
        if (!_blurFading)
        {
            DrawBlurLevel(session, context, content, _blurCache, _blurCacheAmount, opacity, context.HdrState);
            _blurMotion.Reset(_blurCacheAmount, tick);
            return true;
        }

        var progress = Math.Clamp((tick - _blurFadeStartTick) / BlurFadeTicks, 0, 1);
        var mix = progress * progress * (3 - 2 * progress);
        var outset = BlurOutset(Math.Max(_blurCacheAmount, _blurCacheNextAmount));
        _blurFadeFrom ??= new Transform2DEffect();
        _blurFadeTo ??= new Transform2DEffect();
        _blurCrossFade ??= new CrossFadeEffect();
        try
        {
            SetBlurFadeSource(_blurFadeFrom, content, _blurCache, _blurCacheAmount);
            SetBlurFadeSource(_blurFadeTo, content, _blurCacheNext, _blurCacheNextAmount);
            _blurCrossFade.Source1 = _blurFadeFrom;
            _blurCrossFade.Source2 = _blurFadeTo;
            _blurCrossFade.CrossFade = mix;
            var fadeRect = new Rect(-outset, -outset, RenderingWidth + 2 * outset, RenderingHeight + 2 * outset);
            if (context.HdrState.IsActive)
                session.DrawImage(_blurCrossFade, -outset, -outset, fadeRect, opacity, context.HdrState);
            else
                session.DrawImage(_blurCrossFade, -outset, -outset, fadeRect, opacity);
        }
        finally
        {
            _blurFadeFrom.Source = null;
            _blurFadeTo.Source = null;
        }

        _blurMotion.Reset(_blurCacheAmount + (_blurCacheNextAmount - _blurCacheAmount) * mix, tick);
        return true;
    }

    private bool TryCreateBlurLevel(CanvasDrawingSession session, RenderContext context, ICanvasImage content,
        float amount, out CanvasRenderTarget? cache)
    {
        cache = null;
        if (amount < MinimumCachedBlur) return true;
        if (context.BlurCacheBudget <= 0) return false;
        var outset = BlurOutset(amount);
        var width = RenderingWidth + 2 * outset;
        var height = RenderingHeight + 2 * outset;
        var dpi = session.Dpi;
        var limit = session.Device.MaximumBitmapSizeInPixels;
        if (!(width >= 1) || !(height >= 1) || width * dpi / 96 > limit || height * dpi / 96 > limit) return false;
        context.BlurCacheBudget--;
        BlurCacheBuildCount++;
        var target = new CanvasRenderTarget(session, width, height, dpi);
        try
        {
            var targetSession = target.CreateDrawingSession();
            try
            {
                targetSession.Clear(Colors.Transparent);
                _blur ??= new GaussianBlurEffect { BorderMode = EffectBorderMode.Soft };
                _blur.Source = content;
                _blur.BlurAmount = amount;
                targetSession.DrawImage(_blur, 0, 0, new Rect(-outset, -outset, width, height));
            }
            finally
            {
                targetSession?.Dispose();
            }
        }
        catch
        {
            target?.Dispose();
            throw;
        }
        finally
        {
            if (_blur is not null) _blur.Source = null;
        }

        cache = target;
        return true;
    }

    private void DrawBlurLevel(CanvasDrawingSession session, RenderContext context, ICanvasImage content, CanvasRenderTarget? cache,
        float amount, float weight, in HdrLyricFrameState hdrState)
    {
        if (cache is null)
        {
            if (hdrState.IsActive && IsTextLine)
            {
                var prevOpacity = context.ActiveLineOpacity;
                try
                {
                    context.ActiveLineOpacity = weight;
                    RenderCore(session, context);
                }
                finally
                {
                    context.ActiveLineOpacity = prevOpacity;
                }
                return;
            }

            var rect = new Rect(0, 0, RenderingWidth, RenderingHeight);
            if (hdrState.IsActive)
                session.DrawImage(content, 0, 0, rect, weight, hdrState);
            else
                session.DrawImage(content, 0, 0, rect, weight);
            return;
        }

        var outset = BlurOutset(amount);
        var blurRect = new Rect(0, 0, RenderingWidth + 2 * outset, RenderingHeight + 2 * outset);
        if (hdrState.IsActive)
            session.DrawImage(cache, -outset, -outset, blurRect, weight, hdrState);
        else
            session.DrawImage(cache, -outset, -outset, blurRect, weight);
    }

    private static void SetBlurFadeSource(Transform2DEffect effect, ICanvasImage content, CanvasRenderTarget? cache,
        float amount)
    {
        var outset = cache is null ? 0 : BlurOutset(amount);
        effect.Source = cache is null ? content : cache;
        effect.TransformMatrix = Matrix3x2.CreateTranslation(-outset, -outset);
    }

    private static Matrix4x4 CreatePerspectiveMatrix(Vector2 anchor, float angle)
    {
        var projection = Matrix4x4.Identity;
        projection.M34 = 1f / 3000;
        var center = new Vector3(anchor, 0);
        return Matrix4x4.CreateTranslation(-center) *
               Matrix4x4.CreateRotationY(angle * MathF.PI / 180) * projection * Matrix4x4.CreateTranslation(center);
    }

    private static SkiaSharp.SKMatrix CreatePerspectiveSkMatrix(Vector2 anchor, float angle)
    {
        var m = CreatePerspectiveMatrix(anchor, angle);
        return new SkiaSharp.SKMatrix(
            m.M11, m.M21, m.M41,
            m.M12, m.M22, m.M42,
            m.M14, m.M24, m.M44);
    }

    private static float BlurOutset(float amount) => MathF.Ceiling(amount * 3);

    private void ReleaseBlurLevels()
    {
        _blurCache?.Dispose();
        _blurCache = null;
        _blurCacheNext?.Dispose();
        _blurCacheNext = null;
        _blurLevelValid = false;
        _blurFading = false;
        _blurCrossFade?.Dispose();
        _blurCrossFade = null;
        _blurFadeFrom?.Dispose();
        _blurFadeFrom = null;
        _blurFadeTo?.Dispose();
        _blurFadeTo = null;
    }

    protected void ReleaseDrawingResources()
    {
        ReleaseBlurLevels();
        _opacityMotion = default;
        _scaleMotion = default;
        _blurMotion = default;
        ReleaseIdleBlur();
        _command?.Dispose(); _command = null;
        _blur?.Dispose(); _blur = null;
        _glow?.Dispose(); _glow = null;
        _perspective?.Dispose(); _perspective = null;
        _opacityTransition = default;
        _scaleTransition = default;
        _blurTransition = default;
        _glowTransition = default;
        _angleTransition = default;
    }

    public void GoToReactionState(ReactionState state, RenderContext context)
    {
        ReactionState = state;
    }
    // Sample once per visible line, before selecting the cached or dynamic drawing path.
    protected virtual void PrepareVisual(CanvasDrawingSession session, RenderContext context) { }

    private protected virtual bool RecordContent(CanvasDrawingSession parent, CanvasCommandList recording,
        RenderContext context)
    {
        using var drawing = recording.CreateDrawingSession();
        return RenderCore(drawing, context);
    }

    protected abstract bool RenderCore(CanvasDrawingSession session, RenderContext context);

    protected virtual void RenderEmphasisGlows(CanvasDrawingSession session, RenderContext context) { }

    protected virtual bool HasContent(RenderContext context) => true;

    protected virtual bool TryGetStaticSourceImage(
        CanvasDrawingSession session,
        RenderContext context,
        out ICanvasImage image)
    {
        image = null!;
        return false;
    }

    protected virtual bool TryGetRecordedImage(
        CanvasDrawingSession session,
        RenderContext context,
        out ICanvasImage image)
    {
        image = null!;
        return false;
    }

    protected virtual void OnRenderingChanged(bool rendering)
    {
        if (!rendering) ReleaseDrawingResources();
    }

    public void OnKeyFrame(CanvasDrawingSession session, RenderContext context)
    {
        UpdateTime(context.CurrentKeyframe);
        OnKeyFrameCore(session, context);
    }

    internal void UpdateTime(long time)
    {
        IsStarted = time >= StartTime;
        IsFinished = time >= EndTime;
        IsActive = IsStarted && !IsFinished;
        Hidden = HiddenOnBlur && !IsActive;
    }
    protected virtual void OnKeyFrameCore(CanvasDrawingSession session, RenderContext context)
    {

    }
    public virtual void OnRenderSizeChanged(CanvasDrawingSession session, RenderContext context)
    {

    }
    public virtual void OnTypographyChanged(CanvasDrawingSession session, RenderContext context)
    {

    }
    public virtual void Dispose() => ReleaseDrawingResources();

    public T TypographySelector<T>(Func<RenderTypography?, T?> selector, RenderContext context)
    {
        return (selector(Typography) ??
                (SourceStyle?.Type == ALRCStyleAccent.Background
                    ? selector(context.SublineTypography)
                    : default) ??
                selector(context.PreferTypography) ?? selector(RenderTypography.Default))!;
    }
}
public enum ReactionState
{
    Leave,
    Enter,
    Press
}
