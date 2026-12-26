using System;
using System.Globalization;
using Avalonia.Data.Converters;
using HyPlayer.Domain;

namespace HyPlayer.UI.Converters;

public sealed class ShaderConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is BackgroundType.Isolation;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
