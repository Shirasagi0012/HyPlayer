using System;
using System.Globalization;
using Avalonia.Data.Converters;
using Avalonia.Media;

namespace HyPlayer.UI.Converters;

public sealed class NullableColorToColorConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is Color c ? c : Colors.Transparent;

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value;
}
