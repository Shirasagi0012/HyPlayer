using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace HyPlayer.UI.Converters;

public sealed class ImageUrlToImageSourceConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is not string url || !Uri.TryCreate(url, UriKind.Absolute, out var uri))
            return null;
        var separator = string.IsNullOrEmpty(uri.Query) ? "?" : "&";
        return new Uri(url + separator + "param=70y70");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
