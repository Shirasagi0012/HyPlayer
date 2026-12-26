using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace HyPlayer.UI.Converters;

public sealed class ReversedBooleanToVisibilityConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not true;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is not true;
}
