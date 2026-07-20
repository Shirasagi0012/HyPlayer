using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using HyPlayer.Services.Abstractions;
using System;
using Windows.ApplicationModel.DataTransfer;
using WinRT;

namespace HyPlayer.Services.Platforms.Windows;

/// <summary>
/// Hosts the Windows share UI for the unpackaged Avalonia main window.
/// </summary>
public sealed class WindowsShareService : IShareService
{
    private DataTransferManager? dataTransferManager;
    private IntPtr windowHandle;
    private ShareRequest? currentRequest;

    public bool IsSupported => true;

    public void ShowWebLink(Uri webLink, string title, string? description = null)
    {
        ArgumentNullException.ThrowIfNull(webLink);
        ArgumentException.ThrowIfNullOrWhiteSpace(title);

        var handle = GetMainWindowHandle();
        EnsureDataTransferManager(handle);
        currentRequest = new ShareRequest(webLink, title, description);
        DataTransferManagerInterop.ShowShareUIForWindow(handle);
    }

    private void EnsureDataTransferManager(IntPtr handle)
    {
        if (dataTransferManager is not null && windowHandle == handle)
            return;

        if (dataTransferManager is not null)
            dataTransferManager.DataRequested -= OnDataRequested;

        dataTransferManager = DataTransferManagerInterop.GetForWindow(handle);
        dataTransferManager.DataRequested += OnDataRequested;
        windowHandle = handle;
    }

    private void OnDataRequested(DataTransferManager sender, DataRequestedEventArgs args)
    {
        if (currentRequest is not { } request)
        {
            args.Request.FailWithDisplayText("没有可分享的内容");
            return;
        }

        var data = new DataPackage();
        data.Properties.Title = request.Title;
        if (!string.IsNullOrWhiteSpace(request.Description))
            data.Properties.Description = request.Description;
        data.SetWebLink(request.WebLink);
        args.Request.Data = data;
    }

    private static IntPtr GetMainWindowHandle()
    {
        if (Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop ||
            desktop.MainWindow?.TryGetPlatformHandle() is not { Handle: not 0 } platformHandle)
        {
            throw new InvalidOperationException("The main window is not ready for sharing.");
        }

        return platformHandle.Handle;
    }

    private sealed record ShareRequest(Uri WebLink, string Title, string? Description);

    private static class DataTransferManagerInterop
    {
        private const string RuntimeClassName =
            "Windows.ApplicationModel.DataTransfer.DataTransferManager";

        private static readonly Guid InteropInterfaceId =
            new("3A3DCD6C-3EAB-43DC-BCDE-45671CE800C8");

        private static readonly Guid DataTransferManagerInterfaceId =
            new("A5CAEE9B-8708-49D1-8D36-67D25A8DA00C");

        public static unsafe DataTransferManager GetForWindow(IntPtr handle)
        {
            using var interop = ActivationFactory.Get(RuntimeClassName, InteropInterfaceId);
            var result = IntPtr.Zero;
            var interfaceId = DataTransferManagerInterfaceId;
            var vtable = *(IntPtr**)interop.ThisPtr;
            var getForWindow =
                (delegate* unmanaged[Stdcall, MemberFunction]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtable[3];

            var hresult = getForWindow(interop.ThisPtr, handle, &interfaceId, &result);
            ExceptionHelpers.ThrowExceptionForHR(hresult);

            try
            {
                return MarshalInspectable<DataTransferManager>.FromAbi(result);
            }
            finally
            {
                MarshalInspectable<DataTransferManager>.DisposeAbi(result);
            }
        }

        public static unsafe void ShowShareUIForWindow(IntPtr handle)
        {
            using var interop = ActivationFactory.Get(RuntimeClassName, InteropInterfaceId);
            var vtable = *(IntPtr**)interop.ThisPtr;
            var showShareUIForWindow =
                (delegate* unmanaged[Stdcall, MemberFunction]<IntPtr, IntPtr, int>)vtable[4];

            var hresult = showShareUIForWindow(interop.ThisPtr, handle);
            ExceptionHelpers.ThrowExceptionForHR(hresult);
        }
    }
}
