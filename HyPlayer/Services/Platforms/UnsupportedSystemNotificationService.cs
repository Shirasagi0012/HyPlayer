using HyPlayer.Services.Abstractions;
using System;
using System.Threading.Tasks;

namespace HyPlayer.Services.Platforms;

public sealed class UnsupportedSystemNotificationService : ISystemNotificationService
{
    public bool IsSupported => false;

    public Task ShowAsync(
        string title,
        string? message = null,
        SystemNotificationUrgency urgency = SystemNotificationUrgency.Normal) =>
        Task.FromException(new PlatformNotSupportedException(
            "System notifications are not available on this platform."));
}
