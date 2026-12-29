using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.Text;
using TUnit.Core;

namespace HyPlayer.Playback.Tests;

public sealed class FocusedVectorRevealTests
{
    [Test]
    public void AcousticEnergy_ShouldBeZeroBeforeStart_RiseDuringSinging_AndReleaseToZeroInPause()
    {
        var defaults = new FocusedTextSettings();
        var before = FocusedLyricTextRenderer.EvalAcousticEnergy(400, 720, 399, defaults.HighlightAttackMs, defaults.HighlightReleaseMs);
        var fastPeak = FocusedLyricTextRenderer.EvalAcousticEnergy(0, 100, 100, defaults.HighlightAttackMs, defaults.HighlightReleaseMs);
        var slowPeak = FocusedLyricTextRenderer.EvalAcousticEnergy(0, 600, 600, defaults.HighlightAttackMs, defaults.HighlightReleaseMs);
        var midRelease = FocusedLyricTextRenderer.EvalAcousticEnergy(400, 720, 720 + defaults.HighlightReleaseMs * 0.5, defaults.HighlightAttackMs, defaults.HighlightReleaseMs);
        var afterRelease = FocusedLyricTextRenderer.EvalAcousticEnergy(400, 720, 720 + defaults.HighlightReleaseMs, defaults.HighlightAttackMs, defaults.HighlightReleaseMs);

        if (before != 0f)
            throw new InvalidOperationException($"Energy must be 0 before syllable onset, got {before}.");
        if (!(fastPeak > 0.4f && fastPeak < slowPeak && slowPeak > 0.98f))
            throw new InvalidOperationException($"Expected slow syllable energy > fast syllable energy: fast={fastPeak}, slow={slowPeak}.");
        if (midRelease <= 0f || midRelease >= slowPeak)
            throw new InvalidOperationException($"Expected smooth partial release at midpoint, got {midRelease}.");
        if (afterRelease != 0f)
            throw new InvalidOperationException($"Expected 0 energy once release finishes, got {afterRelease}.");
    }

    [Test]
    public void InverseSpeedFeather_ShouldBeSharperForFastSyllablesAndSofterForSlowSyllables()
    {
        var defaults = new FocusedTextSettings();
        var fast = FocusedLyricTextRenderer.ComputeFeatherDipForPace(100f, defaults.FastFeatherDip, defaults.SlowFeatherDip);
        var normal = FocusedLyricTextRenderer.ComputeFeatherDipForPace(350f, defaults.FastFeatherDip, defaults.SlowFeatherDip);
        var slow = FocusedLyricTextRenderer.ComputeFeatherDipForPace(900f, defaults.FastFeatherDip, defaults.SlowFeatherDip);

        if (MathF.Abs(fast - defaults.FastFeatherDip) > 0.01f ||
            MathF.Abs(slow - defaults.SlowFeatherDip) > 0.01f ||
            !(fast < normal && normal < slow))
            throw new InvalidOperationException($"Inverse-speed feather ordering broken: fast={fast}, normal={normal}, slow={slow}.");
    }

    [Test]
    public void SegmentClampedSampleSmooth_ShouldSmoothFastSlowCornersWithoutDriftingAcrossPauses()
    {
        // Segment 0: fast [0, 120] -> slow [120, 720]; Pause: [720, 1120]; Segment 1: [1120, 1520]
        var timeline = FocusedLineRevealTimeline.Create(
            [
                new(0, 120, 0, 100),
                new(120, 720, 100, 200),
                new(1120, 1520, 200, 300)
            ],
            0, 300, false);

        // At fast->slow seam (120ms), smoothed position lags slightly behind the sharp 100 DIP corner to decelerate smoothly.
        var atCorner = timeline.SampleSmooth(120, 200, 0, 720);
        if (!(atCorner.Position > 60f && atCorner.Position < 98f))
            throw new InvalidOperationException($"Expected smooth deceleration around fast->slow seam, got {atCorner.Position}.");

        // Monotonicity across segment 0.
        var prev = -1f;
        for (var t = 0; t <= 720; t += 10)
        {
            var pos = timeline.SampleSmooth(t, 200, 0, 720).Position;
            if (pos + 0.001f < prev)
                throw new InvalidOperationException($"Segment-clamped SampleSmooth went backwards at t={t}: {pos} < {prev}.");
            prev = pos;
        }

        // Exact endpoints at pause boundaries: zero drift into pause and zero premature creep before segment 1.
        var seg0End = timeline.SampleSmooth(720, 200, 0, 720).Position;
        var seg1Start = timeline.SampleSmooth(1120, 200, 1120, 1520).Position;
        if (MathF.Abs(seg0End - 200f) > 0.01f || MathF.Abs(seg1Start - 200f) > 0.01f)
            throw new InvalidOperationException($"Pause boundary drifted: seg0End={seg0End}, seg1Start={seg1Start}.");

        // Window 0 falls back cleanly to raw piecewise-linear sample.
        var rawCorner = timeline.SampleSmooth(120, 0, 0, 720).Position;
        if (MathF.Abs(rawCorner - 100f) > 0.01f)
            throw new InvalidOperationException($"Window=0 should match raw corner (100), got {rawCorner}.");
    }

    [Test]
    public void UnifiedResonance_LightShouldLeadBeforeDeformation_AndPreFloatShouldAnticipateLongNotes()
    {
        var defaults = new FocusedTextSettings();

        // 1. Short note (350ms): neither Stage-2A light nor Stage-2B deformation activates.
        var shortGroup = new LyricResonanceGroup(0, 350, IsLastWord: false, CanDeform: true, Count: 1);
        if (LyricResonancePlan.TrySampleGroup(shortGroup, 0, 300, 48f, defaults, out _))
            throw new InvalidOperationException("Short 350ms note should not trigger Stage-2 resonance.");

        // 2. Medium-long note (680ms): light leads (>500ms), deformation stays 0 (<750ms).
        var mediumGroup = new LyricResonanceGroup(0, 680, IsLastWord: false, CanDeform: true, Count: 1);
        if (LyricResonancePlan.TrySampleGroup(mediumGroup, 0, 480, 48f, defaults, out _))
            throw new InvalidOperationException("Medium-long note should remain at 0 Stage-2 resonance before 500ms.");
        if (!LyricResonancePlan.TrySampleGroup(mediumGroup, 0, 660, 48f, defaults, out var medSample) ||
            medSample.LightEnergy <= 0.01f || medSample.HasTransform)
            throw new InvalidOperationException($"Expected light-only Stage-2A on 680ms note, got light={medSample.LightEnergy}, hasTransform={medSample.HasTransform}.");

        // 3. True long note (1500ms): subtle pre-onset float before t=1000 with zero premature light/scale,
        //    then strong light + scale + float at climax, then smooth reverb tail after t=2500.
        var longGroup = new LyricResonanceGroup(1000, 2500, IsLastWord: true, CanDeform: true, Count: 1);
        if (!LyricResonancePlan.TrySampleGroup(longGroup, 0, 920, 48f, defaults, out var preFloat) ||
            preFloat.LightEnergy != 0f || MathF.Abs(preFloat.Scale - 1f) > 0.0001f || preFloat.OffsetY >= -0.05f)
            throw new InvalidOperationException($"Expected gentle pre-onset float without premature light/scale, got {preFloat}.");
        if (!LyricResonancePlan.TrySampleGroup(longGroup, 0, 2000, 48f, defaults, out var climax) ||
            climax.LightEnergy < 0.35f || climax.Scale <= 1.03f || climax.OffsetY >= -0.5f)
            throw new InvalidOperationException($"Expected full sustain resonance at climax, got {climax}.");
        if (!LyricResonancePlan.TrySampleGroup(longGroup, 0, 2750, 48f, defaults, out var reverb) ||
            reverb.LightEnergy <= 0f || reverb.LightEnergy >= climax.LightEnergy)
            throw new InvalidOperationException($"Expected decaying reverb tail after note end, got {reverb}.");
    }

    [Test]
    public void FullyHighlightedCurrentGlyph_ShouldNotBeClippedToItsVisualBounds()
    {
        var clip = FocusedLyricTextRenderer.GetLineVectorContributionClip(
            10, 110, 110, highlighted: true, isRightToLeft: false, renderingHeight: 40);

        if (clip is not null)
            throw new InvalidOperationException(
                $"完整高亮贡献仍被裁成 Glyph 矩形：{clip.Value}，会切暗右侧抗锯齿边缘。");
    }

    [Test]
    public void LineVectorClip_ShouldRemainComplementaryAndCoverLiftOutsets()
    {
        var highlighted = FocusedLyricTextRenderer.GetLineVectorContributionClip(
            20, 80, 45, true, false, 40);
        var pending = FocusedLyricTextRenderer.GetLineVectorContributionClip(
            20, 80, 45, false, false, 40);

        if (highlighted is null || pending is null ||
            Math.Abs(highlighted.Value.Right - pending.Value.Left) > 0.001f ||
            highlighted.Value.Top >= 0 || highlighted.Value.Bottom <= 40)
            throw new InvalidOperationException("行级 Vector 遮罩不互补，或会裁掉抬升后的 Glyph。");
    }
}
