using System;
using HyPlayer.Services.Abstractions;
using Windows.System.Display;

namespace HyPlayer.Services.Platforms.Windows;

public sealed class WindowsDisplayKeepAwakeService : IDisplayKeepAwakeService, IDisposable
{
    private readonly DisplayRequest displayRequest = new();
    private bool disposed;

    public bool IsSupported => true;

    public bool IsActive { get; private set; }

    public bool TrySetActive(bool active)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (active == IsActive)
            return true;

        if (active)
            displayRequest.RequestActive();
        else
            displayRequest.RequestRelease();

        IsActive = active;
        return true;
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        if (IsActive)
        {
            displayRequest.RequestRelease();
            IsActive = false;
        }
    }
}
