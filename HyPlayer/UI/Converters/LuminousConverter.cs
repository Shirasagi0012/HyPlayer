using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace HyPlayer.UI.Converters;

public sealed class LuminousConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is 6;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
