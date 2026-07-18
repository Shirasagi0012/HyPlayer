using HyPlayer.Services.Abstractions;
using System;
using System.Threading;

namespace HyPlayer.Services.AppData;

public static class AppData
{
    private static IAppDataService? current;

    public static IAppDataService Current => Volatile.Read(ref current)
        ?? throw new InvalidOperationException("Application data has not been initialized.");

    public static void Initialize(IAppDataService service)
    {
        ArgumentNullException.ThrowIfNull(service);

        if (Interlocked.CompareExchange(ref current, service, null) is not null)
            throw new InvalidOperationException("Application data has already been initialized.");
    }
}
