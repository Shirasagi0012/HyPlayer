#nullable enable

using System;
using System.Collections.Generic;
using HyPlayer.LyricRenderer.Abstraction;

namespace HyPlayer.LyricRenderer.Text;

internal readonly record struct LyricResonanceGroup(
    long Start,
    long End,
    bool IsLastWord,
    bool CanDeform,
    int Count);

internal readonly record struct LyricResonanceSample(
    float LightEnergy,
    float MotionAmount,
    float Scale,
    float OffsetX,
    float OffsetY,
    bool HasTransform);

/// <summary>
/// Unified Stage-2 acoustic resonance plan for sustained syllables/words.
/// Stage 2A (light energy: core brightness + wide bloom) rises smoothly past LongNoteLightThresholdMs
/// with C1 continuity and zero cliff; Stage 2B (deformation: scale, word-center spread, and subtle
/// pre-onset buoyant float) engages later past LongNoteMotionThresholdMs so light leads and motion follows.
/// Supports two-phase preparation: <see cref="CreateTiming"/> builds lightweight word timing for
/// deferred lines, and <see cref="BindClusters"/> binds non-whitespace glyph clusters before drawing.
/// </summary>
internal sealed class LyricResonancePlan
{
    private const float LightTauMs = 650f;
    private const float MotionTauMs = 800f;
    private const float MaxFloatLeadMs = 260f;
    private const float LastWordWeight = 1.32f;

    private readonly LyricResonanceGroup[] _groups;
    private int[]? _tokenGroups;
    private int[] _clusterGroups = [];
    private int[] _clusterIndexes = [];

    private LyricResonancePlan(LyricResonanceGroup[] groups, int[] tokenGroups)
    {
        _groups = groups;
        _tokenGroups = tokenGroups;
    }

    public static LyricResonancePlan? Create(
        IReadOnlyList<LyricTextToken> tokens,
        IReadOnlyList<LyricGlyphCluster> clusters)
    {
        if (clusters.Count == 0) return null;
        var plan = CreateTiming(tokens);
        if (plan is null) return null;
        return plan.BindClusters(clusters) ? plan : null;
    }

    internal static LyricResonancePlan? CreateTiming(IReadOnlyList<LyricTextToken> tokens)
    {
        if (tokens.Count == 0) return null;

        var tokenGroups = new int[tokens.Count];
        Array.Fill(tokenGroups, -1);
        var pending = new List<LyricResonanceGroup>();

        var lastWordIndex = tokens.Count - 1;
        while (lastWordIndex > 0 && string.IsNullOrWhiteSpace(tokens[lastWordIndex].Text)) lastWordIndex--;

        var index = 0;
        while (index < tokens.Count)
        {
            var first = index;
            var cjk = IsCjk(tokens[index].Text);
            if (!cjk)
            {
                while (index + 1 < tokens.Count && !IsCjk(tokens[index + 1].Text) &&
                       !EndsWithSpace(tokens[index].Text) && !StartsWithSpace(tokens[index + 1].Text))
                    index++;
            }

            var last = index;
            index++;

            var text = string.Empty;
            var hasContent = false;
            for (var i = first; i <= last; i++)
            {
                var part = tokens[i].Text;
                if (!string.IsNullOrWhiteSpace(part)) hasContent = true;
                text += part;
            }

            if (!hasContent || !HasWordContent(text))
                continue;

            var start = tokens[first].StartTime;
            var end = tokens[last].EndTime;
            if (end <= start)
                continue;

            var trimmedLen = text.AsSpan().Trim().Length;
            var canDeform = cjk || trimmedLen is > 1 and <= 7;
            var isLastWord = lastWordIndex >= first && lastWordIndex <= last;

            for (var i = first; i <= last; i++) tokenGroups[i] = pending.Count;
            // Provisional count lets IsActiveAt include pre-onset lead and stagger before clusters are shaped.
            pending.Add(new LyricResonanceGroup(start, end, isLastWord, canDeform, Math.Max(1, trimmedLen)));
        }

        return pending.Count > 0 ? new LyricResonancePlan([.. pending], tokenGroups) : null;
    }

    internal bool BindClusters(IReadOnlyList<LyricGlyphCluster> clusters)
    {
        if (_tokenGroups is not { } tokenGroups) return HasBoundClusters();
        var counts = new int[_groups.Length];
        var clusterGroups = new int[clusters.Count];
        var clusterIndexes = new int[clusters.Count];
        for (var i = 0; i < clusters.Count; i++)
        {
            clusterGroups[i] = -1;
            var token = clusters[i].TokenStartIndex;
            if ((uint)token >= (uint)tokenGroups.Length || tokenGroups[token] < 0) continue;
            if (clusters[i].IsWhiteSpace) continue;
            clusterGroups[i] = tokenGroups[token];
            clusterIndexes[i] = counts[tokenGroups[token]]++;
        }

        var any = false;
        for (var i = 0; i < _groups.Length; i++)
        {
            any |= counts[i] > 0;
            _groups[i] = _groups[i] with { Count = counts[i] };
        }

        _clusterGroups = clusterGroups;
        _clusterIndexes = clusterIndexes;
        _tokenGroups = null;
        return any;
    }

    private bool HasBoundClusters()
    {
        for (var i = 0; i < _groups.Length; i++)
            if (_groups[i].Count > 0) return true;
        return false;
    }

    public bool IsActiveAt(double effectiveTime, FocusedTextSettings settings)
    {
        if (!settings.LongNoteEmphasis || settings.LongNoteIntensity <= 0.001f)
            return false;

        for (var i = 0; i < _groups.Length; i++)
        {
            var g = _groups[i];
            if (g.Count <= 0) continue;
            ComputeGroupEnvelope(g, settings, out var peakLight, out var lightReleaseMs,
                out var motionAmount, out var floatLeadMs, out var motionTailMs, out var maxStaggerMs);
            if (peakLight <= 0.001f && motionAmount <= 0.001f) continue;

            var activeFrom = motionAmount > 0.001f
                ? g.Start - floatLeadMs
                : g.Start + settings.LongNoteLightThresholdMs;
            var activeUntil = g.End + MathF.Max(lightReleaseMs, motionTailMs + maxStaggerMs);
            if (effectiveTime >= activeFrom && effectiveTime <= activeUntil)
                return true;
        }

        return false;
    }

    public bool TrySample(
        int clusterIndex,
        double effectiveTime,
        float fontSize,
        FocusedTextSettings settings,
        out LyricResonanceSample sample)
    {
        sample = default;
        if (!settings.LongNoteEmphasis ||
            settings.LongNoteIntensity <= 0.001f ||
            (uint)clusterIndex >= (uint)_clusterGroups.Length)
            return false;

        var groupIndex = _clusterGroups[clusterIndex];
        if (groupIndex < 0) return false;

        var g = _groups[groupIndex];
        return TrySampleGroup(g, _clusterIndexes[clusterIndex], effectiveTime, fontSize, settings, out sample);
    }

    internal static bool TrySampleGroup(
        in LyricResonanceGroup g,
        int charIndex,
        double effectiveTime,
        float fontSize,
        FocusedTextSettings settings,
        out LyricResonanceSample sample)
    {
        sample = default;
        if (!settings.LongNoteEmphasis || settings.LongNoteIntensity <= 0.001f || g.Count <= 0)
            return false;

        ComputeGroupEnvelope(g, settings, out var peakLight, out var lightReleaseMs,
            out var motionAmount, out var floatLeadMs, out var motionTailMs, out var maxStaggerMs);
        if (peakLight <= 0.001f && motionAmount <= 0.001f)
            return false;

        var lightKnee = settings.LongNoteLightThresholdMs;
        var activeFrom = motionAmount > 0.001f ? g.Start - floatLeadMs : g.Start + lightKnee;
        var activeUntil = g.End + MathF.Max(lightReleaseMs, motionTailMs + maxStaggerMs);
        if (effectiveTime < activeFrom || effectiveTime > activeUntil)
            return false;

        var duration = MathF.Max(1f, g.End - g.Start);
        var posWeight = g.IsLastWord ? LastWordWeight : 1f;
        var intensity = settings.LongNoteIntensity;

        // Stage 2A: Sustain light resonance (strictly 0 before onset and before lightKnee, C1 smooth).
        var lightEnergy = 0f;
        if (peakLight > 0.001f && effectiveTime > g.Start + lightKnee)
        {
            if (effectiveTime <= g.End)
            {
                lightEnergy = EvalLightCurve((float)(effectiveTime - g.Start), lightKnee, posWeight, intensity);
            }
            else
            {
                var after = (float)(effectiveTime - g.End);
                if (after < lightReleaseMs)
                {
                    var c = MathF.Cos((after / lightReleaseMs) * (MathF.PI * 0.5f));
                    lightEnergy = peakLight * c * c;
                }
            }
        }

        // Stage 2B: Sustain deformation (higher threshold; subtle pre-onset float anticipation,
        // singing-aligned scale + horizontal word-center spread).
        var scale = 1f;
        var offsetX = 0f;
        var offsetY = 0f;
        var hasTransform = false;

        if (motionAmount > 0.001f)
        {
            var em = MathF.Max(1f, fontSize);
            var staggerMs = g.Count > 1 ? maxStaggerMs * charIndex / (g.Count - 1) : 0f;
            var charElapsed = (float)(effectiveTime - g.Start) - staggerMs;

            var floatTotal = floatLeadMs + duration + motionTailMs;
            var floatP = Math.Clamp((charElapsed + floatLeadMs) / MathF.Max(1f, floatTotal), 0f, 1f);
            var floatWave = SmoothBell(floatP, 0.45f);
            var floatAmp = 0.055f * em * MathF.Min(1.1f, MathF.Sqrt(motionAmount));
            var floatY = -floatWave * floatAmp;

            var scaleWave = 0f;
            if (charElapsed > 0f)
            {
                var scaleTotal = duration + motionTailMs;
                var scaleP = Math.Clamp(charElapsed / MathF.Max(1f, scaleTotal), 0f, 1f);
                var scalePeak = Math.Clamp((duration * 0.62f) / MathF.Max(1f, scaleTotal), 0.25f, 0.65f);
                scaleWave = SmoothBell(scaleP, scalePeak);
            }

            scale = 1f + scaleWave * 0.105f * motionAmount;
            var centerIndex = (g.Count - 1) * 0.5f;
            offsetX = -scaleWave * 0.032f * motionAmount * (centerIndex - charIndex) * em;
            offsetY = -scaleWave * 0.022f * motionAmount * em + floatY;
            hasTransform = MathF.Abs(scale - 1f) > 0.0005f ||
                           MathF.Abs(offsetX) > 0.01f ||
                           MathF.Abs(offsetY) > 0.01f;
        }

        if (lightEnergy <= 0.001f && !hasTransform)
            return false;

        sample = new LyricResonanceSample(lightEnergy, motionAmount, scale, offsetX, offsetY, hasTransform);
        return true;
    }

    private static void ComputeGroupEnvelope(
        in LyricResonanceGroup g,
        FocusedTextSettings settings,
        out float peakLight,
        out float lightReleaseMs,
        out float motionAmount,
        out float floatLeadMs,
        out float motionTailMs,
        out float maxStaggerMs)
    {
        var duration = MathF.Max(0f, g.End - g.Start);
        var posWeight = g.IsLastWord ? LastWordWeight : 1f;
        var intensity = settings.LongNoteIntensity;

        peakLight = EvalLightCurve(duration, settings.LongNoteLightThresholdMs, posWeight, intensity);
        lightReleaseMs = peakLight > 0.001f ? 220f + 460f * MathF.Min(1f, peakLight) : 0f;

        var motionKnee = settings.LongNoteMotionThresholdMs;
        if (g.CanDeform && duration > motionKnee)
        {
            var v = 1f - MathF.Exp(-(duration - motionKnee) / MotionTauMs);
            motionAmount = MathF.Min(1.15f, MathF.Pow(v, 1.35f) * posWeight * intensity);
            floatLeadMs = MaxFloatLeadMs * SmoothStep(0f, 0.35f, motionAmount);
            motionTailMs = MathF.Max(lightReleaseMs, 260f + 420f * MathF.Min(1f, motionAmount));
            maxStaggerMs = g.Count > 1 ? MathF.Min(duration * 0.28f, 220f) : 0f;
        }
        else
        {
            motionAmount = 0f;
            floatLeadMs = 0f;
            motionTailMs = 0f;
            maxStaggerMs = 0f;
        }
    }

    private static float EvalLightCurve(float elapsedMs, float lightKneeMs, float posWeight, float intensity)
    {
        if (elapsedMs <= lightKneeMs) return 0f;
        var u = 1f - MathF.Exp(-(elapsedMs - lightKneeMs) / LightTauMs);
        return MathF.Min(1.25f, u * u * posWeight * intensity);
    }

    private static float SmoothBell(float p, float peak)
    {
        if (p <= 0f || p >= 1f) return 0f;
        return p < peak ? SmoothStep(0f, peak, p) : SmoothStep(1f, peak, p);
    }

    private static float SmoothStep(float e0, float e1, float x)
    {
        if (MathF.Abs(e1 - e0) < 1e-6f) return x >= e1 ? 1f : 0f;
        var t = Math.Clamp((x - e0) / (e1 - e0), 0f, 1f);
        return t * t * (3f - 2f * t);
    }

    private static bool HasWordContent(string text)
    {
        foreach (var c in text)
        {
            if (char.IsLetterOrDigit(c) || IsCjkChar(c))
                return true;
        }

        return false;
    }

    private static bool IsCjk(string text)
    {
        foreach (var c in text)
        {
            if (IsCjkChar(c)) return true;
        }

        return false;
    }

    private static bool IsCjkChar(char c) =>
        c is >= '぀' and <= 'ヿ' or >= '㐀' and <= '䶿' or >= '一' and <= '鿿' or
            >= '가' and <= '힯' or >= '豈' and <= '﫿' or >= 'ᄀ' and <= 'ᇿ';

    private static bool EndsWithSpace(string text) => text.Length > 0 && char.IsWhiteSpace(text[^1]);

    private static bool StartsWithSpace(string text) => text.Length > 0 && char.IsWhiteSpace(text[0]);
}
