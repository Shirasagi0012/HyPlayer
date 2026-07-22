using HyPlayer.Playback.BassEngine;
using HyPlayer.Services.Abstractions;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace HyPlayer.Services.Platforms;

internal static partial class PlatformServiceRegistration
{
    public static void AddPlatformServices(IServiceCollection services)
    {
        services.AddSingleton<BassPlayer>();
        services.AddSingleton<IPlayer>(sp => sp.GetRequiredService<BassPlayer>());
        services.AddSingleton<IDisplayKeepAwakeService, UnsupportedDisplayKeepAwakeService>();
        services.AddSingleton<IStoreUpdateService, UnsupportedStoreUpdateService>();
        services.AddSingleton<IShareService, UnsupportedShareService>();
        services.AddSingleton<ISystemMediaSessionService, UnsupportedSystemMediaSessionService>();
        services.AddSingleton<ISystemNotificationService, UnsupportedSystemNotificationService>();

        AddPlatformOverrides(services);
    }

    static partial void AddPlatformOverrides(IServiceCollection services);
}
