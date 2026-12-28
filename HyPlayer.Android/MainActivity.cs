using System;
using System.Globalization;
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
