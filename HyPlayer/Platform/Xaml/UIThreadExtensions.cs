using System;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Threading;

namespace HyPlayer.Platform.Xaml;

/// <summary>
///     Helpers for dispatching work to the Avalonia UI thread.
/// </summary>
public static class UIThreadExtensions
{
    public static Task RunOnUIThreadAsync(this AvaloniaObject owner, Action action)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return RunOnUIThreadAsync(action);
    }

    public static Task RunOnUIThreadAsync(this AvaloniaObject owner, Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(owner);
        return RunOnUIThreadAsync(action);
    }

    public static Task RunOnUIThreadAsync(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (Dispatcher.UIThread.CheckAccess())
        {
            try
            {
                action();
                return Task.CompletedTask;
            }
            catch (Exception ex)
            {
                return Task.FromException(ex);
            }
        }

        return Dispatcher.UIThread.InvokeAsync(action).GetTask();
    }

    public static Task RunOnUIThreadAsync(Func<Task> action)
    {
        ArgumentNullException.ThrowIfNull(action);
        if (Dispatcher.UIThread.CheckAccess())
        {
            try
            {
                return action() ?? Task.FromException(
                    new InvalidOperationException("The UI action returned a null task."));
            }
            catch (Exception ex)
            {
                return Task.FromException(ex);
            }
        }

        return Dispatcher.UIThread.InvokeAsync(action);
    }
}
