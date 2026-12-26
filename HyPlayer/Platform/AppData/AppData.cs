using System;
using System.Threading;

namespace HyPlayer.Platform.AppData;

public static class AppData
{
    private static IAppDataService? current;

    public static IAppDataService Current
    {
        get
        {
            var existing = Volatile.Read(ref current);
            if (existing is not null)
                return existing;

            var created = FileSystemAppDataService.CreateDefault("HyPlayer");
            return Interlocked.CompareExchange(ref current, created, null) ?? created;
        }
    }

    public static void Initialize(IAppDataService service)
    {
        ArgumentNullException.ThrowIfNull(service);

        if (Interlocked.CompareExchange(ref current, service, null) is not null)
            throw new InvalidOperationException("Application data has already been initialized.");
    }
}
