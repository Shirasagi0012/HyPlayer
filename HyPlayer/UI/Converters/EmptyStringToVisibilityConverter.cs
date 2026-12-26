using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace HyPlayer.UI.Converters;

public sealed class EmptyStringToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is string strVal && !string.IsNullOrEmpty(strVal);

    public object? ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value;
}
