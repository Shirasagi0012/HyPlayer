using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Data.Converters;
using Avalonia.Media;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Services.Abstractions;

namespace HyPlayer.Classes;

/// <summary>
/// Strongly typed converters shared by the Avalonia views.
/// </summary>
/// <remarks>
/// These are static values rather than application resources. Consume them from
/// AXAML with <c>{x:Static classes:HyPlayerConverters.MemberName}</c>.
/// </remarks>
public static class HyPlayerConverters
{
    // PORT-TODO(Stage 1): The former ImageUrlToImageSourceConverter is replaced
    // by the Avalonia ImageEx control when its consuming views are migrated.
    // PageToNavigationViewIndicatorConverter and ThumbConverter move with the
    // FANavigationView/PageNavigationHost and PlayBar migrations respectively.

    public static readonly FuncValueConverter<Color, Color> TransparentColor =
        new(color => color is { } value
            ? Color.FromArgb(0, value.R, value.G, value.B)
            : Colors.Transparent);

    public static readonly FuncValueConverter<bool, bool> ReversedBoolean =
        new(value => !value.GetValueOrDefault());

    public static readonly FuncValueConverter<bool, Thickness> PlayBarMargin =
        new(value => value.GetValueOrDefault() ? new Thickness(16) : new Thickness(0));

    public static readonly FuncValueConverter<bool, CornerRadius> PlayBarCornerRadius =
        new(value => value.GetValueOrDefault() ? new CornerRadius(4) : new CornerRadius(8, 8, 0, 0));

    public static readonly FuncValueConverter<bool, CornerRadius> PlayBarImageRadius =
        new(value => value.GetValueOrDefault() ? new CornerRadius(4) : new CornerRadius(8, 0, 0, 0));

    public static readonly FuncValueConverter<bool, SelectionMode> SongListSelectionMode =
        new(value => value.GetValueOrDefault() ? SelectionMode.Multiple : SelectionMode.Single);

    public static readonly FuncValueConverter<bool, string> PausedToString =
        new(value => value.GetValueOrDefault() ? "继续" : "暂停");

    public static readonly FuncValueConverter<int, double> AlbumShadowOpacity =
        new(_ => Ioc.Default.GetRequiredService<Setting>().albumRound ||
                 Ioc.Default.GetRequiredService<Setting>().expandAlbumBreath
            ? 0
            : Ioc.Default.GetRequiredService<Setting>().expandedCoverShadowDepth / 10d);

    public static readonly FuncValueConverter<bool, bool> ReversedBooleanToIsVisible =
        new(value => !value.GetValueOrDefault());

    public static readonly FuncValueConverter<bool, bool> NegationBooleanToIsVisible =
        new(value => value.GetValueOrDefault());

    public static readonly FuncValueConverter<RomajiSource, int> RomajiSourceToInt =
        new(value => (int)value.GetValueOrDefault(), value => (RomajiSource)value.GetValueOrDefault());

    public static readonly FuncValueConverter<LyricColor, int> LyricColorToInt =
        new(value => (int)value.GetValueOrDefault(), value => (LyricColor)value.GetValueOrDefault());

    public static readonly FuncValueConverter<LyricAlignment, int> LyricAlignmentToInt =
        new(value => (int)value.GetValueOrDefault(), value => (LyricAlignment)value.GetValueOrDefault());

    public static readonly FuncValueConverter<ThemeRequest, int> ThemeRequestToInt =
        new(value => (int)value.GetValueOrDefault(), value => (ThemeRequest)value.GetValueOrDefault());

    public static readonly FuncValueConverter<BackgroundType, int> BackgroundTypeToInt =
        new(value => (int)value.GetValueOrDefault(), value => (BackgroundType)value.GetValueOrDefault());

    public static readonly FuncValueConverter<UpdateSource, int> UpdateSourceToInt =
        new(value => (int)value.GetValueOrDefault(), value => (UpdateSource)value.GetValueOrDefault());

    public static readonly FuncValueConverter<long, string> Date =
        new(value => value is { } timestamp
            ? FriendFormat(GetDateTimeFromTimeStamp(timestamp))
            : string.Empty);

    public static readonly FuncValueConverter<Color?, Color> NullableColorToColor =
        new(value => value ?? Colors.Transparent);

    public static readonly FuncValueConverter<string, bool> EmptyStringToIsVisible =
        new(value => !string.IsNullOrEmpty(value));

    public static readonly FuncValueConverter<BackgroundType, bool> ShaderIsVisible =
        new(value => value == BackgroundType.Isolation);

    public static readonly FuncValueConverter<int, bool> Luminous =
        new(value => value == 6);

    public static readonly FuncValueConverter<bool, string> BoolToLikeIcon =
        new(value => value.GetValueOrDefault() ? "\uE10B" : "\uE0B4");

    public static readonly FuncValueConverter<bool, string> BoolToLikeString =
        new(value => value.GetValueOrDefault() ? "已收藏" : "收藏");

    public static readonly FuncValueConverter<bool, IBrush?> BooleanToBarPlayBarBrush =
        new(value => value.GetValueOrDefault()
            ? GetThemeBrush("SystemControlAcrylicWindowBrush", GetThemeBrush("NormalWindowBackgroundAcrylic", null))
            : null);

    public static readonly FuncValueConverter<bool, IBrush?> BooleanToGridPlayBarBrush =
        new(value => GetGridPlayBarBrush(value.GetValueOrDefault()));

    public static readonly FuncValueConverter<bool, IBrush?> BooleanToWindowBrush =
        new(value => GetWindowBrush(value.GetValueOrDefault()));

    private static IBrush? GetGridPlayBarBrush(bool playBarBackgroundAcrylic)
    {
        if (playBarBackgroundAcrylic || Ioc.Default.GetRequiredService<IUIStateService>().IsExpanded)
            return null;

        return Ioc.Default.GetRequiredService<Setting>().acrylicBackgroundStatus
            ? GetThemeBrush("GridPlayBarBackgroundAcrylic", null)
            : GetThemeBrush("SystemControlAcrylicElementMediumHighBrush", null);
    }

    private static IBrush? GetWindowBrush(bool acrylicBackgroundEnabled)
    {
        if (!acrylicBackgroundEnabled)
            return null;

        var setting = Ioc.Default.GetRequiredService<Setting>();
        if (!setting.CustomAcrylic)
            return GetThemeBrush("NormalWindowBackgroundAcrylic", null);

        var tint = GetThemeColor("SystemRevealAltHighColor", Colors.White);
        var opacity = (byte)Math.Round(Math.Clamp(setting.CustomTintOpacity, 0, 1) * byte.MaxValue);
        return new SolidColorBrush(Color.FromArgb(opacity, tint.R, tint.G, tint.B));
    }

    private static IBrush? GetThemeBrush(object resourceKey, IBrush? fallback)
    {
        if (Application.Current?.Resources.TryGetResource(
                resourceKey,
                Application.Current.ActualThemeVariant,
                out var resource) == true && resource is IBrush brush)
            return brush;

        return fallback;
    }

    private static Color GetThemeColor(object resourceKey, Color fallback)
    {
        if (Application.Current?.Resources.TryGetResource(
                resourceKey,
                Application.Current.ActualThemeVariant,
                out var resource) == true)
        {
            return resource switch
            {
                Color color => color,
                ISolidColorBrush brush => brush.Color,
                _ => fallback
            };
        }

        return fallback;
    }

    public static DateTime GetDateTimeFromTimeStamp(long timestamp) =>
        DateTime.UnixEpoch.AddMilliseconds(timestamp);

    public static string FriendFormat(DateTime dateTime)
    {
        try
        {
            var difference = new DateTime(DateTime.UtcNow.Ticks - dateTime.Ticks);
            if (difference.Year <= 1 && difference.Month < 4)
            {
                if (difference.Month <= 1)
                {
                    if (difference.Day <= 1)
                    {
                        if (difference.Hour < 1)
                            return difference.Minute < 2 ? "刚刚" : $"{difference.Minute}分钟前";

                        return $"{difference.Hour}小时前";
                    }

                    return $"{difference.Day}天前";
                }

                return $"{difference.Month - 1}个月前";
            }
        }
        catch
        {
            // Preserve the UWP converter's fallback formatting for invalid timestamps.
        }

        return dateTime.ToString("yyyy/MM/dd");
    }
}
