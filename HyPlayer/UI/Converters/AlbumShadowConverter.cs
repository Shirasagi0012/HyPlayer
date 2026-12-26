using System;
using System.Globalization;
using Avalonia.Data.Converters;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Domain.Settings;

namespace HyPlayer.UI.Converters;

public sealed class AlbumShadowConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        var settings = Ioc.Default.GetRequiredService<UISettings>();
        return settings.AlbumRound || settings.ExpandAlbumBreath
            ? 0d
            : (double)settings.ExpandedCoverShadowDepth / 10d;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
