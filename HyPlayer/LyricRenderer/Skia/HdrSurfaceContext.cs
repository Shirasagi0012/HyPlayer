#nullable enable
using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Avalonia.Controls;
using Avalonia.Threading;
using HyPlayer.LyricRenderer.Abstraction;
using SkiaSharp;

namespace HyPlayer.LyricRenderer.Skia;

/// <summary>
/// Platform-agnostic per-frame snapshot of the Skia drawing surface's HDR color range and headroom.
/// Standard Avalonia builds populate <see cref="Sdr"/>; HDR hosts supply extended-range values via
/// <see cref="IHdrPlatformBridge"/>.
/// </summary>
public readonly record struct HdrSurfaceContext(
    bool IsExtendedRange,
    bool IsLinearScRgb,
    float CurrentHeadroom,
    float MaximumHeadroom,
    double? ReferenceWhiteNits,
    SKColorSpace? SkColorSpace,
    string? FormatLabel,
    string? ToneMappingLabel)
{
    public static HdrSurfaceContext Sdr { get; } = new(
        IsExtendedRange: false,
        IsLinearScRgb: false,
        CurrentHeadroom: 1f,
        MaximumHeadroom: 1f,
        ReferenceWhiteNits: null,
        SkColorSpace: null,
        FormatLabel: "Rgba8888/Srgb",
        ToneMappingLabel: "Unknown");

    public bool IsExtendedSrgb => IsExtendedRange && !IsLinearScRgb;

    public float EffectiveCurrentHeadroom =>
        IsExtendedRange && float.IsFinite(CurrentHeadroom) && CurrentHeadroom > 1f ? CurrentHeadroom : 1f;

    public float EffectiveMaximumHeadroom =>
        IsExtendedRange && float.IsFinite(MaximumHeadroom) && MaximumHeadroom > 1f
            ? MathF.Max(MaximumHeadroom, EffectiveCurrentHeadroom)
            : EffectiveCurrentHeadroom;

    public string EffectiveFormatLabel =>
        string.IsNullOrEmpty(FormatLabel) ? "Rgba8888/Srgb" : FormatLabel;

    public string EffectiveToneMappingLabel =>
        string.IsNullOrEmpty(ToneMappingLabel) ? "Unknown" : ToneMappingLabel;

    public bool CanRenderHdr => IsExtendedRange && EffectiveCurrentHeadroom > 1.01f;
}

/// <summary>
/// Resolved per-frame HDR lyric compositing parameters derived from surface headroom,
/// theme polarity, and user tuning settings.
/// </summary>
public readonly record struct HdrLyricFrameState(
    bool IsActive,
    bool IsLinearTarget,
    float SurfaceHeadroom,
    float EffectiveHeadroom,
    float MaxEncoded,
    float FocusBaseEncoded,
    float FocusBlendAlpha,
    float IdleMaxLiftEncoded,
    float IdleRgbBoost,
    float GlowEncodedScale)
{
    public static HdrLyricFrameState Inactive { get; } = default;

    /// <summary>
    /// Resolves HDR compositing parameters for the current frame.
    /// Returns <see cref="Inactive"/> when disabled, on bright (dark-text) themes, or when
    /// the current display has no HDR headroom above SDR white.
    /// </summary>
    public static HdrLyricFrameState Resolve(
        in HdrSurfaceContext surface,
        LyricHdrSettings settings,
        bool isBrightTheme)
    {
        if (!settings.Enabled || isBrightTheme || !surface.CanRenderHdr)
            return Inactive;

        var surfaceHeadroom = surface.EffectiveCurrentHeadroom;
        var effectiveHeadroom = Math.Clamp(MathF.Min(surfaceHeadroom, settings.MaxHeadroom), 1f, 8f);
        if (effectiveHeadroom <= 1.01f)
            return Inactive;

        var maxEncoded = LinearToExtendedSrgb(effectiveHeadroom);
        var encodedHeadroom = MathF.Max(0f, maxEncoded - 1f);

        // Focused lyric base luminance on dark backgrounds stays visibly luminous (FocusBoost linear),
        // then rides on top of local bright fluid up to MaxEncoded via decoupled SrcOver:
        // E_out = src_focus + (1 - focusBlendAlpha) * E_bg.
        var focusBaseLinear = Math.Clamp(settings.FocusBoost, 1f, effectiveHeadroom);
        var focusBaseEncoded = MathF.Min(maxEncoded, LinearToExtendedSrgb(focusBaseLinear));
        var focusTransmittance = Math.Clamp((maxEncoded - focusBaseEncoded) / 1.02f, 0f, 0.65f);
        var focusBlendAlpha = 1f - focusTransmittance;

        // Idle / unsung / translation / blurred distant lyrics lift smoothly into HDR over bright
        // fluid while remaining strictly below focused lyrics everywhere on screen:
        // a_blend = max(0, a - min(idleMaxLiftEncoded, luma * idleRgbBoost)).
        // Cap idleMaxLiftEncoded well below (maxEncoded - 1.0) so even opaque-ish FollowCover idle
        // colors (A=150) cannot overtake focused words on E_bg = 0.95.
        var headroomRamp = Math.Clamp(encodedHeadroom / 0.35f, 0f, 1f);
        var maxSafeIdleLift = MathF.Max(0.04f, encodedHeadroom * 0.52f);
        var idleMaxLiftEncoded = Math.Clamp(maxSafeIdleLift * settings.IdleLift, 0f, encodedHeadroom * 0.65f);
        var idleRgbBoost = 1f + 0.22f * headroomRamp * Math.Clamp(settings.IdleLift, 0f, 1.5f);

        // Excess linear luminance above SDR white (1.0x) drives all HDR bloom & scan-edge sheen.
        // When text stays at SDR white (1.0x), excess drops toward 0 instead of adding artificial fog.
        var baseExcess = MathF.Max(0f, focusBaseLinear - 1f);
        var headroomSpare = MathF.Max(0f, effectiveHeadroom - focusBaseLinear);
        var excessLinear = baseExcess + 0.15f * headroomSpare;

        // Physical excess-above-SDR linear bloom scale (~10-18% optical scatter at default GlowBoost).
        var glowEncodedScale = settings.GlowBoost <= 0.001f || excessLinear <= 0.001f
            ? 0f
            : Math.Clamp(excessLinear * 0.35f * settings.GlowBoost, 0f, 3.2f);

        return new HdrLyricFrameState(
            IsActive: true,
            IsLinearTarget: surface.IsLinearScRgb,
            SurfaceHeadroom: surfaceHeadroom,
            EffectiveHeadroom: effectiveHeadroom,
            MaxEncoded: maxEncoded,
            FocusBaseEncoded: focusBaseEncoded,
            FocusBlendAlpha: focusBlendAlpha,
            IdleMaxLiftEncoded: idleMaxLiftEncoded,
            IdleRgbBoost: idleRgbBoost,
            GlowEncodedScale: glowEncodedScale);
    }

    public static float LinearToExtendedSrgb(float linear)
    {
        if (linear < 0f) return -LinearToExtendedSrgb(-linear);
        return linear <= 0.0031308f
            ? 12.92f * linear
            : 1.055f * MathF.Pow(linear, 1f / 2.4f) - 0.055f;
    }

    public static float ExtendedSrgbToLinear(float encoded)
    {
        if (encoded < 0f) return -ExtendedSrgbToLinear(-encoded);
        return encoded <= 0.04045f
            ? encoded / 12.92f
            : MathF.Pow((encoded + 0.055f) / 1.055f, 2.4f);
    }
}

/// <summary>
/// Coordinates HDR content metadata leases per <see cref="TopLevel"/> across multiple independent
/// HDR views (e.g. ExpandedPlayer and lyric settings preview dialogs) so closing one view never
/// clears another active view's HDR headroom hint.
/// </summary>
public static class WindowHdrContentCoordinator
{
    private const double ReferenceWhiteNits = 203.0;
    private static readonly ConditionalWeakTable<TopLevel, WindowState> s_states = new();

    private sealed class WindowState
    {
        public readonly Dictionary<object, float> Leases = new(ReferenceEqualityComparer.Instance);
        public bool Active;
        public float AppliedPeak;
    }

    public static void Update(TopLevel? topLevel, object source, float requestedPeakHeadroom)
    {
        if (topLevel is null || source is null || !HdrPlatformBridge.IsSupported)
            return;

        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Update(topLevel, source, requestedPeakHeadroom));
            return;
        }

        var state = s_states.GetOrCreateValue(topLevel);
        var clamped = float.IsFinite(requestedPeakHeadroom)
            ? Math.Clamp(requestedPeakHeadroom, 0f, 6.5f)
            : 0f;

        if (clamped > 1.01f)
            state.Leases[source] = clamped;
        else
            state.Leases.Remove(source);

        Apply(topLevel, state);
    }

    public static void Release(TopLevel? topLevel, object source) => Update(topLevel, source, 0f);

    private static void Apply(TopLevel topLevel, WindowState state)
    {
        var bridge = HdrPlatformBridge.Current;
        if (!bridge.IsSupported)
        {
            state.Active = false;
            state.AppliedPeak = 0f;
            return;
        }

        var maxPeak = 0f;
        foreach (var peak in state.Leases.Values)
        {
            if (peak > maxPeak)
                maxPeak = peak;
        }

        var wantHdr = maxPeak > 1.01f;
        if (state.Active == wantHdr && (!wantHdr || MathF.Abs(state.AppliedPeak - maxPeak) < 0.05f))
            return;

        state.Active = wantHdr;
        state.AppliedPeak = wantHdr ? maxPeak : 0f;
        bridge.ApplyHdrContentMetadata(topLevel, wantHdr, maxPeak, ReferenceWhiteNits);
    }
}
