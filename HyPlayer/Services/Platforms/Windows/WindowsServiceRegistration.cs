using HyPlayer.Services.Abstractions;
using HyPlayer.Services.Platforms.Windows;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using Microsoft.Extensions.DependencyInjection;

namespace HyPlayer.Services.Platforms;

internal static partial class PlatformServiceRegistration
{
    static partial void AddPlatformOverrides(IServiceCollection services)
    {
        services.AddSingleton<AudioGraphPlayer>();
        services.AddSingleton<IPlayer>(sp => sp.GetRequiredService<AudioGraphPlayer>());
        services.AddSingleton<IDisplayKeepAwakeService, WindowsDisplayKeepAwakeService>();
        services.AddSingleton<IStoreUpdateService, WindowsStoreUpdateService>();
        services.AddSingleton<IShareService, WindowsShareService>();
        services.AddSingleton<ISystemMediaSessionService, WindowsSystemMediaSessionService>();
    }
}
