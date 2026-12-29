using Depository.Abstraction.Enums;
using Depository.Extensions;
using HyPlayer.Application;
using HyPlayer.Composition;
using HyPlayer.Playback.Abstractions.Interfaces;
using HyPlayer.Playback.Audio;
using HyPlayer.Platform.SystemServices;
using HyPlayer.Platform.SystemServices.Linux;
using HyPlayer.Platform.SystemServices.Linux.DesktopWidget;
using System;
using System.Globalization;
using Avalonia;
using HyPlayer.LyricRenderer.Skia;
using HyPlayer.Platform.AppData;

namespace HyPlayer;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        CultureInfo.CurrentCulture = new CultureInfo("zh-CN");
        CultureInfo.CurrentUICulture = new CultureInfo("zh-CN");

        AppData.Initialize(FileSystemAppDataService.CreateDefault("HyPlayer"));
        HyPlayerComposition.RegisterAudioEngine = depository =>
        {
            depository.AddSingleton<MiniaudioPlayer>();
            depository.Add(
                typeof(IPlayer),
                typeof(MiniaudioPlayer),
                DependencyLifetime.Singleton,
                implementationFactory: dep => dep.Resolve<MiniaudioPlayer>());
        };
        HyPlayerComposition.RegisterSystemServices = depository =>
        {
            depository.AddSingleton<ISystemMediaSessionService, LinuxMprisMediaSessionService>();
            depository.AddSingleton<ISystemNotificationService, LinuxSystemNotificationService>();
            depository.AddSingleton<LinuxDesktopWidgetService>();
        };
        App.DesktopStarted = () => AppDepository.Resolve<LinuxDesktopWidgetService>().Start();
        App.DesktopStopping = () => AppDepository.Resolve<LinuxDesktopWidgetService>().Dispose();
        HdrPlatformBridge.Register(new AvaloniaHdrPlatformBridge());
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .WithDeveloperTools()
            // A 3000px cover with mipmaps alone exceeds Avalonia's 28 MiB cache.
            // Let Skia budget the cache so animated frames can reuse the cover and layers.
            .With(new SkiaOptions { MaxGpuResourceSizeBytes = null })
            .UsePlatformDetect();

        // Prefer client-mapped HDR presentation on Wayland (falls back to SDR when unavailable).
        // Set HYPLAYER_HDR_SURFACE=0 to force standard 8-bit SDR presentation.
        if (!string.Equals(Environment.GetEnvironmentVariable("HYPLAYER_HDR_SURFACE"), "0", StringComparison.Ordinal))
        {
            builder = builder.With(new WaylandPlatformOptions
            {
                ColorPresentationPreferences =
                [
                    WaylandColorPresentationMode.LinearRelative,
                    WaylandColorPresentationMode.PqRelative,
                    WaylandColorPresentationMode.Sdr
                ]
            });
        }

        // Prefer Wayland when a usable compositor is available and fall back to X11 otherwise.
        builder = builder.UseWaylandWithFallback();

        return builder;
    }
}
