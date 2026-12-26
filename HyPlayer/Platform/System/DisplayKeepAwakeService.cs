namespace HyPlayer.Platform.SystemServices;

/// <summary>
/// Cross-platform fallback implementation of display keep-awake.
/// </summary>
public sealed class DisplayKeepAwakeService : IDisplayKeepAwakeService
{
    // PORT-TODO(M4): Add platform-specific idle inhibition (Linux DBus ScreenSaver / Windows DisplayRequest).
    public void RequestActive()
    {
    }

    public void RequestRelease()
    {
    }
}
