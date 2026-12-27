using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace HyPlayer.UI.Controls;

/// <summary>
/// Progressive vertical backdrop blur (0 at top edge -> strong frost at bottom edge)
/// combined with a vertical tint gradient overlay in a single SKSL pass.
/// Replaces UWP's 8-layer LinearGradientBlurVisualHelper + OpacityGradientBrush around the floating PlayBar.
/// </summary>
public sealed class ProgressiveBlurControl : Control
{
    public static readonly StyledProperty<bool> IsBlurEnabledProperty =
        AvaloniaProperty.Register<ProgressiveBlurControl, bool>(nameof(IsBlurEnabled), true);

    public static readonly StyledProperty<Color> GradientColorProperty =
        AvaloniaProperty.Register<ProgressiveBlurControl, Color>(nameof(GradientColor), Color.FromArgb(0xDD, 0x00, 0x00, 0x00));

    /// <summary>
    /// Controls overall fade of the blur and gradient without setting Visual.Opacity &lt; 1,
    /// avoiding an Avalonia offscreen compositing layer that would hide the underlying backdrop.
    /// </summary>
    public static readonly StyledProperty<double> EffectOpacityProperty =
        AvaloniaProperty.Register<ProgressiveBlurControl, double>(nameof(EffectOpacity), 1.0);

    public static readonly StyledProperty<double> MaxBlurStrengthProperty =
        AvaloniaProperty.Register<ProgressiveBlurControl, double>(nameof(MaxBlurStrength), 1.0);

    private readonly PyramidResources _resources = new();

    private static readonly Lazy<SKRuntimeEffect?> SharedShaderEffect = new(CompileProgressiveShader);

    static ProgressiveBlurControl()
    {
        AffectsRender<ProgressiveBlurControl>(
            IsBlurEnabledProperty,
            GradientColorProperty,
            EffectOpacityProperty,
            MaxBlurStrengthProperty);
    }

    public ProgressiveBlurControl()
    {
        IsHitTestVisible = false;
    }

    public bool IsBlurEnabled
    {
        get => GetValue(IsBlurEnabledProperty);
        set => SetValue(IsBlurEnabledProperty, value);
    }

    public Color GradientColor
    {
        get => GetValue(GradientColorProperty);
        set => SetValue(GradientColorProperty, value);
    }

    public double EffectOpacity
    {
        get => GetValue(EffectOpacityProperty);
        set => SetValue(EffectOpacityProperty, value);
    }

    public double MaxBlurStrength
    {
        get => GetValue(MaxBlurStrengthProperty);
        set => SetValue(MaxBlurStrengthProperty, value);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        _resources.MarkForDispose();
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        var effectOpacity = (float)Math.Clamp(EffectOpacity, 0.0, 1.0);
        if (effectOpacity <= 0.001f)
            return;

        var gradientColor = GradientColor;
        var strength = (float)Math.Clamp(MaxBlurStrength, 0.0, 2.0);
        var enableBlur = IsBlurEnabled && strength > 0.01f;

        context.Custom(new ProgressiveBlurDrawOperation(
            bounds,
            enableBlur,
            new SKColor(gradientColor.R, gradientColor.G, gradientColor.B, gradientColor.A),
            effectOpacity,
            strength,
            _resources));
    }

    private static SKRuntimeEffect? CompileProgressiveShader()
    {
        const string sksl = """
            uniform shader img0;
            uniform shader img1;
            uniform shader img2;
            uniform shader img3;
            uniform float2 resolution;
            uniform half4 gradientColor;
            uniform float effectOpacity;

            half4 main(float2 coord) {
                float t = clamp(coord.y / max(resolution.y, 1.0), 0.0, 1.0);
                // Smooth perceptual ramp from 0 blur at top edge to deep frost at bottom edge
                float p = t * t * (3.0 - 2.0 * t);
                float stage = p * 3.0;

                half4 baseColor = img0.eval(coord);
                half4 blurred;
                if (stage < 1.0) {
                    blurred = mix(baseColor, img1.eval(coord), half(stage));
                } else if (stage < 2.0) {
                    blurred = mix(img1.eval(coord), img2.eval(coord), half(stage - 1.0));
                } else {
                    blurred = mix(img2.eval(coord), img3.eval(coord), half(stage - 2.0));
                }

                // Vertical tint gradient overlay (0 at top -> GradientColor at bottom)
                float gradT = pow(t, 1.35);
                half gradA = gradientColor.a * half(gradT);
                half3 tinted = mix(blurred.rgb, gradientColor.rgb, gradA);

                // Smooth fade controlled via uniform rather than Visual.Opacity
                half3 finalRgb = mix(baseColor.rgb, tinted, half(effectOpacity));
                return half4(finalRgb, 1.0);
            }
            """;

        var effect = SKRuntimeEffect.CreateShader(sksl, out _);
        return effect;
    }

    private sealed class PyramidResources
    {
        private readonly object _gate = new();
        private GRContext? _lastGrContext;
        private SKSurface? _level1;
        private SKSurface? _level2;
        private SKSurface? _level3;
        private int _w1, _h1, _w2, _h2, _w3, _h3;
        private bool _pendingDispose;

        public void MarkForDispose()
        {
            lock (_gate)
            {
                _pendingDispose = true;
            }
        }

        public bool EnsureSurfaces(GRContext? grContext, int baseW, int baseH, out SKSurface? s1, out SKSurface? s2, out SKSurface? s3)
        {
            lock (_gate)
            {
                if (_pendingDispose || !ReferenceEquals(_lastGrContext, grContext))
                {
                    DisposeLocked();
                    _pendingDispose = false;
                    _lastGrContext = grContext;
                }

                var w1 = Math.Max(2, (baseW + 1) / 2);
                var h1 = Math.Max(2, (baseH + 1) / 2);
                var w2 = Math.Max(2, (w1 + 1) / 2);
                var h2 = Math.Max(2, (h1 + 1) / 2);
                var w3 = Math.Max(2, (w2 + 1) / 2);
                var h3 = Math.Max(2, (h2 + 1) / 2);

                if (_level1 is null || _w1 != w1 || _h1 != h1)
                {
                    _level1?.Dispose();
                    _level1 = CreateSurface(grContext, w1, h1);
                    _w1 = w1;
                    _h1 = h1;
                }

                if (_level2 is null || _w2 != w2 || _h2 != h2)
                {
                    _level2?.Dispose();
                    _level2 = CreateSurface(grContext, w2, h2);
                    _w2 = w2;
                    _h2 = h2;
                }

                if (_level3 is null || _w3 != w3 || _h3 != h3)
                {
                    _level3?.Dispose();
                    _level3 = CreateSurface(grContext, w3, h3);
                    _w3 = w3;
                    _h3 = h3;
                }

                s1 = _level1;
                s2 = _level2;
                s3 = _level3;
                return s1 is not null && s2 is not null && s3 is not null;
            }
        }

        private static SKSurface? CreateSurface(GRContext? grContext, int width, int height)
        {
            var info = new SKImageInfo(width, height, SKColorType.Bgra8888, SKAlphaType.Premul);
            if (grContext is not null)
            {
                var gpu = SKSurface.Create(grContext, true, info);
                if (gpu is not null)
                    return gpu;
            }

            return SKSurface.Create(info);
        }

        private void DisposeLocked()
        {
            _level1?.Dispose();
            _level2?.Dispose();
            _level3?.Dispose();
            _level1 = null;
            _level2 = null;
            _level3 = null;
            _w1 = _h1 = _w2 = _h2 = _w3 = _h3 = 0;
        }
    }

    private sealed class ProgressiveBlurDrawOperation : ICustomDrawOperation
    {
        private static readonly SKSamplingOptions LinearSampling = new(SKFilterMode.Linear);

        private readonly bool _enableBlur;
        private readonly SKColor _gradientColor;
        private readonly float _effectOpacity;
        private readonly float _maxBlurStrength;
        private readonly PyramidResources _resources;

        [ThreadStatic] private static SKPaint? s_blurPassPaint;
        [ThreadStatic] private static SKPaint? s_compositePaint;
        [ThreadStatic] private static SKPaint? s_fallbackPaint;

        public ProgressiveBlurDrawOperation(
            Rect bounds,
            bool enableBlur,
            SKColor gradientColor,
            float effectOpacity,
            float maxBlurStrength,
            PyramidResources resources)
        {
            Bounds = bounds;
            _enableBlur = enableBlur;
            _gradientColor = gradientColor;
            _effectOpacity = effectOpacity;
            _maxBlurStrength = maxBlurStrength;
            _resources = resources;
        }

        public Rect Bounds { get; }

        public void Dispose()
        {
        }

        public bool HitTest(Point p) => false;

        public bool Equals(ICustomDrawOperation? other) =>
            other is ProgressiveBlurDrawOperation o &&
            Bounds.Equals(o.Bounds) &&
            _enableBlur == o._enableBlur &&
            _gradientColor == o._gradientColor &&
            Math.Abs(_effectOpacity - o._effectOpacity) < 0.0005f &&
            Math.Abs(_maxBlurStrength - o._maxBlurStrength) < 0.0005f &&
            ReferenceEquals(_resources, o._resources);

        public void Render(ImmediateDrawingContext context)
        {
            var leaseFeature = context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) as ISkiaSharpApiLeaseFeature;
            if (leaseFeature is null)
                return;

            using var lease = leaseFeature.Lease();
            var canvas = lease.SkCanvas;
            var localRect = new SKRect(0, 0, (float)Bounds.Width, (float)Bounds.Height);
            if (localRect.Width <= 0 || localRect.Height <= 0)
                return;

            if (!_enableBlur || lease.SkSurface is not { } surface || SharedShaderEffect.Value is not { } runtimeEffect)
            {
                DrawGradientFallback(canvas, localRect);
                return;
            }

            var totalMatrix = canvas.TotalMatrix;
            if (!totalMatrix.TryInvert(out var invTotal))
            {
                DrawGradientFallback(canvas, localRect);
                return;
            }

            var deviceRect = totalMatrix.MapRect(localRect);
            var snapLeft = Math.Max(0, (int)Math.Floor(deviceRect.Left));
            var snapTop = Math.Max(0, (int)Math.Floor(deviceRect.Top));
            var snapRight = Math.Max(snapLeft + 1, (int)Math.Ceiling(deviceRect.Right));
            var snapBottom = Math.Max(snapTop + 1, (int)Math.Ceiling(deviceRect.Bottom));

            using var stripSnapshot = surface.Snapshot(new SKRectI(snapLeft, snapTop, snapRight, snapBottom));
            if (stripSnapshot is null || stripSnapshot.Width < 2 || stripSnapshot.Height < 2)
            {
                DrawGradientFallback(canvas, localRect);
                return;
            }

            if (!_resources.EnsureSurfaces(lease.GrContext, stripSnapshot.Width, stripSnapshot.Height,
                    out var surf1, out var surf2, out var surf3) ||
                surf1 is null || surf2 is null || surf3 is null)
            {
                DrawGradientFallback(canvas, localRect);
                return;
            }

            var dpiScale = Math.Clamp(deviceRect.Height / Math.Max(localRect.Height, 1f), 0.5f, 4.0f);
            var sigmaScale = dpiScale * _maxBlurStrength;

            // Build cascaded 3-level edge-clamped GPU blur pyramid:
            // Level 1 (1/2 res): ~4 DIP effective sigma
            // Level 2 (1/4 res): ~14 DIP effective sigma
            // Level 3 (1/8 res): ~34 DIP effective sigma
            BlurInto(stripSnapshot, surf1, 2.0f * sigmaScale);
            using var img1 = surf1.Snapshot();
            if (img1 is null)
            {
                DrawGradientFallback(canvas, localRect);
                return;
            }

            BlurInto(img1, surf2, 3.2f * sigmaScale);
            using var img2 = surf2.Snapshot();
            if (img2 is null)
            {
                DrawGradientFallback(canvas, localRect);
                return;
            }

            BlurInto(img2, surf3, 4.0f * sigmaScale);
            using var img3 = surf3.Snapshot();
            if (img3 is null)
            {
                DrawGradientFallback(canvas, localRect);
                return;
            }

            // Map each pyramid texture from its pixel coordinates back into control-local coordinates.
            var snapToLocal = invTotal.PreConcat(SKMatrix.CreateTranslation(snapLeft, snapTop));
            var snapW = (float)stripSnapshot.Width;
            var snapH = (float)stripSnapshot.Height;

            var m0 = snapToLocal;
            var m1 = snapToLocal.PreConcat(SKMatrix.CreateScale(snapW / img1.Width, snapH / img1.Height));
            var m2 = snapToLocal.PreConcat(SKMatrix.CreateScale(snapW / img2.Width, snapH / img2.Height));
            var m3 = snapToLocal.PreConcat(SKMatrix.CreateScale(snapW / img3.Width, snapH / img3.Height));

            using var sh0 = stripSnapshot.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearSampling, m0);
            using var sh1 = img1.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearSampling, m1);
            using var sh2 = img2.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearSampling, m2);
            using var sh3 = img3.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearSampling, m3);

            var uniforms = new SKRuntimeEffectUniforms(runtimeEffect)
            {
                ["resolution"] = new[] { localRect.Width, localRect.Height },
                ["gradientColor"] = new[]
                {
                    _gradientColor.Red / 255f,
                    _gradientColor.Green / 255f,
                    _gradientColor.Blue / 255f,
                    _gradientColor.Alpha / 255f
                },
                ["effectOpacity"] = _effectOpacity
            };

            var children = new SKRuntimeEffectChildren(runtimeEffect)
            {
                ["img0"] = sh0,
                ["img1"] = sh1,
                ["img2"] = sh2,
                ["img3"] = sh3
            };

            using var composedShader = runtimeEffect.ToShader(uniforms, children);
            if (composedShader is null)
            {
                DrawGradientFallback(canvas, localRect);
                return;
            }

            var paint = s_compositePaint ??= new SKPaint
            {
                IsAntialias = false,
                Style = SKPaintStyle.Fill,
                BlendMode = SKBlendMode.SrcOver
            };
            paint.Shader = composedShader;
            canvas.DrawRect(localRect, paint);
            paint.Shader = null;
        }

        private static void BlurInto(SKImage src, SKSurface dst, float sigma)
        {
            var dstCanvas = dst.Canvas;
            var dstInfo = dstCanvas.DeviceClipBounds;
            var dstW = dstInfo.Width;
            var dstH = dstInfo.Height;
            if (dstW <= 0 || dstH <= 0)
                return;

            var scale = SKMatrix.CreateScale((float)dstW / src.Width, (float)dstH / src.Height);
            using var clampedShader = src.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, LinearSampling, scale);
            using var shaderFilter = SKImageFilter.CreateShader(clampedShader);
            using var blurFilter = SKImageFilter.CreateBlur(sigma, sigma, SKShaderTileMode.Clamp, shaderFilter);

            var paint = s_blurPassPaint ??= new SKPaint
            {
                IsAntialias = false,
                Style = SKPaintStyle.Fill,
                BlendMode = SKBlendMode.Src
            };
            paint.ImageFilter = blurFilter;
            dstCanvas.DrawRect(new SKRect(0, 0, dstW, dstH), paint);
            paint.ImageFilter = null;
        }

        private void DrawGradientFallback(SKCanvas canvas, SKRect rect)
        {
            var maxAlpha = (byte)Math.Round(_gradientColor.Alpha * _effectOpacity);
            if (maxAlpha == 0)
                return;

            var r = _gradientColor.Red;
            var g = _gradientColor.Green;
            var b = _gradientColor.Blue;

            using var shader = SKShader.CreateLinearGradient(
                new SKPoint(0, rect.Top),
                new SKPoint(0, rect.Bottom),
                [
                    new SKColor(r, g, b, 0),
                    new SKColor(r, g, b, (byte)(maxAlpha * 0.16f)),
                    new SKColor(r, g, b, (byte)(maxAlpha * 0.45f)),
                    new SKColor(r, g, b, (byte)(maxAlpha * 0.77f)),
                    new SKColor(r, g, b, maxAlpha)
                ],
                [0f, 0.28f, 0.55f, 0.78f, 1f],
                SKShaderTileMode.Clamp);

            var paint = s_fallbackPaint ??= new SKPaint
            {
                IsAntialias = false,
                Style = SKPaintStyle.Fill,
                BlendMode = SKBlendMode.SrcOver
            };
            paint.Shader = shader;
            canvas.DrawRect(rect, paint);
            paint.Shader = null;
        }
    }
}
