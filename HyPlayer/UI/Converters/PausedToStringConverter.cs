using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace HyPlayer.UI.Converters;

public sealed class PausedToStringConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (parameter is true) return "重试";
        return value is true ? "继续" : "暂停";
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
