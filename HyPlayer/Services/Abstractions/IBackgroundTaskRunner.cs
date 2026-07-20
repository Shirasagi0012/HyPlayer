using System;
using System.Threading.Tasks;

namespace HyPlayer.Services.Abstractions;

/// <summary>
/// Runs fire-and-forget tasks through a single observable error boundary.
/// </summary>
public interface IBackgroundTaskRunner
{
    /// <summary>
    /// Runs a task without awaiting it at the call site and logs unexpected failures.
    /// </summary>
    void Forget(Task task, string operationName);

    /// <summary>
    /// Runs a task factory without awaiting it at the call site and logs unexpected failures.
    /// </summary>
    void Forget(Func<Task> taskFactory, string operationName);
}
