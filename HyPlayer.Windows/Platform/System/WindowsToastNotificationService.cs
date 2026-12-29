#nullable enable
using System;
using System.Diagnostics;
using System.Security;
using System.Threading.Tasks;
using HyPlayer.Platform.SystemServices;
using Windows.Data.Xml.Dom;
using Windows.UI.Notifications;

namespace HyPlayer.WinDesktop.SystemServices;

/// <summary>
/// Sends Windows Action Center notifications via <see cref="ToastNotificationManager" />
/// when running with MSIX package identity.
/// </summary>
public sealed class WindowsToastNotificationService : ISystemNotificationService
{
    private readonly object _gate = new();
    private ToastNotifier? _notifier;
    private bool _unsupported;

    public bool IsSupported => OperatingSystem.IsWindows() && !_unsupported;

    public Task ShowAsync(
        string title,
        string? message = null,
        SystemNotificationUrgency urgency = SystemNotificationUrgency.Normal)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(title);
        if (!IsSupported)
            return Task.CompletedTask;

        try
        {
            var notifier = GetOrCreateNotifier();
            if (notifier is null || notifier.Setting != NotificationSetting.Enabled)
                return Task.CompletedTask;

            var escapedTitle = SecurityElement.Escape(title) ?? string.Empty;
            var escapedMessage = SecurityElement.Escape(message ?? string.Empty) ?? string.Empty;
            var xml = new XmlDocument();
            xml.LoadXml($"""
                <toast>
                  <visual>
                    <binding template="ToastGeneric">
                      <text>{escapedTitle}</text>
                      <text>{escapedMessage}</text>
                    </binding>
                  </visual>
                </toast>
                """);

            notifier.Show(new ToastNotification(xml));
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Windows toast notification failed: {ex.Message}");
        }

        return Task.CompletedTask;
    }

    private ToastNotifier? GetOrCreateNotifier()
    {
        lock (_gate)
        {
            if (_unsupported) return null;
            if (_notifier is not null) return _notifier;
            try
            {
                _notifier = ToastNotificationManager.CreateToastNotifier();
                return _notifier;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"ToastNotificationManager unavailable (likely running unpackaged): {ex.Message}");
                _unsupported = true;
                return null;
            }
        }
    }
}
