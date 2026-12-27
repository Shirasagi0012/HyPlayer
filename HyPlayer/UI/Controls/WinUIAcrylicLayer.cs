using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Rendering.SceneGraph;
using Avalonia.Skia;
using SkiaSharp;

namespace HyPlayer.UI.Controls;

/// <summary>
/// Cross-platform implementation of WinUI's 19H1+ Luminosity-based AcrylicBrush recipe
/// (derived from microsoft-ui-xaml/controls/dev/Materials/Acrylic/AcrylicBrush.cpp).
/// Uses Avalonia 12.2 native BackdropEffect for compositor-tracked blur + caching,
/// followed by direct Skia Luminosity blend, Color tint blend, and tiled 256x256 WinUI noise.
/// </summary>
public sealed class WinUIAcrylicLayer : Control
{
    /// <summary>
    /// WinUI AcrylicBrush sc_blurRadius = 30.0f (Win2D sigma = 30 DIP).
    /// Avalonia Skia BlurEffect uses SkBlurRadiusToSigma(r) = (r / 2) * 0.57735 + 0.5,
    /// so Radius = 102.0 corresponds to sigma = 30.0 DIP.
    /// </summary>
    public const double WinUIStandardBlurRadius = 102.0;

    /// <summary>
    /// WinUI AcrylicBrush sc_noiseOpacity = 0.02f.
    /// </summary>
    public const double WinUIStandardNoiseOpacity = 0.02;

    public static readonly StyledProperty<Color> TintColorProperty =
        AvaloniaProperty.Register<WinUIAcrylicLayer, Color>(nameof(TintColor), Color.FromArgb(0xFF, 0x1C, 0x1C, 0x1C));

    public static readonly StyledProperty<double> TintOpacityProperty =
        AvaloniaProperty.Register<WinUIAcrylicLayer, double>(nameof(TintOpacity), 0.7);

    public static readonly StyledProperty<double?> TintLuminosityOpacityProperty =
        AvaloniaProperty.Register<WinUIAcrylicLayer, double?>(nameof(TintLuminosityOpacity), null);

    public static readonly StyledProperty<Color> FallbackColorProperty =
        AvaloniaProperty.Register<WinUIAcrylicLayer, Color>(nameof(FallbackColor), Color.FromArgb(0xFF, 0x1F, 0x1F, 0x1F));

    public static readonly StyledProperty<double> BlurRadiusProperty =
        AvaloniaProperty.Register<WinUIAcrylicLayer, double>(nameof(BlurRadius), WinUIStandardBlurRadius);

    public static readonly StyledProperty<double> NoiseOpacityProperty =
        AvaloniaProperty.Register<WinUIAcrylicLayer, double>(nameof(NoiseOpacity), WinUIStandardNoiseOpacity);

    public static readonly StyledProperty<CornerRadius> CornerRadiusProperty =
        AvaloniaProperty.Register<WinUIAcrylicLayer, CornerRadius>(nameof(CornerRadius));

    public static readonly StyledProperty<bool> UseBackdropBlurProperty =
        AvaloniaProperty.Register<WinUIAcrylicLayer, bool>(nameof(UseBackdropBlur), true);

    public static readonly StyledProperty<bool> IsAcrylicEnabledProperty =
        AvaloniaProperty.Register<WinUIAcrylicLayer, bool>(nameof(IsAcrylicEnabled), true);

    private static readonly Lazy<(SKImage? Image, SKShader? Shader)> SharedNoise = new(LoadNoiseAsset);

    private readonly RetainedBackdropEffectCache _retainedCache = new();

    static WinUIAcrylicLayer()
    {
        AffectsRender<WinUIAcrylicLayer>(
            TintColorProperty,
            TintOpacityProperty,
            TintLuminosityOpacityProperty,
            FallbackColorProperty,
            NoiseOpacityProperty,
            CornerRadiusProperty,
            UseBackdropBlurProperty,
            IsAcrylicEnabledProperty);
    }

    public WinUIAcrylicLayer()
    {
        IsHitTestVisible = false;
        UpdateBackdropEffect();
    }

    public Color TintColor
    {
        get => GetValue(TintColorProperty);
        set => SetValue(TintColorProperty, value);
    }

    public double TintOpacity
    {
        get => GetValue(TintOpacityProperty);
        set => SetValue(TintOpacityProperty, value);
    }

    public double? TintLuminosityOpacity
    {
        get => GetValue(TintLuminosityOpacityProperty);
        set => SetValue(TintLuminosityOpacityProperty, value);
    }

    public Color FallbackColor
    {
        get => GetValue(FallbackColorProperty);
        set => SetValue(FallbackColorProperty, value);
    }

    public double BlurRadius
    {
        get => GetValue(BlurRadiusProperty);
        set => SetValue(BlurRadiusProperty, value);
    }

    public double NoiseOpacity
    {
        get => GetValue(NoiseOpacityProperty);
        set => SetValue(NoiseOpacityProperty, value);
    }

    public CornerRadius CornerRadius
    {
        get => GetValue(CornerRadiusProperty);
        set => SetValue(CornerRadiusProperty, value);
    }

    public bool UseBackdropBlur
    {
        get => GetValue(UseBackdropBlurProperty);
        set => SetValue(UseBackdropBlurProperty, value);
    }

    public bool IsAcrylicEnabled
    {
        get => GetValue(IsAcrylicEnabledProperty);
        set => SetValue(IsAcrylicEnabledProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == IsAcrylicEnabledProperty ||
            change.Property == UseBackdropBlurProperty ||
            change.Property == BlurRadiusProperty ||
            change.Property == TintColorProperty ||
            change.Property == TintOpacityProperty ||
            change.Property == TintLuminosityOpacityProperty)
        {
            UpdateBackdropEffect();
        }
    }

    private void UpdateBackdropEffect()
    {
        var effectiveTint = GetEffectiveTintColor(TintColor, TintOpacity, TintLuminosityOpacity);
        var shouldUseBlur = IsAcrylicEnabled && UseBackdropBlur && BlurRadius > 0.1 && effectiveTint.A < 255;

        if (shouldUseBlur)
        {
            if (BackdropEffect is not BlurEffect existing || Math.Abs(existing.Radius - BlurRadius) > 0.01)
                BackdropEffect = new BlurEffect { Radius = BlurRadius };
            if (BackdropEffectCache is null)
                BackdropEffectCache = _retainedCache;
        }
        else
        {
            if (BackdropEffect is not null)
                BackdropEffect = null;
            if (BackdropEffectCache is not null)
                BackdropEffectCache = null;
        }
    }

    public override void Render(DrawingContext context)
    {
        var bounds = new Rect(Bounds.Size);
        if (bounds.Width <= 0 || bounds.Height <= 0)
            return;

        if (!IsAcrylicEnabled)
            return;

        var effectiveTint = GetEffectiveTintColor(TintColor, TintOpacity, TintLuminosityOpacity);
        var effectiveLuminosity = GetEffectiveLuminosityColor(TintColor, TintOpacity, TintLuminosityOpacity);
        var fallback = FallbackColor;
        var noiseAlpha = (byte)Math.Round(Math.Clamp(NoiseOpacity, 0.0, 1.0) * 255.0);

        context.Custom(new AcrylicOverlayDrawOperation(
            bounds,
            CornerRadius,
            ToSkColor(effectiveLuminosity),
            ToSkColor(effectiveTint),
            ToSkColor(fallback),
            noiseAlpha,
            effectiveTint.A == 255));
    }

    /// <summary>
    /// Port of WinUI AcrylicBrush::GetEffectiveTintColor.
    /// </summary>
    public static Color GetEffectiveTintColor(Color tintColor, double tintOpacity, double? tintLuminosityOpacity)
    {
        var clampedOpacity = Math.Clamp(tintOpacity, 0.0, 1.0);
        double alpha;
        if (tintLuminosityOpacity.HasValue)
        {
            alpha = Math.Round(tintColor.A * clampedOpacity);
        }
        else
        {
            var modifier = GetTintOpacityModifier(tintColor);
            alpha = Math.Round(tintColor.A * clampedOpacity * modifier);
        }

        return Color.FromArgb((byte)Math.Clamp(alpha, 0, 255), tintColor.R, tintColor.G, tintColor.B);
    }

    /// <summary>
    /// Port of WinUI AcrylicBrush.cpp GetTintOpacityModifier.
    /// </summary>
    public static double GetTintOpacityModifier(Color tintColor)
    {
        const double midPoint = 0.50;
        const double whiteMaxOpacity = 0.45;
        const double midPointMaxOpacity = 0.90;
        const double blackMaxOpacity = 0.85;

        RgbToHsv(tintColor.R / 255.0, tintColor.G / 255.0, tintColor.B / 255.0, out _, out var s, out var v);

        var opacityModifier = midPointMaxOpacity;
        if (Math.Abs(v - midPoint) > 1e-9)
        {
            double lowestMaxOpacity;
            double maxDeviation = midPoint;

            if (v > midPoint)
            {
                lowestMaxOpacity = whiteMaxOpacity;
                maxDeviation = 1.0 - maxDeviation;
            }
            else
            {
                lowestMaxOpacity = blackMaxOpacity;
            }

            var maxOpacitySuppression = midPointMaxOpacity - lowestMaxOpacity;
            var deviation = Math.Abs(v - midPoint);
            var normalizedDeviation = deviation / maxDeviation;

            if (s > 0)
                maxOpacitySuppression *= Math.Max(1.0 - (s * 2.0), 0.0);

            var opacitySuppression = maxOpacitySuppression * normalizedDeviation;
            opacityModifier = midPointMaxOpacity - opacitySuppression;
        }

        return opacityModifier;
    }

    /// <summary>
    /// Port of WinUI AcrylicBrush::GetEffectiveLuminosityColor + GetLuminosityColor.
    /// </summary>
    public static Color GetEffectiveLuminosityColor(Color tintColor, double tintOpacity, double? tintLuminosityOpacity)
    {
        var clampedOpacity = Math.Clamp(tintOpacity, 0.0, 1.0);
        var originalTintAlpha = Math.Round(tintColor.A * clampedOpacity);

        if (tintLuminosityOpacity.HasValue)
        {
            var a = (byte)Math.Round(Math.Clamp(tintLuminosityOpacity.Value, 0.0, 1.0) * 255.0);
            return Color.FromArgb(a, tintColor.R, tintColor.G, tintColor.B);
        }

        const double minHsvV = 0.125;
        const double maxHsvV = 0.965;

        RgbToHsv(tintColor.R / 255.0, tintColor.G / 255.0, tintColor.B / 255.0, out var h, out var s, out var v);
        var clampedV = Math.Clamp(v, minHsvV, maxHsvV);
        HsvToRgb(h, s, clampedV, out var r, out var g, out var b);

        const double minLuminosityOpacity = 0.15;
        const double maxLuminosityOpacity = 1.03;
        const double luminosityOpacityRangeMax = maxLuminosityOpacity - minLuminosityOpacity;

        var mappedTintOpacity = ((originalTintAlpha / 255.0) * luminosityOpacityRangeMax) + minLuminosityOpacity;
        var alpha = (byte)Math.Round(Math.Min(mappedTintOpacity, 1.0) * 255.0);

        return Color.FromArgb(
            alpha,
            (byte)Math.Clamp(Math.Round(r * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(g * 255.0), 0, 255),
            (byte)Math.Clamp(Math.Round(b * 255.0), 0, 255));
    }

    private static void RgbToHsv(double r, double g, double b, out double h, out double s, out double v)
    {
        var max = Math.Max(r, Math.Max(g, b));
        var min = Math.Min(r, Math.Min(g, b));
        var delta = max - min;

        v = max;
        s = max <= 1e-9 ? 0.0 : delta / max;

        if (delta <= 1e-9)
        {
            h = 0.0;
            return;
        }

        if (max == r)
            h = 60.0 * (((g - b) / delta) % 6.0);
        else if (max == g)
            h = 60.0 * (((b - r) / delta) + 2.0);
        else
            h = 60.0 * (((r - g) / delta) + 4.0);

        if (h < 0.0)
            h += 360.0;
    }

    private static void HsvToRgb(double h, double s, double v, out double r, out double g, out double b)
    {
        if (s <= 1e-9)
        {
            r = g = b = v;
            return;
        }

        var c = v * s;
        var sector = (h % 360.0) / 60.0;
        var x = c * (1.0 - Math.Abs((sector % 2.0) - 1.0));
        var m = v - c;

        (double r1, double g1, double b1) = sector switch
        {
            < 1.0 => (c, x, 0.0),
            < 2.0 => (x, c, 0.0),
            < 3.0 => (0.0, c, x),
            < 4.0 => (0.0, x, c),
            < 5.0 => (x, 0.0, c),
            _ => (c, 0.0, x)
        };

        r = r1 + m;
        g = g1 + m;
        b = b1 + m;
    }

    private static SKColor ToSkColor(Color c) => new(c.R, c.G, c.B, c.A);

    private static (SKImage? Image, SKShader? Shader) LoadNoiseAsset()
    {
        try
        {
            var uri = new Uri("avares://HyPlayer/Assets/NoiseAsset_256X256_PNG.png");
            if (!AssetLoader.Exists(uri))
                return (null, null);

            using var stream = AssetLoader.Open(uri);
            using var data = SKData.Create(stream);
            if (data is null)
                return (null, null);

            var image = SKImage.FromEncodedData(data);
            if (image is null)
                return (null, null);

            var shader = image.ToShader(SKShaderTileMode.Repeat, SKShaderTileMode.Repeat);
            return (image, shader);
        }
        catch
        {
            return (null, null);
        }
    }

    private sealed class AcrylicOverlayDrawOperation : ICustomDrawOperation
    {
        private readonly CornerRadius _cornerRadius;
        private readonly SKColor _luminosityColor;
        private readonly SKColor _tintColor;
        private readonly SKColor _fallbackColor;
        private readonly byte _noiseAlpha;
        private readonly bool _isOpaque;

        [ThreadStatic] private static SKPaint? s_luminosityPaint;
        [ThreadStatic] private static SKPaint? s_tintPaint;
        [ThreadStatic] private static SKPaint? s_noisePaint;
        [ThreadStatic] private static SKPaint? s_solidPaint;

        public AcrylicOverlayDrawOperation(
            Rect bounds,
            CornerRadius cornerRadius,
            SKColor luminosityColor,
            SKColor tintColor,
            SKColor fallbackColor,
            byte noiseAlpha,
            bool isOpaque)
        {
            Bounds = bounds;
            _cornerRadius = cornerRadius;
            _luminosityColor = luminosityColor;
            _tintColor = tintColor;
            _fallbackColor = fallbackColor;
            _noiseAlpha = noiseAlpha;
            _isOpaque = isOpaque;
        }

        public Rect Bounds { get; }

        public void Dispose()
        {
        }

        public bool HitTest(Point p) => false;

        public bool Equals(ICustomDrawOperation? other) =>
            other is AcrylicOverlayDrawOperation o &&
            Bounds.Equals(o.Bounds) &&
            _cornerRadius.Equals(o._cornerRadius) &&
            _luminosityColor == o._luminosityColor &&
            _tintColor == o._tintColor &&
            _fallbackColor == o._fallbackColor &&
            _noiseAlpha == o._noiseAlpha &&
            _isOpaque == o._isOpaque;

        public void Render(ImmediateDrawingContext context)
        {
            var leaseFeature = context.TryGetFeature(typeof(ISkiaSharpApiLeaseFeature)) as ISkiaSharpApiLeaseFeature;
            if (leaseFeature is null)
                return;

            using var lease = leaseFeature.Lease();
            var canvas = lease.SkCanvas;
            var rect = new SKRect(0, 0, (float)Bounds.Width, (float)Bounds.Height);
            if (rect.Width <= 0 || rect.Height <= 0)
                return;

            var saveCount = canvas.Save();
            try
            {
                var hasCorner = _cornerRadius.TopLeft > 0 || _cornerRadius.TopRight > 0 ||
                                _cornerRadius.BottomRight > 0 || _cornerRadius.BottomLeft > 0;
                if (hasCorner)
                {
                    using var rrect = new SKRoundRect();
                    rrect.SetRectRadii(rect, [
                        new SKPoint((float)_cornerRadius.TopLeft, (float)_cornerRadius.TopLeft),
                        new SKPoint((float)_cornerRadius.TopRight, (float)_cornerRadius.TopRight),
                        new SKPoint((float)_cornerRadius.BottomRight, (float)_cornerRadius.BottomRight),
                        new SKPoint((float)_cornerRadius.BottomLeft, (float)_cornerRadius.BottomLeft)
                    ]);
                    canvas.ClipRoundRect(rrect, antialias: true);
                }

                if (_isOpaque)
                {
                    var solidPaint = s_solidPaint ??= new SKPaint { IsAntialias = false, Style = SKPaintStyle.Fill };
                    solidPaint.BlendMode = SKBlendMode.SrcOver;
                    solidPaint.Color = _tintColor;
                    canvas.DrawRect(rect, solidPaint);
                }
                else
                {
                    // Pass 1: WinUI Luminosity blend (keeps backdrop Hue/Sat, clamps/shifts Luminosity)
                    if (_luminosityColor.Alpha > 0)
                    {
                        var lumPaint = s_luminosityPaint ??= new SKPaint
                        {
                            IsAntialias = false,
                            Style = SKPaintStyle.Fill,
                            BlendMode = SKBlendMode.Luminosity
                        };
                        lumPaint.Color = _luminosityColor;
                        canvas.DrawRect(rect, lumPaint);
                    }

                    // Pass 2: WinUI Color blend (applies Tint hue/saturation/desaturation)
                    if (_tintColor.Alpha > 0)
                    {
                        var tintPaint = s_tintPaint ??= new SKPaint
                        {
                            IsAntialias = false,
                            Style = SKPaintStyle.Fill,
                            BlendMode = SKBlendMode.Color
                        };
                        tintPaint.Color = _tintColor;
                        canvas.DrawRect(rect, tintPaint);
                    }
                }

                // Pass 3: WinUI tiled 256x256 NoiseAsset at sc_noiseOpacity (0.02)
                if (_noiseAlpha > 0 && SharedNoise.Value.Shader is { } noiseShader)
                {
                    var noisePaint = s_noisePaint ??= new SKPaint
                    {
                        IsAntialias = false,
                        Style = SKPaintStyle.Fill,
                        BlendMode = SKBlendMode.SrcOver
                    };
                    noisePaint.Shader = noiseShader;
                    noisePaint.Color = new SKColor(255, 255, 255, _noiseAlpha);
                    canvas.DrawRect(rect, noisePaint);
                    noisePaint.Shader = null;
                }
            }
            finally
            {
                canvas.RestoreToCount(saveCount);
            }
        }
    }
}
