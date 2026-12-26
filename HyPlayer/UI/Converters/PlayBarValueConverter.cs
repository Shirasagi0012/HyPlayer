using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace HyPlayer.UI.Converters;

public abstract class PlayBarValueConverter : IValueConverter
{
    protected abstract object ExpandedValue { get; }

    protected abstract object CompactValue { get; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? ExpandedValue : CompactValue;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
