using System;
using System.Globalization;
using Avalonia.Controls;
using Avalonia.Data.Converters;

namespace HyPlayer.UI.Converters;

public sealed class SongListSelectModeConverter : IValueConverter
{
    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? SelectionMode.Multiple : SelectionMode.Single;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
