#nullable enable
using System;
using System.Threading;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Skia;

namespace HyPlayer.LyricRenderer.Skia;

/// <summary>
/// AvaloniaHDR platform bridge wiring extended-range surface introspection,
/// display color-volume change notifications, and HDR content headroom metadata hints.
/// </summary>
public sealed class AvaloniaHdrPlatformBridge : IHdrPlatformBridge
{
    private static readonly bool AllowPlatformToneMappingWithoutHeadroom =
        string.Equals(Environment.GetEnvironmentVariable("HYPLAYER_HDR_ALLOW_PLATFORM_TONEMAP"), "1",
            StringComparison.Ordinal);

    public bool IsSupported => true;

    public HdrSurfaceContext CaptureSurface(ISkiaSharpApiLease lease)
    {
        var format = lease.ColorFormat;
        var volume = lease.PreferredColorVolume;
        var isExtendedRange = format.IsExtendedRange;
        var isLinearScRgb = format is { Encoding: PlatformPixelEncoding.RgbaF16, ColorSpace: PlatformColorSpace.ScRgbLinear };

        var currentHeadroom = 1f;
        var maximumHeadroom = 1f;
        if (isExtendedRange && volume is { } vol)
        {
            if (vol.HeadroomRatio is > 1.0 and var ratio && double.IsFinite(ratio))
                currentHeadroom = (float)ratio;
            else if (AllowPlatformToneMappingWithoutHeadroom && vol.ToneMapping == PlatformToneMappingMode.Platform)
                currentHeadroom = 4f;

            if (vol.MaximumHeadroomRatio is > 1.0 and var maxRatio && double.IsFinite(maxRatio))
                maximumHeadroom = (float)maxRatio;
            else
                maximumHeadroom = currentHeadroom;
        }

        return new HdrSurfaceContext(
            IsExtendedRange: isExtendedRange,
            IsLinearScRgb: isLinearScRgb,
            CurrentHeadroom: currentHeadroom,
            MaximumHeadroom: maximumHeadroom,
            ReferenceWhiteNits: volume?.ReferenceWhiteNits,
            SkColorSpace: lease.SkColorSpace,
            FormatLabel: format.ToString(),
            ToneMappingLabel: (volume?.ToneMapping ?? PlatformToneMappingMode.Unknown).ToString());
    }

    public IDisposable? SubscribeColorVolumeChanged(TopLevel topLevel, Action callback)
    {
        var feature = topLevel.PlatformImpl?.TryGetFeature(typeof(IPlatformSurfaceColorVolumeFeature)) as IPlatformSurfaceColorVolumeFeature;
        if (feature is null)
            return null;

        EventHandler handler = (_, _) => callback();
        feature.PreferredColorVolumeChanged += handler;
        return new ColorVolumeSubscription(feature, handler);
    }

    public void ApplyHdrContentMetadata(TopLevel topLevel, bool enabled, float peakHeadroom, double referenceWhiteNits)
    {
        var feature = topLevel.PlatformImpl?.TryGetFeature(typeof(IPlatformHdrContentFeature)) as IPlatformHdrContentFeature;
        if (feature is null)
            return;

        if (enabled)
        {
            feature.SetHdrContent(true, new PlatformHdrContentMetadata(
                HeadroomRatio: peakHeadroom,
                ReferenceWhiteNits: referenceWhiteNits,
                MasteringLuminance: new PlatformLuminanceRange(0, peakHeadroom * referenceWhiteNits)));
        }
        else
        {
            feature.SetHdrContent(false, null);
        }
    }

    private sealed class ColorVolumeSubscription(
        IPlatformSurfaceColorVolumeFeature feature,
        EventHandler handler) : IDisposable
    {
        private IPlatformSurfaceColorVolumeFeature? _feature = feature;

        public void Dispose()
        {
            var feature = Interlocked.Exchange(ref _feature, null);
            if (feature is not null)
                feature.PreferredColorVolumeChanged -= handler;
        }
    }
}
