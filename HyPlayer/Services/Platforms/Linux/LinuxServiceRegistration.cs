#if HYPLAYER_LINUX
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.Platforms.Linux;
using Microsoft.Extensions.DependencyInjection;

namespace HyPlayer.Services.Platforms;

internal static partial class PlatformServiceRegistration
{
    static partial void AddPlatformOverrides(IServiceCollection services)
    {
        services.AddSingleton<ISystemMediaSessionService, LinuxMprisMediaSessionService>();
        services.AddSingleton<ISystemNotificationService, LinuxSystemNotificationService>();
    }
}
#endif
