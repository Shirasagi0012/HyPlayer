#nullable enable
using System;
using System.Diagnostics;
using System.Numerics;
using Avalonia;
using HyPlayer.LyricRenderer.Skia;
using SkiaSharp;

namespace HyPlayer.UI.Effects;

/// <summary>
///     SkiaSharp SKSL port of IsolationEffect (originally ported by jayfunc from
///     Storyteller-Studios/Isolation and edited by RaspberryKan).
///     Preserves the exact OkLab/OkLch color blending, F_Noise swirl, LightWave,
///     and triangular screen-space dithering math.
/// </summary>
public sealed class IsolationEffect : ICanvasImage
{
    private const int MaxOffscreenDimension = 640;

    private const string SkslSource = """
        uniform float2 resolution;
        uniform float dpiScale;
        uniform float time;
        uniform float3 color1;
        uniform float3 color2;
        uniform float3 color3;
        uniform float3 color4;
        uniform float randomValue1;
        uniform float randomValue2;
        uniform float randomValue3;
        uniform float enableLightWave;
        uniform float enableDithering;

        const float RAD_TO_DEG = 180.0 / 3.1415926;
        const float DEG_TO_RAD = 3.1415926 / 180.0;

        float hlslSmoothStep(float e0, float e1, float x) {
            float t = clamp((x - e0) / (e1 - e0), 0.0, 1.0);
            return t * t * (3.0 - 2.0 * t);
        }

        float2 rotate2d(float2 p, float a) {
            float c = cos(a);
            float s = sin(a);
            return float2(p.x * c - p.y * s, p.x * s + p.y * c);
        }

        float2 fHash(float2 p) {
            p = float2(
                dot(p, float2(2127.1, 81.17)),
                dot(p, float2(1269.5, 283.37))
            );
            return fract(sin(p) * 43758.5453);
        }

        float fNoise(float2 p) {
            float2 i = floor(p);
            float2 f = fract(p);
            float2 u = f * f * (3.0 - 2.0 * f);

            float n = mix(
                mix(
                    dot(-1.0 + 2.0 * fHash(i + float2(0.0, 0.0)), f - float2(0.0, 0.0)),
                    dot(-1.0 + 2.0 * fHash(i + float2(1.0, 0.0)), f - float2(1.0, 0.0)),
                    u.x),
                mix(
                    dot(-1.0 + 2.0 * fHash(i + float2(0.0, 1.0)), f - float2(0.0, 1.0)),
                    dot(-1.0 + 2.0 * fHash(i + float2(1.0, 1.0)), f - float2(1.0, 1.0)),
                    u.x),
                u.y);
            return 0.5 + 0.5 * n;
        }

        float normalizeHueDegrees(float h) {
            h = mod(h, 360.0);
            if (h < 0.0) h += 360.0;
            return h;
        }

        float3 okLab2Srgb(float3 c) {
            float l_ = c.x + 0.3963377774 * c.y + 0.2158037573 * c.z;
            float m_ = c.x - 0.1055613458 * c.y - 0.0638541728 * c.z;
            float s_ = c.x - 0.0894841775 * c.y - 1.2914855480 * c.z;

            float l = l_ * l_ * l_;
            float m = m_ * m_ * m_;
            float s = s_ * s_ * s_;

            float r = +4.0767416621 * l - 3.3077115913 * m + 0.2309699292 * s;
            float g = -1.2684380046 * l + 2.6097574011 * m - 0.3413193965 * s;
            float b = -0.0041960863 * l - 0.7034186147 * m + 1.7076147010 * s;

            r = r <= 0.0031308 ? 12.92 * r : 1.055 * pow(max(r, 0.0), 1.0 / 2.4) - 0.055;
            g = g <= 0.0031308 ? 12.92 * g : 1.055 * pow(max(g, 0.0), 1.0 / 2.4) - 0.055;
            b = b <= 0.0031308 ? 12.92 * b : 1.055 * pow(max(b, 0.0), 1.0 / 2.4) - 0.055;

            return clamp(float3(r, g, b), 0.0, 1.0);
        }

        float3 okLab2OkLch(float3 lab) {
            float l = lab.x;
            float a = lab.y;
            float b = lab.z;
            float c = sqrt(a * a + b * b);
            float h = normalizeHueDegrees(atan(b, a) * RAD_TO_DEG);
            if (c <= 1e-6) h = 0.0;
            return float3(l, c, h);
        }

        float3 okLch2OkLab(float3 lch) {
            float l = lch.x;
            float c = lch.y;
            float h = lch.z * DEG_TO_RAD;
            return float3(l, c * cos(h), c * sin(h));
        }

        float3 lightWave(float3 inputLab, float2 uv) {
            float2 p = -1.0 + 1.5 * uv;
            float x = p.x;
            float y = p.y;

            float3 lch = okLab2OkLch(inputLab);
            float t = time * 0.2;

            float yPhase = y / 0.3;
            float xPhase = x / 0.2;
            float timeWarp = cos(sin(t) * 2.0) * 0.1;
            float mov0Scaled = (x + y) * 0.001 + timeWarp + sin(x * 0.01);

            float c1 = sin(yPhase + 2.0 * t + randomValue1) * 0.5 - yPhase - xPhase * 0.5;
            float c2 = cos(
                c1
                + sin(mov0Scaled + t)
                + sin(y * 0.025 + t)
                + sin((x + y) * 0.01) * 3.0
                + randomValue2
            );
            float c3 = abs(sin(
                c2
                + cos(yPhase + t + xPhase + c2)
                + cos(xPhase)
                + sin(x * 0.001)
                + randomValue3
            ));

            float l = clamp(lch.x * (1.1 - 0.1 * c3), 0.0, 1.0);
            return okLab2Srgb(okLch2OkLab(float3(l, lch.y, lch.z)));
        }

        float remapTri(float v) {
            float orig = v * 2.0 - 1.0;
            float a = abs(orig);
            float r = a > 1e-6 ? orig / sqrt(a) : 0.0;
            r = max(-1.0, r);
            return r - sign(orig) + 0.5;
        }

        float3 screenSpaceDither(float2 vScreenPos, float t) {
            float dotValue = dot(float2(131.0, 312.0), vScreenPos + t);
            float3 vDither = fract(float3(dotValue) / float3(103.0, 71.0, 97.0));
            return float3(remapTri(vDither.x), remapTri(vDither.y), remapTri(vDither.z)) / 32.0;
        }

        half4 main(float2 fragCoord) {
            float2 safeRes = max(resolution, float2(1.0, 1.0));
            float2 scene = fragCoord * dpiScale;
            float2 uv = fragCoord / safeRes;

            float2 tuv = uv - 0.5;
            float degree = fNoise(float2(time * 0.1, tuv.x * tuv.y));
            tuv = rotate2d(tuv, radians((degree - 0.5) * 720.0 + 180.0));

            float frequency = 5.0;
            float amplitude = 25.0;
            float speed = time * 0.75;

            float3 dither = enableDithering > 0.5 ? screenSpaceDither(scene, time) : float3(0.0);

            tuv.x += sin(tuv.y * frequency + speed) / amplitude;
            tuv.y += sin(tuv.x * frequency * 1.5 + speed) / (amplitude * 0.5);

            float rotatedX = rotate2d(tuv, radians(-5.0)).x;
            float3 layer1 = mix(color1, color2, hlslSmoothStep(-0.3, 0.2, rotatedX));
            float3 layer2 = mix(color3, color4, hlslSmoothStep(-0.3, 0.2, rotatedX));
            float3 finalComp = mix(layer1, layer2, hlslSmoothStep(0.5, -0.3, tuv.y));

            float3 rgb = enableLightWave > 0.5
                ? lightWave(finalComp, uv)
                : okLab2Srgb(finalComp);

            return half4(half3(clamp(rgb + dither, 0.0, 1.0)), 1.0);
        }
        """;

    private static readonly Lazy<SKRuntimeEffect?> SharedEffect = new(() =>
    {
        var effect = SKRuntimeEffect.CreateShader(SkslSource, out var error);
        if (effect is null)
            Debug.WriteLine($"[IsolationEffect] SKSL compile error: {error}");
        return effect;
    });

    public Vector2 Resolution { get; set; }
    public float DpiScale { get; set; } = 1f;
    public float Time { get; set; }
    public Vector3 Color1 { get; set; }
    public Vector3 Color2 { get; set; }
    public Vector3 Color3 { get; set; }
    public Vector3 Color4 { get; set; }
    public float RandomValue1 { get; set; }
    public float RandomValue2 { get; set; }
    public float RandomValue3 { get; set; }
    public bool EnableLightWave { get; set; }
    public bool EnableDithering { get; set; } = true;
    public float BlurAmount { get; set; }

    private SKRuntimeEffectUniforms? _uniforms;
    private readonly SKPaint _paint = new() { BlendMode = SKBlendMode.Src };
    private readonly SKPaint _blurPaint = new() { BlendMode = SKBlendMode.Src };
    private readonly SKPaint _blitPaint = new() { IsAntialias = false };
    private readonly float[] _resBuf = new float[2];
    private readonly float[] _c1Buf = new float[3];
    private readonly float[] _c2Buf = new float[3];
    private readonly float[] _c3Buf = new float[3];
    private readonly float[] _c4Buf = new float[3];
    private SKSurface? _offscreenSurface;
    private SKSurface? _blurSurface;
    private GRContext? _offscreenGrContext;
    private int _offscreenWidth;
    private int _offscreenHeight;

    private static Vector3 SrgbToOkLab(Vector3 c)
    {
        var r = Math.Clamp(c.X, 0f, 1f);
        var g = Math.Clamp(c.Y, 0f, 1f);
        var b = Math.Clamp(c.Z, 0f, 1f);
        r = r <= 0.04045f ? r / 12.92f : MathF.Pow((r + 0.055f) / 1.055f, 2.4f);
        g = g <= 0.04045f ? g / 12.92f : MathF.Pow((g + 0.055f) / 1.055f, 2.4f);
        b = b <= 0.04045f ? b / 12.92f : MathF.Pow((b + 0.055f) / 1.055f, 2.4f);

        var l = 0.4122214708f * r + 0.5363325363f * g + 0.0514459929f * b;
        var m = 0.2119034982f * r + 0.6806995451f * g + 0.1073969566f * b;
        var s = 0.0883024619f * r + 0.2817188376f * g + 0.6299787005f * b;

        var l_ = MathF.Cbrt(MathF.Max(l, 0f));
        var m_ = MathF.Cbrt(MathF.Max(m, 0f));
        var s_ = MathF.Cbrt(MathF.Max(s, 0f));

        return new Vector3(
            0.2104542553f * l_ + 0.7936177850f * m_ - 0.0040720468f * s_,
            1.9779984951f * l_ - 2.4285922050f * m_ + 0.4505937099f * s_,
            0.0259040371f * l_ + 0.7827717662f * m_ - 0.8086757660f * s_);
    }

    private SKSurface? EnsureOffscreenSurface(GRContext grContext, float width, float height)
    {
        var scale = DpiScale > 0f ? DpiScale : 1f;
        var physW = MathF.Max(1f, width * scale);
        var physH = MathF.Max(1f, height * scale);
        var longest = MathF.Max(physW, physH);
        var ratio = longest > MaxOffscreenDimension ? MaxOffscreenDimension / longest : 1f;
        var targetW = Math.Clamp((int)MathF.Round(physW * ratio), 64, MaxOffscreenDimension);
        var targetH = Math.Clamp((int)MathF.Round(physH * ratio), 64, MaxOffscreenDimension);

        if (_offscreenSurface is not null &&
            ReferenceEquals(_offscreenGrContext, grContext) &&
            _offscreenWidth == targetW &&
            _offscreenHeight == targetH)
        {
            return _offscreenSurface;
        }

        _offscreenSurface?.Dispose();
        _offscreenSurface = null;
        _blurSurface?.Dispose();
        _blurSurface = null;
        _offscreenGrContext = grContext;
        _offscreenWidth = targetW;
        _offscreenHeight = targetH;

        _offscreenSurface = CreateGpuSurface(grContext, targetW, targetH);
        return _offscreenSurface;
    }

    private SKSurface? EnsureBlurSurface(GRContext grContext, int width, int height)
    {
        if (_blurSurface is not null &&
            ReferenceEquals(_offscreenGrContext, grContext) &&
            _offscreenWidth == width &&
            _offscreenHeight == height)
        {
            return _blurSurface;
        }

        _blurSurface?.Dispose();
        _blurSurface = CreateGpuSurface(grContext, width, height);
        return _blurSurface;
    }

    private static SKSurface? CreateGpuSurface(GRContext grContext, int width, int height)
    {
        var f16Info = new SKImageInfo(width, height, SKColorType.RgbaF16, SKAlphaType.Premul);
        return SKSurface.Create(grContext, true, f16Info)
               ?? SKSurface.Create(grContext, true, new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul));
    }

    public void RenderTo(SKCanvas canvas, GRContext? grContext, float opacity, Rect? sourceRect, Rect? destRect,
        CanvasImageInterpolation interpolation = CanvasImageInterpolation.Linear,
        HdrLyricFrameState idleHdrLift = default)
    {
        if (opacity <= 0.0001f) return;
        var width = destRect is { } dr ? (float)dr.Width : Resolution.X;
        var height = destRect is { } dr2 ? (float)dr2.Height : Resolution.Y;
        var x = destRect is { } dr3 ? (float)dr3.X : 0f;
        var y = destRect is { } dr4 ? (float)dr4.Y : 0f;
        if (width <= 0 || height <= 0) return;

        var effect = SharedEffect.Value;
        if (effect is null)
        {
            _paint.Shader = null;
            _paint.Color = new SKColor(
                (byte)Math.Clamp(Color1.X * 255f, 0, 255),
                (byte)Math.Clamp(Color1.Y * 255f, 0, 255),
                (byte)Math.Clamp(Color1.Z * 255f, 0, 255),
                (byte)Math.Clamp(opacity * 255f, 0, 255));
            canvas.DrawRect(x, y, width, height, _paint);
            return;
        }

        var lab1 = SrgbToOkLab(Color1);
        var lab2 = SrgbToOkLab(Color2);
        var lab3 = SrgbToOkLab(Color3);
        var lab4 = SrgbToOkLab(Color4);
        _c1Buf[0] = lab1.X; _c1Buf[1] = lab1.Y; _c1Buf[2] = lab1.Z;
        _c2Buf[0] = lab2.X; _c2Buf[1] = lab2.Y; _c2Buf[2] = lab2.Z;
        _c3Buf[0] = lab3.X; _c3Buf[1] = lab3.Y; _c3Buf[2] = lab3.Z;
        _c4Buf[0] = lab4.X; _c4Buf[1] = lab4.Y; _c4Buf[2] = lab4.Z;

        var offscreen = grContext is not null ? EnsureOffscreenSurface(grContext, width, height) : null;
        var uniforms = _uniforms ??= new SKRuntimeEffectUniforms(effect);
        uniforms["time"] = Time;
        uniforms["color1"] = _c1Buf;
        uniforms["color2"] = _c2Buf;
        uniforms["color3"] = _c3Buf;
        uniforms["color4"] = _c4Buf;
        uniforms["randomValue1"] = RandomValue1;
        uniforms["randomValue2"] = RandomValue2;
        uniforms["randomValue3"] = RandomValue3;
        uniforms["enableLightWave"] = EnableLightWave ? 1f : 0f;

        if (offscreen is not null)
        {
            _resBuf[0] = _offscreenWidth;
            _resBuf[1] = _offscreenHeight;
            uniforms["resolution"] = _resBuf;
            uniforms["dpiScale"] = 1f;
            uniforms["enableDithering"] = 0f;

            using var shader = effect.ToShader(uniforms);
            _paint.Shader = shader;
            _paint.Color = SKColors.White;
            offscreen.Canvas.DrawRect(0, 0, _offscreenWidth, _offscreenHeight, _paint);
            _paint.Shader = null;

            using var snapshot = offscreen.Snapshot();
            SKImage outputImage = snapshot;
            SKImage? blurredSnapshot = null;
            if (BlurAmount > 0.001f && grContext is not null)
            {
                var blurSurface = EnsureBlurSurface(grContext, _offscreenWidth, _offscreenHeight);
                if (blurSurface is not null)
                {
                    var sigmaX = BlurAmount * (_offscreenWidth / width);
                    var sigmaY = BlurAmount * (_offscreenHeight / height);
                    using var clampedShader = snapshot.ToShader(
                        SKShaderTileMode.Clamp,
                        SKShaderTileMode.Clamp,
                        new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None));
                    using var shaderFilter = SKImageFilter.CreateShader(clampedShader);
                    using var blurFilter = SKImageFilter.CreateBlur(
                        sigmaX,
                        sigmaY,
                        SKShaderTileMode.Clamp,
                        shaderFilter,
                        new SKRect(0, 0, _offscreenWidth, _offscreenHeight));
                    _blurPaint.ImageFilter = blurFilter;
                    blurSurface.Canvas.DrawRect(0, 0, _offscreenWidth, _offscreenHeight, _blurPaint);
                    _blurPaint.ImageFilter = null;
                    blurredSnapshot = blurSurface.Snapshot();
                    outputImage = blurredSnapshot;
                }
            }

            try
            {
                _blitPaint.Color = new SKColor(255, 255, 255, (byte)Math.Clamp(MathF.Round(opacity * 255f), 0, 255));
                _blitPaint.IsDither = EnableDithering;
                canvas.DrawImage(
                    outputImage,
                    new SKRect(0, 0, _offscreenWidth, _offscreenHeight),
                    new SKRect(x, y, x + width, y + height),
                    new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None),
                    _blitPaint);
            }
            finally
            {
                blurredSnapshot?.Dispose();
            }
            return;
        }

        _resBuf[0] = width; _resBuf[1] = height;
        uniforms["resolution"] = _resBuf;
        uniforms["dpiScale"] = DpiScale > 0 ? DpiScale : 1f;
        uniforms["enableDithering"] = EnableDithering ? 1f : 0f;

        using var directShader = effect.ToShader(uniforms);
        _paint.Shader = directShader;
        _paint.Color = new SKColor(255, 255, 255, (byte)Math.Clamp(MathF.Round(opacity * 255f), 0, 255));
        var save = canvas.Save();
        try
        {
            if (x != 0f || y != 0f) canvas.Translate(x, y);
            canvas.DrawRect(0, 0, width, height, _paint);
        }
        finally
        {
            _paint.Shader = null;
            canvas.RestoreToCount(save);
        }
    }

    public void Dispose()
    {
        _offscreenSurface?.Dispose();
        _offscreenSurface = null;
        _blurSurface?.Dispose();
        _blurSurface = null;
        _offscreenGrContext = null;
        _uniforms?.Dispose();
        _uniforms = null;
        _paint.Dispose();
        _blurPaint.Dispose();
        _blitPaint.Dispose();
    }
}
