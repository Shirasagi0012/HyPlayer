#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace HyPlayer.LyricRenderer.Text;

internal static class InferredLyricWordTokenizer
{
    public static IReadOnlyList<LyricTextToken> Infer(
        string text,
        string? transliteration,
        long lineStartTime,
        long lineEndTime)
    {
        if (string.IsNullOrEmpty(text)) return [];
        var spans = GetWordSpans(text);
        if (spans.Count == 0)
        {
            spans = GetGraphemeSpans(text);
        }
        var transliterationSlices = SplitProportionally(transliteration, spans.Count);
        var weights = spans.Select(span => Math.Max(1, CountGraphemes(text.AsSpan(span.Start, span.Length).ToString()))).ToArray();
        var totalWeight = Math.Max(1, weights.Sum());
        var duration = Math.Max(0, lineEndTime - lineStartTime);
        var elapsedWeight = 0;
        var result = new List<LyricTextToken>(spans.Count);
        for (var index = 0; index < spans.Count; index++)
        {
            var span = spans[index];
            var start = lineStartTime + duration * elapsedWeight / totalWeight;
            elapsedWeight += weights[index];
            var end = index == spans.Count - 1
                ? lineEndTime
                : lineStartTime + duration * elapsedWeight / totalWeight;
            result.Add(new LyricTextToken(
                text.Substring(span.Start, span.Length),
                start,
                end,
                transliterationSlices.Count > index ? transliterationSlices[index] : null,
                isInferred: true));
        }
        return result;
    }

    private static List<(int Start, int Length)> GetWordSpans(string text)
    {
        var starts = StringInfo.ParseCombiningCharacters(text);
        if (starts.Length == 0) return [];

        var spans = new List<(int Start, int Length)>(starts.Length);
        var i = 0;
        while (i < starts.Length)
        {
            var tokenStart = starts[i];
            var firstEnd = i + 1 < starts.Length ? starts[i + 1] : text.Length;
            Rune.DecodeFromUtf16(text.AsSpan(tokenStart, firstEnd - tokenStart), out var rune, out _);

            if (IsWordChar(rune))
            {
                i++;
                while (i < starts.Length)
                {
                    var s = starts[i];
                    var e = i + 1 < starts.Length ? starts[i + 1] : text.Length;
                    Rune.DecodeFromUtf16(text.AsSpan(s, e - s), out var nextRune, out _);
                    if (!IsWordChar(nextRune)) break;
                    i++;
                }
            }
            else
            {
                i++;
            }

            // Attach immediately following whitespace/punctuation to the preceding token so reveal flows continuously.
            while (i < starts.Length)
            {
                var s = starts[i];
                var e = i + 1 < starts.Length ? starts[i + 1] : text.Length;
                Rune.DecodeFromUtf16(text.AsSpan(s, e - s), out var trailRune, out _);
                if (!Rune.IsWhiteSpace(trailRune) && !IsTrailingPunctuation(trailRune)) break;
                i++;
            }

            var tokenEnd = i < starts.Length ? starts[i] : text.Length;
            if (tokenEnd > tokenStart)
                spans.Add((tokenStart, tokenEnd - tokenStart));
        }

        return spans;
    }

    private static bool IsWordChar(Rune rune)
    {
        var v = rune.Value;
        // CJK ideographs and Kana are segmented individually like WordsSegmenter.
        if (v is (>= 0x3040 and <= 0x30FF) or (>= 0x3400 and <= 0x9FFF) or (>= 0xF900 and <= 0xFAFF))
            return false;
        return Rune.IsLetterOrDigit(rune) || v == '\'' || v == '\u2019';
    }

    private static bool IsTrailingPunctuation(Rune rune)
    {
        var cat = Rune.GetUnicodeCategory(rune);
        return cat is UnicodeCategory.OtherPunctuation
            or UnicodeCategory.ClosePunctuation
            or UnicodeCategory.FinalQuotePunctuation
            or UnicodeCategory.DashPunctuation;
    }

    private static List<(int Start, int Length)> GetGraphemeSpans(string text)
    {
        var starts = StringInfo.ParseCombiningCharacters(text);
        var result = new List<(int Start, int Length)>(starts.Length);
        for (var index = 0; index < starts.Length; index++)
        {
            var end = index == starts.Length - 1 ? text.Length : starts[index + 1];
            result.Add((starts[index], end - starts[index]));
        }
        return result;
    }

    private static IReadOnlyList<string?> SplitProportionally(string? text, int count)
    {
        if (string.IsNullOrEmpty(text) || count <= 0) return [];
        var starts = StringInfo.ParseCombiningCharacters(text);
        var result = new string?[count];
        for (var index = 0; index < count; index++)
        {
            var glyphStart = starts.Length * index / count;
            var glyphEnd = starts.Length * (index + 1) / count;
            var sourceStart = glyphStart < starts.Length ? starts[glyphStart] : text.Length;
            var sourceEnd = glyphEnd < starts.Length ? starts[glyphEnd] : text.Length;
            result[index] = text[sourceStart..sourceEnd];
        }
        return result;
    }

    private static int CountGraphemes(string text) => StringInfo.ParseCombiningCharacters(text).Length;

    private static string DetectLanguage(string text)
    {
        foreach (var rune in text.EnumerateRunes())
        {
            var value = rune.Value;
            if (value is >= 0x3040 and <= 0x30ff) return "ja-JP";
            if (value is >= 0xac00 and <= 0xd7af) return "ko-KR";
        }
        foreach (var rune in text.EnumerateRunes())
        {
            if (rune.Value is >= 0x3400 and <= 0x9fff) return "zh-CN";
        }
        return "en-US";
    }
}
