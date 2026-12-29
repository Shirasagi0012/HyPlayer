using System;
using System.Globalization;
using Depository.Abstraction.Enums;
using Depository.Extensions;
using HyPlayer.Composition;
using HyPlayer.Playback.Abstractions.Interfaces;
using HyPlayer.Playback.Audio;
using HyPlayer.Platform.AppData;
using Android.App;
using Android.Content.PM;
using Android.Runtime;
using Avalonia.Android;

[assembly: UsesPermission(Android.Manifest.Permission.Internet)]

namespace HyPlayer.Mobile;

#if DEBUG
[Android.App.Application(NetworkSecurityConfig = "@xml/debug_network_security")]
#else
[Android.App.Application]
#endif
public sealed class AndroidApp(IntPtr handle, JniHandleOwnership transfer)
    : AvaloniaAndroidApplication<App>(handle, transfer)
{
    public override void OnCreate()
    {
        CultureInfo.CurrentCulture = CultureInfo.CurrentUICulture = CultureInfo.GetCultureInfo("zh-CN");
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
        base.OnCreate();
    }
}

[Activity(Label = "HyPlayer", MainLauncher = true, Exported = true,
    Theme = "@style/Theme.AppCompat.Light.NoActionBar",
    ScreenOrientation = ScreenOrientation.SensorLandscape,
    ConfigurationChanges = ConfigChanges.Orientation | ConfigChanges.ScreenSize | ConfigChanges.UiMode)]
public sealed class MainActivity : AvaloniaMainActivity
{
    protected override void AttachBaseContext(Android.Content.Context? context)
    {
        var config = new Android.Content.Res.Configuration { DensityDpi = 240 };
        base.AttachBaseContext(context!.CreateConfigurationContext(config));
    }
}
