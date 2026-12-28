#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Avalonia.Media;
using HyPlayer.Domain;
using HyPlayer.Platform.Imaging;

namespace HyPlayer.Features.Playback.Services;

public sealed record CoverColorSnapshot(
    byte[] SourceCoverBytes,
    ColorGeneratorType GeneratorType,
    bool UseLab,
    Color MainColor,
    Color ThemeColor,
    IReadOnlyList<Vector3>? Palette,
    Vector3[] NormalizedPaletteVectors,
    double Luminance)
{
    public bool Matches(byte[] coverBytes, ColorGeneratorType generatorType, bool useLab, bool needPalette) =>
        ReferenceEquals(SourceCoverBytes, coverBytes) &&
        GeneratorType == generatorType &&
        (!needPalette || (Palette is not null && UseLab == useLab));
}

public readonly record struct CoverThemeEvaluation(
    bool IsBright,
    bool DimBackground,
    float DimAmount,
    bool EffectiveBrightTheme);

/// <summary>
/// Stateless cover color / palette extractor and brightness evaluator shared by
/// <see cref="PlaybackStateService"/>, expanded player, and headless desktop widgets.
/// </summary>
public static class CoverColorAnalyzer
{
    public static Task<CoverColorSnapshot?> ExtractAsync(
        byte[] coverBytes,
        ColorGeneratorType generatorType,
        bool useLab,
        bool needPalette)
    {
        ArgumentNullException.ThrowIfNull(coverBytes);
        return Task.Run(() => ExtractCoreAsync(coverBytes, generatorType, useLab, needPalette));
    }

    public static CoverThemeEvaluation EvaluateTheme(
        CoverColorSnapshot colors,
        LyricColor lyricColor,
        BackgroundType backgroundType,
        float maxBackgroundDim = 0.38f)
    {
        var isBright = lyricColor is LyricColor.Auto or LyricColor.FollowCover
            ? !new Vector3(colors.ThemeColor.R, colors.ThemeColor.G, colors.ThemeColor.B).RGBVectorLStarIsDark()
            : lyricColor == LyricColor.Black;
        var dimBackground = isBright && lyricColor != LyricColor.Black && backgroundType != BackgroundType.LikeApple;
        var dimAmount = dimBackground
            ? (float)Math.Clamp((colors.Luminance - 0.35) / 0.65 * 0.45, 0.08, maxBackgroundDim)
            : 0f;
        return new CoverThemeEvaluation(isBright, dimBackground, dimAmount, isBright && !dimBackground);
    }

    private static async Task<CoverColorSnapshot?> ExtractCoreAsync(
        byte[] coverBytes,
        ColorGeneratorType generatorType,
        bool useLab,
        bool needPalette)
    {
        try
        {
            Color mainColor;
            using (var ms1 = new MemoryStream(coverBytes, writable: false))
            {
                mainColor = await ColorHelper.ExtractThemeColorFromStream(ms1, generatorType).ConfigureAwait(false);
            }

            List<Vector3>? palette = null;
            if (needPalette)
            {
                using var ms2 = new MemoryStream(coverBytes, writable: false);
                palette = await ColorHelper.ExtractPaletteFromStream(ms2, generatorType, useLab).ConfigureAwait(false);
            }

            var theme = mainColor;
            if (palette is { Count: > 0 })
            {
                var avg = Vector3.Zero;
                foreach (var item in palette) avg += item;
                avg /= palette.Count;
                theme = Color.FromArgb(
                    255,
                    (byte)Math.Clamp(avg.X, 0, 255),
                    (byte)Math.Clamp(avg.Y, 0, 255),
                    (byte)Math.Clamp(avg.Z, 0, 255));
            }

            var luminance = (0.2126 * theme.R + 0.7152 * theme.G + 0.0722 * theme.B) / 255.0;
            var normalized = palette is { Count: > 0 }
                ? palette.Select(v => v / 255f).ToArray()
                : [];

            return new CoverColorSnapshot(
                coverBytes, generatorType, useLab, mainColor, theme, palette, normalized, luminance);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CoverColorAnalyzer] Color extraction failed: {ex.Message}");
            return null;
        }
    }
}
