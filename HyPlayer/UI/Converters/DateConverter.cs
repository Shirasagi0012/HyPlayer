using System;
using System.Globalization;
using Avalonia;
using Avalonia.Data.Converters;

namespace HyPlayer.UI.Converters;

public sealed class DateConverter : IValueConverter
{
    public object? Convert(object? value, Type targetType, object? parameter, CultureInfo culture)
    {
        if (value is long l) return FriendFormat(GetDateTimeFromTimeStamp(l));
        if (value is int i) return FriendFormat(GetDateTimeFromTimeStamp(i));
        if (value is DateTime time) return FriendFormat(time);
        return null;
    }

    public object ConvertBack(object? value, Type targetType, object? parameter, CultureInfo culture) =>
        AvaloniaProperty.UnsetValue;

    public static DateTime GetDateTimeFromTimeStamp(long timestamp) =>
        new DateTime(1970, 1, 1).AddTicks(timestamp * 10000);

    public static string FriendFormat(DateTime dateTime)
    {
        try
        {
            var now = DateTime.UtcNow.Ticks;
            var tick = dateTime.Ticks;
            var diff = now - tick;
            var diffDt = new DateTime(diff);
            if (diffDt.Year <= 1 && diffDt.Month < 4)
            {
                if (diffDt.Month <= 1)
                {
                    if (diffDt.Day <= 1)
                    {
                        if (diffDt.Hour < 1)
                            return diffDt.Minute < 2 ? "刚刚" : $"{diffDt.Minute}分钟前";

                        return $"{diffDt.Hour}小时前";
                    }

                    return $"{diffDt.Day}天前";
                }

                return $"{diffDt.Month - 1}个月前";
            }

            return dateTime.ToString("yyyy/MM/dd");
        }
        catch
        {
            return dateTime.ToString("yyyy/MM/dd");
        }
    }
}
