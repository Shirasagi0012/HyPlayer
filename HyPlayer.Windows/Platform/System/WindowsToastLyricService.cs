#nullable enable
using HyPlayer.Application.Notifications;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Platform.SystemServices;

namespace HyPlayer.WinDesktop.SystemServices;

/// <summary>
/// Wraps upstream <see cref="ToastLyricService" /> behind <see cref="IDesktopLyricService" />.
/// </summary>
public sealed class WindowsToastLyricService : IDesktopLyricService
{
    private readonly ToastLyricService _inner;

    public WindowsToastLyricService(
        PlaybackStateService state,
        LyricSettings settings,
        INotificationService notification)
    {
        _inner = new ToastLyricService(state, settings, notification);
    }

    public bool IsSupported => true;
    public bool IsEnabled => _inner.IsEnabled;
    public void Toggle() => _inner.Toggle();
}
