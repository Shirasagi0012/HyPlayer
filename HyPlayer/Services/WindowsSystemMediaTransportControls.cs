using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using System;
using Windows.Media;
using WinRT;

namespace HyPlayer.Services;

/// <summary>
/// Creates SMTC for the unpackaged Avalonia main window.
/// </summary>
internal static class WindowsSystemMediaTransportControls
{
    private const string RuntimeClassName = "Windows.Media.SystemMediaTransportControls";

    private static readonly Guid InteropInterfaceId =
        new("DDB0472D-C911-4A1F-86D9-DC3D71A95F5A");

    private static readonly Guid SystemMediaTransportControlsInterfaceId =
        new("99FA3FF4-1742-42A6-902E-087D41F965EC");

    public static unsafe SystemMediaTransportControls GetForMainWindow()
    {
        var handle = GetMainWindowHandle();
        using var interop = ActivationFactory.Get(RuntimeClassName, InteropInterfaceId);
        var result = IntPtr.Zero;
        var interfaceId = SystemMediaTransportControlsInterfaceId;
        var vtable = *(IntPtr**)interop.ThisPtr;
        var getForWindow =
            (delegate* unmanaged[Stdcall, MemberFunction]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtable[6];

        var hresult = getForWindow(interop.ThisPtr, handle, &interfaceId, &result);
        ExceptionHelpers.ThrowExceptionForHR(hresult);

        try
        {
            return MarshalInspectable<SystemMediaTransportControls>.FromAbi(result);
        }
        finally
        {
            MarshalInspectable<SystemMediaTransportControls>.DisposeAbi(result);
        }
    }

    private static IntPtr GetMainWindowHandle()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            desktop.MainWindow?.TryGetPlatformHandle() is not { Handle: not 0 } platformHandle)
        {
            throw new InvalidOperationException("The main window is not ready for media controls.");
        }

        return platformHandle.Handle;
    }
}
