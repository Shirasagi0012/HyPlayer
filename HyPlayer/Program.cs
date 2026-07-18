using Avalonia;
using HyPlayer.Services.AppData;
using System;

namespace HyPlayer;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        AppData.Initialize(FileSystemAppDataService.CreateDefault("HyPlayer"));
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect();
}
