using System;
using System.Globalization;
using Avalonia;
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
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var builder = AppBuilder.Configure<App>()
            .WithDeveloperTools()
            .UsePlatformDetect();

#if HYPLAYER_LINUX
        // Prefer Wayland when a usable compositor is available and fall back to X11 otherwise.
        builder = builder.UseWaylandWithFallback();
#endif

        return builder;
    }
}
