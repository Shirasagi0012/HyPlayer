using System.Threading.Tasks;

namespace HyPlayer.Services.Abstractions;

public enum SystemNotificationUrgency : byte
{
    Low = 0,
    Normal = 1,
    Critical = 2
}

/// <summary>
/// Shows operating-system notifications independently from in-app TeachingTips.
/// </summary>
public interface ISystemNotificationService
{
    bool IsSupported { get; }

    Task ShowAsync(
        string title,
        string? message = null,
        SystemNotificationUrgency urgency = SystemNotificationUrgency.Normal);
}
