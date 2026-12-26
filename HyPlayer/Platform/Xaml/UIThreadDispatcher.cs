using System;
using System.Diagnostics;
using System.Threading.Tasks;
using Avalonia.Threading;
using HyPlayer.Application.State;
using HyPlayer.Application.Threading;

namespace HyPlayer.Platform.Xaml;

/// <inheritdoc />
public sealed class UIThreadDispatcher : IUIThreadDispatcher
{
    private readonly IAppLifecycleStateService _lifecycle;

    public UIThreadDispatcher(IAppLifecycleStateService lifecycle)
    {
        _lifecycle = lifecycle;
    }

    public async Task<bool> TryRunAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_lifecycle.IsInBackground) return false;

        try
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                action();
                return true;
            }

            await Dispatcher.UIThread.InvokeAsync(action);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"UI dispatch failed: {ex.Message}");
            return false;
        }
    }

    public async Task<bool> TryRunAsync(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (_lifecycle.IsInBackground) return false;

        try
        {
            if (Dispatcher.UIThread.CheckAccess())
            {
                await action();
                return true;
            }

            await Dispatcher.UIThread.InvokeAsync(action);
            return true;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"UI dispatch failed: {ex.Message}");
            return false;
        }
    }
}
