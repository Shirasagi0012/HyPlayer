#nullable enable
using System;
using Avalonia.Controls;
using Avalonia.Skia;

namespace HyPlayer.LyricRenderer.Skia;

/// <summary>
/// Optional platform bridge for extended-range (HDR) surface introspection and display headroom
/// metadata hints. Standard Avalonia builds default to <see cref="SdrHdrPlatformBridge"/> with
/// zero external package dependencies; HDR-capable hosts register a platform implementation at startup.
/// </summary>
public interface IHdrPlatformBridge
{
    /// <summary>Whether the active platform backend can expose extended-range HDR surfaces.</summary>
    bool IsSupported { get; }

    /// <summary>Captures per-frame HDR surface parameters from the current Skia render lease.</summary>
    HdrSurfaceContext CaptureSurface(ISkiaSharpApiLease lease);

    /// <summary>Subscribes to display color-volume / headroom changes on <paramref name="topLevel"/>.</summary>
    IDisposable? SubscribeColorVolumeChanged(TopLevel topLevel, Action callback);

    /// <summary>Updates the HDR content headroom hint for <paramref name="topLevel"/>.</summary>
    void ApplyHdrContentMetadata(TopLevel topLevel, bool enabled, float peakHeadroom, double referenceWhiteNits);
}

internal sealed class SdrHdrPlatformBridge : IHdrPlatformBridge
{
    public static SdrHdrPlatformBridge Instance { get; } = new();

    public bool IsSupported => false;

    public HdrSurfaceContext CaptureSurface(ISkiaSharpApiLease lease) => HdrSurfaceContext.Sdr;

    public IDisposable? SubscribeColorVolumeChanged(TopLevel topLevel, Action callback) => null;

    public void ApplyHdrContentMetadata(TopLevel topLevel, bool enabled, float peakHeadroom, double referenceWhiteNits)
    {
    }
}

/// <summary>Global registry for the active host's <see cref="IHdrPlatformBridge"/>.</summary>
public static class HdrPlatformBridge
{
    private static volatile IHdrPlatformBridge _current = SdrHdrPlatformBridge.Instance;

    public static IHdrPlatformBridge Current => _current;

    public static bool IsSupported => _current.IsSupported;

    public static void Register(IHdrPlatformBridge? bridge) =>
        _current = bridge ?? SdrHdrPlatformBridge.Instance;
}
