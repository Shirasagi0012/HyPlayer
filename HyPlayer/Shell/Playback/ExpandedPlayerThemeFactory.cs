#nullable enable
using System;
using Avalonia.Media;
using HyPlayer.Domain;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Playback.Services;

namespace HyPlayer.Shell.Playback;

public readonly record struct PlaybackThemeColors(
    Color AccentColor,
    Color IdleColor,
    Color KaraokeAccentColor,
    bool IsBright);

public static class ExpandedPlayerThemeFactory
{
    public static PlaybackThemeSnapshot Create(
        UISettings uiSettings,
        LyricSettings lyricSettings,
        Color? albumMainColor,
        bool isBright,
        BackgroundType? effectiveBackgroundType = null,
        byte darkIdleAlpha = 66)
    {
        var colors = ResolveColors(uiSettings, lyricSettings, albumMainColor, isBright, effectiveBackgroundType, darkIdleAlpha);
        return new PlaybackThemeSnapshot(
            new SolidColorBrush(colors.AccentColor),
            new SolidColorBrush(colors.IdleColor),
            colors.KaraokeAccentColor,
            colors.IsBright);
    }

    public static PlaybackThemeColors ResolveColors(
        UISettings uiSettings,
        LyricSettings lyricSettings,
        Color? albumMainColor,
        bool isBright,
        BackgroundType? effectiveBackgroundType = null,
        byte darkIdleAlpha = 66)
    {
        Color accent;
        Color idle;
        if (uiSettings.LyricColor != LyricColor.FollowCover || albumMainColor is null)
        {
            if (isBright)
            {
                accent = Color.FromArgb(255, 0, 0, 0);
                idle = Color.FromArgb(114, 0, 0, 0);
            }
            else
            {
                accent = Color.FromArgb(255, 255, 255, 255);
                idle = Color.FromArgb(darkIdleAlpha, 255, 255, 255);
            }
        }
        else if ((effectiveBackgroundType ?? uiSettings.ExpandedPlayerBackgroundType) == BackgroundType.CoverBlur || isBright)
        {
            accent = AdjustBrightness(albumMainColor.Value, -0.3f);
            idle = Color.FromArgb(150, accent.R, accent.G, accent.B);
        }
        else
        {
            accent = AdjustBrightness(albumMainColor.Value, 0.3f);
            var idleBase = AdjustBrightness(accent, -0.15f);
            idle = Color.FromArgb(150, idleBase.R, idleBase.G, idleBase.B);
        }

        var finalAccent = lyricSettings.PureLyricFocusingColor ?? accent;
        var finalIdle = lyricSettings.PureLyricIdleColor ?? idle;
        var karaokeAccent = lyricSettings.KaraokeLyricFocusingColor ?? finalAccent;
        return new PlaybackThemeColors(finalAccent, finalIdle, karaokeAccent, isBright);
    }

    private static Color AdjustBrightness(Color color, float percentage)
    {
        var adjustment = (int)(255 * percentage);
        var r = Math.Clamp(color.R + adjustment, 0, 255);
        var g = Math.Clamp(color.G + adjustment, 0, 255);
        var b = Math.Clamp(color.B + adjustment, 0, 255);
        return Color.FromArgb(color.A, (byte)r, (byte)g, (byte)b);
    }
}
