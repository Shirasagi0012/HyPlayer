#if HYPLAYER_LINUX
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.Platforms.Linux.DBus;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using Tmds.DBus.Protocol;

namespace HyPlayer.Services.Platforms.Linux;

/// <summary>
/// Sends desktop notifications through org.freedesktop.Notifications.
/// </summary>
public sealed class LinuxSystemNotificationService : ISystemNotificationService
{
    private const string ServiceName = "org.freedesktop.Notifications";
    private const string ObjectPath = "/org/freedesktop/Notifications";

    public bool IsSupported => OperatingSystem.IsLinux() && DBusAddress.Session is not null;

    public async Task ShowAsync(
        string title,
        string? message = null,
        SystemNotificationUrgency urgency = SystemNotificationUrgency.Normal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (!IsSupported)
            throw new PlatformNotSupportedException(
                "The Linux desktop notification service is not available.");

        try
        {
            var service = new DBusService(DBusConnection.Session, ServiceName);
            var notifications = service.CreateNotifications(ObjectPath);
            var hints = new Dictionary<string, VariantValue>
            {
                ["urgency"] = VariantValue.Byte((byte)urgency)
            };
            await notifications.NotifyAsync(
                "HyPlayer",
                0,
                string.Empty,
                title,
                EscapeBodyMarkup(message ?? string.Empty),
                [],
                hints,
                -1);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Linux system notification failed: {ex.Message}");
        }
    }

    private static string EscapeBodyMarkup(string value) => value
        .Replace("&", "&amp;", StringComparison.Ordinal)
        .Replace("<", "&lt;", StringComparison.Ordinal)
        .Replace(">", "&gt;", StringComparison.Ordinal);
}
#endif
