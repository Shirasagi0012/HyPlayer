using System;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;

namespace HyPlayer.UI.Converters;

public sealed class ThumbConverter : AvaloniaObject, IValueConverter
{
    public static readonly StyledProperty<double> SecondValueProperty =
        AvaloniaProperty.Register<ThumbConverter, double>(nameof(SecondValue));

    public double SecondValue
    {
        get => GetValue(SecondValueProperty);
        set => SetValue(SecondValueProperty, value);
    }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is null || !double.TryParse(value.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var ms))
            return "00:00:00";

        return TimeSpan.FromMilliseconds(ms).ToString(@"hh\:mm\:ss");
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}
