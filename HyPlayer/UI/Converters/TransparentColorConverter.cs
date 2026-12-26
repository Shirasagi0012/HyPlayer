using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace HyPlayer.UI.Converters;

public sealed class TransparentColorConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is Color convert)
            return Color.FromArgb(0, convert.R, convert.G, convert.B);
        return Colors.Transparent;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
