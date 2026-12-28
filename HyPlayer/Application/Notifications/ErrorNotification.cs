using System;
using System.Text.RegularExpressions;
using HyPlayer.Application.Loading;
using HyPlayer.Platform.SystemServices;

namespace HyPlayer.Application.Notifications;

internal static partial class ErrorNotification
{
    public static void ShowException(this INotificationService notification, string title, Exception exception)
    {
        notification.ShowErrorDetails(title, exception.Message, LoadFailureClassifier.Describe(exception));
    }

    public static void ShowErrorDetails(this INotificationService notification, string title, string message,
        string detail)
    {
        if (string.IsNullOrWhiteSpace(detail))
        {
            notification.ShowMessage(title, message);
            return;
        }

        notification.ShowAction(title, message, "复制错误详情", () =>
        {
            _ = CopyDetailsAsync(notification, FormatDetails(title, message, detail));
        });
    }

    private static async System.Threading.Tasks.Task CopyDetailsAsync(INotificationService notification, string text)
    {
        try
        {
            if (await AvaloniaPlatformBridge.TryCopyTextAsync(text))
            {
                notification.ShowMessage("已复制错误详情");
                return;
            }
        }
        catch (Exception error)
        {
            System.Diagnostics.Debug.WriteLine($"Clipboard write failed: {error.GetType().Name}");
        }

        notification.ShowMessage("复制错误详情失败", "无法写入剪贴板，请稍后重试");
    }

    internal static string FormatDetails(string title, string message, string detail)
    {
        var text = $"{title}\r\n{message}\r\n{detail.Replace(" <- ", "\r\n  ← ")}";
        return SensitiveText().Replace(text, "[已隐藏]");
    }

    [GeneratedRegex("""https?://[^\s"']+|\b(?:cookie|authorization|music_u|music_a|__csrf|[\w-]*token|password)["']?[ \t]*[:=][^\r\n]*""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SensitiveText();
}
