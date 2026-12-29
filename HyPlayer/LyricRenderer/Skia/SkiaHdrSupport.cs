#nullable enable
using System;
using System.Diagnostics;
using System.Numerics;
using Avalonia.Media;
using SkiaSharp;

namespace HyPlayer.LyricRenderer.Skia;

/// <summary>
/// Unclamped SkiaSharp HDR compositing primitives targeting AvaloniaHDR's RgbaF16 / Extended sRGB
/// composition layer. All additive paths preserve destination alpha (dst.a == 1.0) so the final
/// Extended sRGB -> ScRgbLinear / Rec.2020 PQ presentation blit never divides by a > 1.0.
/// </summary>
internal static class SkiaHdrSupport
{
    private const string ConstantPremulSksl = """
        uniform float4 premulColor;
        half4 main(float2 p) {
            return half4(premulColor);
        }
        """;

    private const string SpatialRevealSksl = """
        uniform float x0;
        uniform float dir;
        uniform float invFeather;
        uniform float gate;
        uniform float4 idlePremul;
        uniform float4 litPremul;
        half4 main(float2 p) {
            float d = (p.x - x0) * dir;
            float w;
            if (d <= 0.0) {
                w = gate;
            } else if (invFeather <= 0.0) {
                w = 0.0;
            } else {
                float u = clamp(d * invFeather, 0.0, 1.0);
                float inv = 1.0 - u;
                float inv2 = inv * inv;
                w = inv2 * inv2 * gate;
            }
            return half4(mix(idlePremul, litPremul, w));
        }
        """;

    private const string SpatialGlowMaskSksl = """
        uniform float x0;
        uniform float dir;
        uniform float invFeather;
        uniform float strength;
        half4 main(float2 p) {
            float d = (p.x - x0) * dir;
            float w;
            if (d <= 0.0) {
                w = 1.0;
            } else if (invFeather <= 0.0) {
                w = 0.0;
            } else {
                float u = clamp(d * invFeather, 0.0, 1.0);
                float inv = 1.0 - u;
                float inv2 = inv * inv;
                w = inv2 * inv2;
            }
            float m = clamp(w * strength, 0.0, 1.0);
            return half4(m, m, m, m);
        }
        """;

    private const string IdleImageLiftSksl = """
        uniform float opacity;
        uniform float maxLift;
        uniform float rgbBoost;
        half4 main(half4 c) {
            half4 s = c * half(opacity);
            half boost = mix(half(rgbBoost), half(1.0), smoothstep(half(0.25), half(0.55), s.a));
            half3 rgb = s.rgb * boost;
            half peak = max(rgb.r, max(rgb.g, rgb.b));
            half a = max(half(0.0), s.a - min(half(maxLift), peak));
            return half4(rgb, a);
        }
        """;

    private const string HdrGlowThresholdSksl = """
        half4 main(half4 c) {
            // Run BEFORE blur so faint idle/translation text is suppressed while the full
            // Gaussian bloom tail of focused/emphasis glyphs stays completely intact after blur.
            half intensity = max(c.a, max(c.r, max(c.g, c.b)));
            half mask = smoothstep(half(0.35), half(0.75), intensity);
            return half4(mask, mask, mask, mask);
        }
        """;

    private const string LinearBloomBlenderSksl = """
        uniform float3 linearGlow;
        uniform float isLinearTarget;
        float srgbToLin(float e) {
            float a = abs(e);
            float r = a <= 0.04045 ? a / 12.92 : pow((a + 0.055) / 1.055, 2.4);
            return e < 0.0 ? -r : r;
        }
        float linToSrgb(float l) {
            float a = abs(l);
            float r = a <= 0.0031308 ? 12.92 * a : 1.055 * pow(a, 1.0 / 2.4) - 0.055;
            return l < 0.0 ? -r : r;
        }
        half4 main(half4 src, half4 dst) {
            float m = float(src.a);
            if (m <= 0.0001) return dst;
            if (isLinearTarget > 0.5) {
                return half4(dst.rgb + half3(linearGlow * m), dst.a);
            }
            float3 d = float3(srgbToLin(float(dst.r)), srgbToLin(float(dst.g)), srgbToLin(float(dst.b)));
            float3 o = d + linearGlow * m;
            return half4(half(linToSrgb(o.r)), half(linToSrgb(o.g)), half(linToSrgb(o.b)), dst.a);
        }
        """;

    private const string BloomCombineSksl = """
        uniform shader innerMask;
        uniform shader outerMask;
        uniform float outerWeight;
        half4 main(float2 p) {
            half m = innerMask.eval(p).a + outerMask.eval(p).a * half(outerWeight);
            return half4(half(0.0), half(0.0), half(0.0), m);
        }
        """;

    private static readonly Lazy<SKRuntimeEffect?> ConstantPremulEffect = new(() => CompileShader(ConstantPremulSksl, nameof(ConstantPremulEffect)));
    private static readonly Lazy<SKRuntimeEffect?> SpatialRevealEffect = new(() => CompileShader(SpatialRevealSksl, nameof(SpatialRevealEffect)));
    private static readonly Lazy<SKRuntimeEffect?> SpatialGlowMaskEffect = new(() => CompileShader(SpatialGlowMaskSksl, nameof(SpatialGlowMaskEffect)));
    private static readonly Lazy<SKRuntimeEffect?> IdleImageLiftEffect = new(() => CompileColorFilter(IdleImageLiftSksl, nameof(IdleImageLiftEffect)));
    private static readonly Lazy<SKRuntimeEffect?> HdrGlowThresholdEffect = new(() => CompileColorFilter(HdrGlowThresholdSksl, nameof(HdrGlowThresholdEffect)));
    private static readonly Lazy<SKRuntimeEffect?> LinearBloomBlenderEffect = new(() => CompileBlender(LinearBloomBlenderSksl, nameof(LinearBloomBlenderEffect)));
    private static readonly Lazy<SKRuntimeEffect?> BloomCombineEffect = new(() => CompileShader(BloomCombineSksl, nameof(BloomCombineEffect)));
    private static readonly Lazy<SKImageFilter?> CachedPreBlurThresholdFilter = new(() =>
    {
        var effect = HdrGlowThresholdEffect.Value;
        if (effect is null) return null;
        using var cf = effect.ToColorFilter(new SKRuntimeEffectUniforms(effect));
        return cf is not null ? SKImageFilter.CreateColorFilter(cf) : null;
    });

    private static SKRuntimeEffect? CompileBlender(string sksl, string name)
    {
        var effect = SKRuntimeEffect.CreateBlender(sksl, out var err);
        if (effect is null)
            Debug.WriteLine($"[SkiaHdrSupport] {name} compile error: {err}");
        return effect;
    }

    private static SKRuntimeEffect? CompileShader(string sksl, string name)
    {
        var effect = SKRuntimeEffect.CreateShader(sksl, out var err);
        if (effect is null)
            Debug.WriteLine($"[SkiaHdrSupport] {name} compile error: {err}");
        return effect;
    }

    private static SKRuntimeEffect? CompileColorFilter(string sksl, string name)
    {
        var effect = SKRuntimeEffect.CreateColorFilter(sksl, out var err);
        if (effect is null)
            Debug.WriteLine($"[SkiaHdrSupport] {name} compile error: {err}");
        return effect;
    }

    /// <summary>
    /// Computes the decoupled premultiplied Extended sRGB (rgb, blendAlpha) for focused/highlighted lyrics.
    /// Uses hue-preserving uniform channel scaling and rides over bright fluid up to MaxEncoded.
    /// </summary>
    public static Vector4 ComputeFocusPremul(Color color, in HdrLyricFrameState hdr, float extraOpacity = 1f)
    {
        var a = (color.A / 255f) * Math.Clamp(extraOpacity, 0f, 1f);
        if (a <= 0.0001f) return Vector4.Zero;

        var r = color.R / 255f;
        var g = color.G / 255f;
        var b = color.B / 255f;

        var scale = hdr.FocusBaseEncoded * a;
        var blendAlpha = hdr.FocusBlendAlpha * a;

        var pr = r * scale;
        var pg = g * scale;
        var pb = b * scale;

        if (hdr.IsLinearTarget)
        {
            pr = HdrLyricFrameState.ExtendedSrgbToLinear(pr);
            pg = HdrLyricFrameState.ExtendedSrgbToLinear(pg);
            pb = HdrLyricFrameState.ExtendedSrgbToLinear(pb);
        }

        return new Vector4(pr, pg, pb, blendAlpha);
    }

    /// <summary>
    /// Computes the premultiplied Extended sRGB (rgb, blendAlpha) for idle/unsung lyrics.
    /// Transparent white/colored text lifts smoothly into HDR over bright fluid (a_blend -> 0)
    /// while matching original opacity over dark backgrounds and never overtaking focused lyrics.
    /// </summary>
    public static Vector4 ComputeIdlePremul(Color color, in HdrLyricFrameState hdr, float extraOpacity = 1f)
    {
        var a = (color.A / 255f) * Math.Clamp(extraOpacity, 0f, 1f);
        if (a <= 0.0001f) return Vector4.Zero;

        var boost = Lerp(hdr.IdleRgbBoost, 1f, SmoothStep(0.25f, 0.55f, a));
        var pr = (color.R / 255f) * a * boost;
        var pg = (color.G / 255f) * a * boost;
        var pb = (color.B / 255f) * a * boost;
        var peak = MathF.Max(pr, MathF.Max(pg, pb));
        var blendAlpha = MathF.Max(0f, a - MathF.Min(hdr.IdleMaxLiftEncoded, peak));

        if (hdr.IsLinearTarget)
        {
            pr = HdrLyricFrameState.ExtendedSrgbToLinear(pr);
            pg = HdrLyricFrameState.ExtendedSrgbToLinear(pg);
            pb = HdrLyricFrameState.ExtendedSrgbToLinear(pb);
        }

        return new Vector4(pr, pg, pb, blendAlpha);
    }

    /// <summary>
    /// Computes the physical linear-light RGB intensity (in SDR-white multiples) for HDR bloom,
    /// proportional to the text's excess luminance above SDR white (1.0x).
    /// </summary>
    public static Vector3 ComputeLinearGlowRgb(Color color, float opacity, in HdrLyricFrameState hdr, float bloomMultiplier = 1f)
    {
        if (hdr.GlowEncodedScale <= 0.0001f || bloomMultiplier <= 0.0001f) return Vector3.Zero;
        var strength = (color.A / 255f) * Math.Clamp(opacity, 0f, 1f) * hdr.GlowEncodedScale * bloomMultiplier;
        if (strength <= 0.0001f) return Vector3.Zero;

        var r = HdrLyricFrameState.ExtendedSrgbToLinear(color.R / 255f) * strength;
        var g = HdrLyricFrameState.ExtendedSrgbToLinear(color.G / 255f) * strength;
        var b = HdrLyricFrameState.ExtendedSrgbToLinear(color.B / 255f) * strength;

        // Soft hue-preserving cap relative to excess headroom so bloom stays crisp and optical.
        var excessHeadroom = MathF.Max(0.25f, MathF.Min(hdr.SurfaceHeadroom, hdr.EffectiveHeadroom * 1.25f) - 1f);
        var maxLinearGlow = excessHeadroom * (0.45f * Math.Clamp(bloomMultiplier, 0.5f, 2f));
        var peak = MathF.Max(r, MathF.Max(g, b));
        if (peak > maxLinearGlow && peak > 1e-4f)
        {
            var s = maxLinearGlow / peak;
            r *= s;
            g *= s;
            b *= s;
        }

        return new Vector3(r, g, b);
    }

    public static float GetInnerBloomSigma(float baseBlurAmount) =>
        Math.Clamp(baseBlurAmount * 0.65f, 2.5f, 8f);

    public static float GetOuterBloomSigma(float baseBlurAmount) =>
        Math.Clamp(MathF.Max(14f, baseBlurAmount * 2.6f), 12f, 38f);

    public static float GetOuterBloomOutset(float baseBlurAmount) =>
        MathF.Ceiling(GetOuterBloomSigma(baseBlurAmount) * 2.5f);

    /// <summary>
    /// Computes the premultiplied Extended sRGB (or linear ScRGB) color for the peak of the
    /// active-singing highlight window, lifting luminance gently above base focused lyrics while
    /// staying inside display headroom and gentler than long-note emphasis.
    /// </summary>
    public static Vector4 ComputeActiveHighlightFocusPremul(
        Color color,
        in HdrLyricFrameState hdr,
        float extraOpacity,
        float boost)
    {
        var b = Math.Clamp(boost, 0f, 1f);
        if (b <= 0.0001f)
            return ComputeFocusPremul(color, hdr, extraOpacity);

        var baseLin = HdrLyricFrameState.ExtendedSrgbToLinear(hdr.FocusBaseEncoded);
        var maxCap = MathF.Min(hdr.SurfaceHeadroom, MathF.Max(hdr.EffectiveHeadroom, baseLin * 1.25f));
        var targetLin = MathF.Min(maxCap, baseLin * (1f + 0.70f * b));
        var targetEncoded = HdrLyricFrameState.LinearToExtendedSrgb(targetLin);
        var boostedHdr = hdr with
        {
            FocusBaseEncoded = targetEncoded,
            FocusBlendAlpha = MathF.Min(1f, hdr.FocusBlendAlpha + (1f - hdr.FocusBlendAlpha) * 0.25f * b)
        };
        return ComputeFocusPremul(color, boostedHdr, extraOpacity);
    }

    /// <summary>
    /// Computes the premultiplied Extended sRGB (or linear ScRGB) color for the Stage-2 sustain
    /// resonance climax, climbing smoothly above Stage-1 active highlight within display headroom.
    /// </summary>
    public static Vector4 ComputeSustainHighlightFocusPremul(
        Color color,
        in HdrLyricFrameState hdr,
        float extraOpacity,
        float activeBoost,
        float sustainIntensity)
    {
        var b = Math.Clamp(activeBoost, 0f, 1f);
        var s = Math.Clamp(sustainIntensity, 0f, 1.5f);
        if (s <= 0.0001f)
            return ComputeActiveHighlightFocusPremul(color, hdr, extraOpacity, b);

        var baseLin = HdrLyricFrameState.ExtendedSrgbToLinear(hdr.FocusBaseEncoded);
        var maxCap = MathF.Min(hdr.SurfaceHeadroom, MathF.Max(hdr.EffectiveHeadroom, baseLin * 1.55f));
        var targetLin = MathF.Min(maxCap, baseLin * (1f + 0.70f * b + 0.55f * s));
        var targetEncoded = HdrLyricFrameState.LinearToExtendedSrgb(targetLin);
        var boostedHdr = hdr with
        {
            FocusBaseEncoded = targetEncoded,
            FocusBlendAlpha = MathF.Min(1f, hdr.FocusBlendAlpha + (1f - hdr.FocusBlendAlpha) * MathF.Min(1f, 0.25f * b + 0.45f * s))
        };
        return ComputeFocusPremul(color, boostedHdr, extraOpacity);
    }

    public static Vector4 ComputeSdrPremul(Color color, float extraOpacity = 1f)
    {
        var a = (color.A / 255f) * Math.Clamp(extraOpacity, 0f, 1f);
        if (a <= 0.0001f) return Vector4.Zero;
        return new Vector4((color.R / 255f) * a, (color.G / 255f) * a, (color.B / 255f) * a, a);
    }

    public static Vector4 ComputeSdrActiveHighlightPremul(Color color, float extraOpacity, float boost)
    {
        var b = Math.Clamp(boost, 0f, 1f);
        var baseA = (color.A / 255f) * Math.Clamp(extraOpacity, 0f, 1f);
        if (baseA <= 0.0001f) return Vector4.Zero;
        if (b <= 0.0001f) return ComputeSdrPremul(color, extraOpacity);
        var r = color.R / 255f;
        var g = color.G / 255f;
        var bl = color.B / 255f;
        var lift = b * 0.45f;
        r += (1f - r) * lift;
        g += (1f - g) * lift;
        bl += (1f - bl) * lift;
        var a = MathF.Min(1f, baseA + (1f - baseA) * b * 0.35f);
        return new Vector4(r * a, g * a, bl * a, a);
    }

    public static Color ComputeSdrActiveHighlightColor(Color color, float boost)
    {
        var b = Math.Clamp(boost, 0f, 1f);
        if (b <= 0.0001f) return color;
        var lift = b * 0.45f;
        var r = (byte)Math.Clamp(MathF.Round(color.R + (255 - color.R) * lift), 0, 255);
        var g = (byte)Math.Clamp(MathF.Round(color.G + (255 - color.G) * lift), 0, 255);
        var bl = (byte)Math.Clamp(MathF.Round(color.B + (255 - color.B) * lift), 0, 255);
        var a = (byte)Math.Clamp(MathF.Round(color.A + (255 - color.A) * b * 0.35f), 0, 255);
        return Color.FromArgb(a, r, g, bl);
    }

    public static SKShader? CreateConstantPremulShader(Vector4 premul)
    {
        SKRuntimeEffectUniforms? scratch = null;
        return CreateConstantPremulShader(premul, ref scratch);
    }

    private static SKShader? CreateConstantPremulShader(Vector4 premul, ref SKRuntimeEffectUniforms? scratch)
    {
        var effect = ConstantPremulEffect.Value;
        if (effect is null) return null;
        var uniforms = scratch ??= new SKRuntimeEffectUniforms(effect);
        uniforms["premulColor"] = (ReadOnlySpan<float>)[premul.X, premul.Y, premul.Z, premul.W];
        return effect.ToShader(uniforms);
    }

    // Each focused renderer owns its scratch values. ToShader snapshots them.
    internal sealed class ShaderParameters
    {
        private SKRuntimeEffectUniforms? _constant;
        private SKRuntimeEffectUniforms? _reveal;
        private SKRuntimeEffectUniforms? _mask;

        public SKShader? CreateConstantPremulShader(Vector4 premul) =>
            SkiaHdrSupport.CreateConstantPremulShader(premul, ref _constant);

        public SKShader? CreateSpatialRevealShader(
            float x0,
            float dir,
            float invFeather,
            float gate,
            Vector4 idlePremul,
            Vector4 litPremul)
        {
            var effect = SpatialRevealEffect.Value;
            if (effect is null) return null;
            var uniforms = _reveal ??= new SKRuntimeEffectUniforms(effect);
            uniforms["x0"] = x0;
            uniforms["dir"] = dir;
            uniforms["invFeather"] = invFeather;
            uniforms["gate"] = Math.Clamp(gate, 0f, 1f);
            uniforms["idlePremul"] = (ReadOnlySpan<float>)[idlePremul.X, idlePremul.Y, idlePremul.Z, idlePremul.W];
            uniforms["litPremul"] = (ReadOnlySpan<float>)[litPremul.X, litPremul.Y, litPremul.Z, litPremul.W];
            return effect.ToShader(uniforms);
        }

        public SKShader? CreateSpatialGlowMaskShader(
            float x0,
            float dir,
            float invFeather,
            float strength)
        {
            var effect = SpatialGlowMaskEffect.Value;
            if (effect is null) return null;
            var uniforms = _mask ??= new SKRuntimeEffectUniforms(effect);
            uniforms["x0"] = x0;
            uniforms["dir"] = dir;
            uniforms["invFeather"] = invFeather;
            uniforms["strength"] = Math.Clamp(strength, 0f, 1f);
            return effect.ToShader(uniforms);
        }
    }

    public static SKColorFilter? CreateIdleImageLiftColorFilter(float opacity, in HdrLyricFrameState hdr)
    {
        var effect = IdleImageLiftEffect.Value;
        if (effect is null) return null;
        var uniforms = new SKRuntimeEffectUniforms(effect)
        {
            ["opacity"] = Math.Clamp(opacity, 0f, 1f),
            ["maxLift"] = hdr.IdleMaxLiftEncoded,
            ["rgbBoost"] = hdr.IdleRgbBoost
        };
        return effect.ToColorFilter(uniforms);
    }

    public static SKRuntimeEffect? GetBloomCombineEffect() => BloomCombineEffect.Value;

    public static SKImageFilter? CreateHdrBloomBlurFilter(float blurAmount) =>
        CreateHdrBloomBlurFilter(blurAmount, blurAmount);

    public static SKImageFilter? CreateHdrBloomBlurFilter(float sigmaX, float sigmaY)
    {
        var preThreshold = CachedPreBlurThresholdFilter.Value;
        return SKImageFilter.CreateBlur(sigmaX, sigmaY, SKShaderTileMode.Decal, preThreshold);
    }

    public static SKImageFilter? CreateHdrDirectBlurFilter(float sigmaX, float sigmaY) =>
        SKImageFilter.CreateBlur(sigmaX, sigmaY, SKShaderTileMode.Decal);

    public static SKImageFilter? CreateHdrOuterCascadeBlurFilter(float sigmaX, float sigmaY) =>
        SKImageFilter.CreateBlur(sigmaX, sigmaY, SKShaderTileMode.Decal);

    public static SKBlender? CreateLinearBloomBlender(Vector3 linearGlowRgb, bool isLinearTarget)
    {
        var effect = LinearBloomBlenderEffect.Value;
        if (effect is null) return null;
        var uniforms = new SKRuntimeEffectUniforms(effect)
        {
            ["linearGlow"] = new[] { linearGlowRgb.X, linearGlowRgb.Y, linearGlowRgb.Z },
            ["isLinearTarget"] = isLinearTarget ? 1f : 0f
        };
        return effect.ToBlender(uniforms);
    }

    private struct IdleLiftCacheEntry
    {
        public int Opacity;
        public int Lift;
        public int Boost;
        public SKColorFilter? Filter;
    }

    private const int IdleLiftCacheCapacity = 16;
    [ThreadStatic]
    private static SKPaint? _sharedIdleLiftPaint;
    [ThreadStatic]
    private static IdleLiftCacheEntry[]? _idleLiftCache;
    [ThreadStatic]
    private static int _idleLiftCacheCursor;

    /// <summary>
    /// Returns a thread-local SKPaint configured with the idle additive-lift SKColorFilter.
    /// Uses a small ring cache so multiple visible idle lines with distinct opacities never thrash.
    /// </summary>
    public static SKPaint? GetSharedIdleLiftPaint(float opacity, in HdrLyricFrameState hdr)
    {
        if (!hdr.IsActive) return null;
        var qOp = (int)MathF.Round(Math.Clamp(opacity, 0f, 1f) * 255f);
        var qLift = (int)MathF.Round(hdr.IdleMaxLiftEncoded * 500f);
        var qBoost = (int)MathF.Round(hdr.IdleRgbBoost * 500f);

        var cache = _idleLiftCache ??= new IdleLiftCacheEntry[IdleLiftCacheCapacity];
        SKColorFilter? filter = null;
        for (var i = 0; i < cache.Length; i++)
        {
            if (cache[i].Filter is not null &&
                cache[i].Opacity == qOp &&
                cache[i].Lift == qLift &&
                cache[i].Boost == qBoost)
            {
                filter = cache[i].Filter;
                break;
            }
        }

        if (filter is null)
        {
            filter = CreateIdleImageLiftColorFilter(qOp / 255f, hdr);
            if (filter is null) return null;
            var slot = _idleLiftCacheCursor;
            _idleLiftCacheCursor = (slot + 1) % cache.Length;
            cache[slot].Filter?.Dispose();
            cache[slot] = new IdleLiftCacheEntry
            {
                Opacity = qOp,
                Lift = qLift,
                Boost = qBoost,
                Filter = filter
            };
        }

        var paint = _sharedIdleLiftPaint ??= new SKPaint();
        paint.Reset();
        paint.IsAntialias = true;
        paint.BlendMode = SKBlendMode.SrcOver;
        paint.ColorFilter = filter;
        return paint;
    }

    private struct PremulCacheEntry
    {
        public Vector4 Key;
        public SKShader? Shader;
    }

    private const int PremulCacheCapacity = 16;
    [ThreadStatic]
    private static SKPaint? _sharedPremulPaint;
    [ThreadStatic]
    private static PremulCacheEntry[]? _premulCache;
    [ThreadStatic]
    private static int _premulCacheCursor;

    /// <summary>
    /// Returns a thread-local SKPaint configured with an unclamped constant premultiplied shader.
    /// Uses a small ring cache so idle/focus/translation/per-line opacities never thrash.
    /// </summary>
    public static SKPaint? GetSharedPremulPaint(Vector4 premul, SKPaintStyle style = SKPaintStyle.Fill, float strokeWidth = 1f)
    {
        var cache = _premulCache ??= new PremulCacheEntry[PremulCacheCapacity];
        SKShader? shader = null;
        for (var i = 0; i < cache.Length; i++)
        {
            if (cache[i].Shader is not null &&
                Vector4.DistanceSquared(cache[i].Key, premul) <= 1e-8f)
            {
                shader = cache[i].Shader;
                break;
            }
        }

        if (shader is null)
        {
            shader = CreateConstantPremulShader(premul);
            if (shader is null) return null;
            var slot = _premulCacheCursor;
            _premulCacheCursor = (slot + 1) % cache.Length;
            cache[slot].Shader?.Dispose();
            cache[slot] = new PremulCacheEntry
            {
                Key = premul,
                Shader = shader
            };
        }

        var paint = _sharedPremulPaint ??= new SKPaint();
        paint.Reset();
        paint.IsAntialias = true;
        paint.Style = style;
        paint.StrokeWidth = strokeWidth;
        paint.BlendMode = SKBlendMode.SrcOver;
        paint.Shader = shader;
        return paint;
    }

    private static float SmoothStep(float e0, float e1, float x)
    {
        var t = Math.Clamp((x - e0) / MathF.Max(e1 - e0, 1e-6f), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static float Lerp(float a, float b, float t) => a + (b - a) * t;
}
