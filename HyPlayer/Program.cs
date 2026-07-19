using Avalonia;
using HyPlayer.Services.AppData;
using System;
using System.Globalization;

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

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .WithDeveloperTools()
        .UsePlatformDetect();
}
