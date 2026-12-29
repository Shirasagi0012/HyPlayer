#nullable enable
using System.Runtime.InteropServices;
using System.Threading;
using HyPlayer.Platform.SystemServices;

namespace HyPlayer.WinDesktop.SystemServices;

/// <summary>
/// Win32 display keep-awake implementation using <c>SetThreadExecutionState</c>.
/// Reliable for desktop Win32 / Full-Trust MSIX apps (unlike UWP DisplayRequest which requires CoreWindow).
/// </summary>
public sealed partial class WindowsDisplayKeepAwakeService : IDisplayKeepAwakeService
{
    private const uint EsContinuous = 0x80000000;
    private const uint EsSystemRequired = 0x00000001;
    private const uint EsDisplayRequired = 0x00000002;

    private int _refCount;

    [LibraryImport("kernel32.dll")]
    private static partial uint SetThreadExecutionState(uint esFlags);

    public void RequestActive()
    {
        if (Interlocked.Increment(ref _refCount) == 1)
            SetThreadExecutionState(EsContinuous | EsDisplayRequired | EsSystemRequired);
    }

    public void RequestRelease()
    {
        var count = Interlocked.Decrement(ref _refCount);
        if (count <= 0)
        {
            Interlocked.Exchange(ref _refCount, 0);
            SetThreadExecutionState(EsContinuous);
        }
    }
}
