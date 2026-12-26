using System;
using System.Globalization;
using Avalonia.Data.Converters;

namespace HyPlayer.UI.Converters;

public abstract class BoolToLikeConverterBase : IValueConverter
{
    protected abstract string TrueValue { get; }

    protected abstract string FalseValue { get; }

    public object Convert(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        value is true ? TrueValue : FalseValue;

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        throw new NotSupportedException();
}

public sealed class BoolToLikeIconConverter : BoolToLikeConverterBase
{
    protected override string TrueValue => "\uE10B";

    protected override string FalseValue => "\uE0B4";
}
