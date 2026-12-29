#nullable enable
using System;
using System.Collections.Generic;
using HyPlayer.LyricRenderer.Skia;

namespace HyPlayer.LyricRenderer.Text;

/// <summary>A visual line prepared during layout rather than rediscovered on each frame.</summary>
internal sealed record DirectLyricVisualLine(int Start, int End, FocusedLineRevealTimeline Timeline, int[] SpanIndexes);

/// <summary>Contiguous pause-separated singing segments and flat ordered spans for C1-smooth pace feathering.</summary>
internal sealed record DirectLyricPaceLayer(FocusedLineRevealSpan[] AllSpans, SingingPaceSegment[] Segments);

public sealed partial class LyricTextLayoutSnapshot
{
    internal const long PauseGapThresholdMs = 110;

    internal DirectLyricVisualLine[] LyricVisualLines { get; private set; } = [];
    internal DirectLyricVisualLine[] TransliterationVisualLines { get; private set; } = [];
    internal DirectLyricPaceLayer LyricPaceLayer { get; private set; } = new([], []);
    internal DirectLyricPaceLayer TransliterationPaceLayer { get; private set; } = new([], []);
    internal long StartTimeMs { get; private set; }
    internal long EndTimeMs { get; private set; }
    internal LyricResonancePlan? Resonance { get; private set; }

    // Retain only source strings, never a frame's drawing session or request.
    private string? _wrapped;
    private string? _phonetic;
    private bool _hasTokenPhonetics;
    internal bool NeedsAnimationPlan => _wrapped is not null;

    internal void InitializeTiming(long start, long end, string wrapped, string? phonetic, bool hasTokenPhonetics)
    {
        StartTimeMs = start;
        EndTimeMs = end;
        Resonance = HasRealWords ? LyricResonancePlan.CreateTiming(Tokens) : null;
        _wrapped = wrapped;
        _phonetic = phonetic;
        _hasTokenPhonetics = hasTokenPhonetics;
    }

    internal void EnsureAnimationPlan(CanvasDrawingSession session)
    {
        if (_wrapped is null) return;
        var (main, phonetic) = Win2DLyricTextLayouter.PrepareAnimatedLayers(session, this,
            _wrapped, _phonetic, _hasTokenPhonetics);
        var lines = PrepareLines(main, StartTimeMs, EndTimeMs, out var lyricPace);
        var phoneticLines = PrepareLines(phonetic, StartTimeMs, EndTimeMs, out var transPace);
        LinkRuns(main);
        LinkRuns(phonetic);
        if (Resonance is not null && !Resonance.BindClusters(main))
            Resonance = null;
        // Inferred token times are corrected from glyph coverage during preparation.
        if (_tokenStartTimes is not null)
            for (var i = 0; i < Tokens.Count; i++) _tokenStartTimes[i] = Tokens[i].StartTime;
        _sortedTimes = null;
        _mainClusters = main;
        _phoneticClusters = phonetic;
        LyricVisualLines = lines;
        LyricPaceLayer = lyricPace;
        TransliterationVisualLines = phoneticLines;
        TransliterationPaceLayer = transPace;
        _wrapped = _phonetic = null;
    }

    private static void LinkRuns(IReadOnlyList<LyricGlyphCluster> clusters)
    {
        for (var index = 1; index < clusters.Count; index++)
        {
            var previous = clusters[index - 1];
            var current = clusters[index];
            var from = previous.BaseState;
            var to = current.BaseState;
            current.ContinuesRun = current.VisualLineIndex == previous.VisualLineIndex &&
                                   ReferenceEquals(from.FontFace, to.FontFace) && from.FontSize == to.FontSize &&
                                   !from.IsSideways && !to.IsSideways && from.BidiLevel == to.BidiLevel &&
                                   (to.BidiLevel & 1) == 0 && from.MeasuringMode == to.MeasuringMode &&
                                   from.Origin.Y == to.Origin.Y &&
                                   Math.Abs(from.Origin.X + previous.AdvanceWidth - to.Origin.X) < 0.01f;
        }
    }

    private struct TokenBounds
    {
        public float Left, Right, TotalWidth, Consumed;
        public bool Present, Rtl;
        public int SpanIndex;

        public readonly float Width => Math.Max(Right - Left, 0.001f);
    }

    // Token IDs are dense. Reuse one scratch table across visual lines rather than
    // allocating three dictionaries plus a sorted tree for each line, while building
    // the pause-separated singing pace segments in the same pass.
    private DirectLyricVisualLine[] PrepareLines(
        IReadOnlyList<LyricGlyphCluster> clusters,
        long start,
        long end,
        out DirectLyricPaceLayer paceLayer)
    {
        if (clusters.Count == 0)
        {
            paceLayer = new DirectLyricPaceLayer([], []);
            return [];
        }

        var count = Tokens.Count;
        Span<TokenBounds> bounds = count <= 128 ? stackalloc TokenBounds[count] : new TokenBounds[count];
        Span<int> used = count <= 128 ? stackalloc int[count] : new int[count];
        bounds.Clear();
        var result = new DirectLyricVisualLine[clusters[0].LayerVisualLineCount];
        var fallbackFontSize = MathF.Max(1f, clusters[0].BaseState.FontSize);

        // A token split by wrapping shares its duration in proportion to each part's width.
        if (result.Length > 1)
        {
            for (var first = 0; first < clusters.Count;)
            {
                var last = clusters[first].VisualLineEndClusterIndexExclusive;
                var n = GatherBounds(clusters, first, last, bounds, used, out _, out _);
                foreach (var token in used[..n])
                {
                    ref var b = ref bounds[token];
                    b.TotalWidth += b.Width;
                    b.Present = false;
                }
                first = last;
            }
        }

        var allSpans = new List<FocusedLineRevealSpan>();
        var segments = new List<SingingPaceSegment>();
        var prevEndMs = long.MinValue;
        var hasCurrentSeg = false;
        long segStart = 0;
        long segEnd = 0;
        var segFirstSpan = 0;

        FocusedLineRevealSpan RegisterSpan(long spanStart, long spanEnd, float leading, float trailing, float fontSize)
        {
            var prevGap = prevEndMs == long.MinValue ? long.MaxValue : spanStart - prevEndMs;
            if (!hasCurrentSeg || prevGap >= PauseGapThresholdMs)
            {
                if (hasCurrentSeg)
                    segments.Add(new SingingPaceSegment(segStart, segEnd, segFirstSpan, allSpans.Count));
                segStart = spanStart;
                segEnd = Math.Max(spanStart, spanEnd);
                segFirstSpan = allSpans.Count;
                hasCurrentSeg = true;
            }
            else
            {
                segEnd = Math.Max(segEnd, spanEnd);
            }

            var width = MathF.Abs(trailing - leading);
            var emSpan = MathF.Max(0.45f, width / MathF.Max(1f, fontSize));
            var msPerEm = MathF.Max(1f, spanEnd - spanStart) / emSpan;
            var segIndex = segments.Count;
            var span = new FocusedLineRevealSpan(spanStart, spanEnd, leading, trailing, msPerEm, prevGap, segIndex);
            allSpans.Add(span);
            prevEndMs = Math.Max(prevEndMs, spanEnd);
            return span;
        }

        for (var first = 0; first < clusters.Count;)
        {
            var last = clusters[first].VisualLineEndClusterIndexExclusive;
            var n = GatherBounds(clusters, first, last, bounds, used, out var left, out var right);
            var keys = used[..n];
            keys.Sort();
            var lineFontSize = MathF.Max(1f, clusters[first].BaseState.FontSize);
            if (!float.IsFinite(lineFontSize) || lineFontSize <= 0f) lineFontSize = fallbackFontSize;
            var rtl = (clusters[first].BaseState.BidiLevel & 1) != 0;
            if (n > 1)
            {
                var a = bounds[keys[0]];
                var b = bounds[keys[^1]];
                rtl = (b.Left + b.Right) / 2 < (a.Left + a.Right) / 2;
            }

            var spans = new FocusedLineRevealSpan[Math.Max(n, 1)];
            if (n == 0)
            {
                spans[0] = RegisterSpan(start, end, rtl ? right : left, rtl ? left : right, lineFontSize);
            }
            else
            {
                for (var i = 0; i < n; i++)
                {
                    var token = Tokens[keys[i]];
                    ref var b = ref bounds[keys[i]];
                    var total = result.Length == 1 ? b.Width : b.TotalWidth;
                    var before = b.Consumed;
                    b.Consumed += b.Width;
                    var duration = Math.Max(token.EndTime - token.StartTime, 0);
                    var spanStart = token.StartTime + (long)Math.Round(duration * Math.Clamp(before / total, 0, 1));
                    var spanEnd = token.StartTime + (long)Math.Round(duration * Math.Clamp(b.Consumed / total, 0, 1));
                    b.SpanIndex = i;
                    b.Present = false;
                    spans[i] = RegisterSpan(spanStart, spanEnd, b.Rtl ? b.Right : b.Left, b.Rtl ? b.Left : b.Right, lineFontSize);
                }
            }

            var timeline = FocusedLineRevealTimeline.Create(spans, left, right, rtl);
            // Always populate SpanIndexes: acoustic Shape-A reveal and unified glow masks
            // inspect each cluster's span (segment id, attack/release timing) even on monotone lines.
            var indexes = new int[last - first];
            for (var i = 0; i < indexes.Length; i++)
            {
                var token = clusters[first + i].TokenStartIndex;
                if ((uint)token < (uint)count) indexes[i] = bounds[token].SpanIndex;
            }
            result[clusters[first].VisualLineIndex] = new(first, last, timeline, indexes);
            first = last;
        }

        if (hasCurrentSeg)
            segments.Add(new SingingPaceSegment(segStart, segEnd, segFirstSpan, allSpans.Count));

        paceLayer = new DirectLyricPaceLayer([.. allSpans], [.. segments]);
        return result;
    }

    private static int GatherBounds(IReadOnlyList<LyricGlyphCluster> clusters, int first, int last,
        Span<TokenBounds> bounds, Span<int> used, out float left, out float right)
    {
        left = float.MaxValue;
        right = float.MinValue;
        var n = 0;
        for (var i = first; i < last; i++)
        {
            var cluster = clusters[i];
            left = Math.Min(left, cluster.VisualLeft);
            right = Math.Max(right, cluster.VisualRight);
            var index = cluster.TokenStartIndex;
            if ((uint)index >= (uint)bounds.Length) continue;
            ref var b = ref bounds[index];
            if (!b.Present)
            {
                used[n++] = index;
                b.Left = cluster.VisualLeft;
                b.Right = cluster.VisualRight;
                b.Rtl = (cluster.BaseState.BidiLevel & 1) != 0;
                b.Present = true;
            }
            else
            {
                b.Left = Math.Min(b.Left, cluster.VisualLeft);
                b.Right = Math.Max(b.Right, cluster.VisualRight);
            }
        }
        return n;
    }
}
