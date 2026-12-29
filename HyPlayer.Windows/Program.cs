using System;
using System.Globalization;
using Avalonia;
using Depository.Abstraction.Enums;
using Depository.Extensions;
using HyPlayer.Composition;
using HyPlayer.Features.Playback.Transitions;
using HyPlayer.LyricRenderer.Skia;
using HyPlayer.Playback.Abstractions.Interfaces;
using HyPlayer.Platform.AppData;
using HyPlayer.Platform.SystemServices;
using HyPlayer.WinDesktop.Playback;
using HyPlayer.WinDesktop.SystemServices;
using ChopinAudioGraphPlayer = HyPlayer.UWP.Chopin.Abstractions.Models.AudioGraphPlayer;

namespace HyPlayer;

internal static class Program
{
    [STAThread]
    public static void Main(string[] args)
    {
        CultureInfo.CurrentCulture = new CultureInfo("zh-CN");
        CultureInfo.CurrentUICulture = new CultureInfo("zh-CN");

        // Use uniform cross-platform JSON settings & filesystem storage (virtualized per-package under MSIX).
        AppData.Initialize(FileSystemAppDataService.CreateDefault("HyPlayer"));

        HyPlayerComposition.RegisterAudioEngine = depository =>
        {
            depository.AddSingleton<ChopinAudioGraphPlayer>();
            depository.AddSingleton<ChopinAudioPlayer>();
            depository.Add(
                typeof(IPlayer),
                typeof(ChopinAudioPlayer),
                DependencyLifetime.Singleton,
                implementationFactory: dep => dep.Resolve<ChopinAudioPlayer>());
            depository.Add(
                typeof(IExclusiveAudioPlayer),
                typeof(ChopinAudioPlayer),
                DependencyLifetime.Singleton,
                implementationFactory: dep => dep.Resolve<ChopinAudioPlayer>());
        };

        HyPlayerComposition.RegisterAutoMixTransition = depository =>
        {
            depository.AddSingleton<ITrackTransition, WindowsAutoMixTransition>();
        };

        HyPlayerComposition.RegisterSystemServices = registrar =>
        {
            registrar.AddSingleton<ISystemMediaSessionService, WindowsSmtcMediaSessionService>();
            registrar.AddSingleton<ISystemNotificationService, WindowsToastNotificationService>();
            registrar.AddSingleton<IDisplayKeepAwakeService, WindowsDisplayKeepAwakeService>();
            registrar.AddSingleton<IAudioDeviceProvider, WindowsAudioDeviceProvider>();
            registrar.AddSingleton<IDolbyDecodeTester, WindowsDolbyDecodeTester>();
            registrar.AddSingleton<IPowerMonitorService, WindowsPowerMonitorService>();
            registrar.AddSingleton<IDesktopLyricService, WindowsToastLyricService>();
            registrar.AddSingleton<IStoreUpdateProvider, WindowsStoreUpdateProvider>();
            registrar.AddSingleton<IPlatformAudioDecoder, WindowsMediaTranscoderDecoder>();
        };

        HdrPlatformBridge.Register(new AvaloniaHdrPlatformBridge());
        BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public static AppBuilder BuildAvaloniaApp()
    {
        var win32Options = new Win32PlatformOptions
        {
            UseCompositionSwapChain = true,
        };

        // Opt in to 16-bit float scRGB extended-range surfaces on Windows DWM (falls back safely on SDR displays).
        // Set HYPLAYER_HDR_SURFACE=0 to force standard 8-bit sRGB presentation.
        if (!string.Equals(Environment.GetEnvironmentVariable("HYPLAYER_HDR_SURFACE"), "0", StringComparison.Ordinal))
            win32Options.ColorMode = Win32ColorMode.ExtendedLinear;

        return AppBuilder.Configure<App>()
            .WithDeveloperTools()
            .With(win32Options)
            .UsePlatformDetect();
    }
}
