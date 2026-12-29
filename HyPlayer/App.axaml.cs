using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.DependencyInjection;
using Depository.Extensions.DependencyInjection;
using HyPlayer.Application;
using HyPlayer.Application.Diagnostics;
using HyPlayer.Application.State;
using HyPlayer.Application.Threading;
using HyPlayer.Composition;
using HyPlayer.Domain;
using HyPlayer.Domain.Navigation;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.History.Services;
using HyPlayer.Features.ListenTogether;
using HyPlayer.Features.Lyrics.Effects;
using HyPlayer.Features.Lyrics.Services;
using HyPlayer.Features.Playback.DynamicCover;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Features.Settings.Services;
using HyPlayer.Platform.AppData;
using HyPlayer.Platform.Downloads;
using HyPlayer.Platform.Playback.LocalProvider;
using HyPlayer.Platform.Runtime;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Platform.Storage;
using HyPlayer.Platform.Storage.Cache;
using HyPlayer.Platform.Xaml;
using HyPlayer.Platform.SystemServices;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.Shell.Navigation.Services;
using HyPlayer.Shell.Playback;
using HyPlayer.UI.Playback.PlayBar;
using HyPlayer.UI.TeachingTips;
using Kawazu;
using Microsoft.Toolkit.Uwp.UI;

namespace HyPlayer;

/// <summary>
/// Provides application-wide composition and the Avalonia desktop lifetime.
/// </summary>
public sealed partial class App : Avalonia.Application
{
    private bool _playbackMemoryRestoreRequested;

    public App()
    {
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex && AppDepository.Root is not null)
                AppDepository.Resolve<IDiagnosticsStateService>().AddError(ex.ToString());
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            if (AppDepository.Root is not null)
                AppDepository.Resolve<IDiagnosticsStateService>().AddError(args.Exception.ToString());
            args.SetObserved();
        };

        InitializeServices();
        InitializeCommonServices();
        AppDepository.Resolve<IHistoryService>().InitializeHistoryTrack();
        _ = AppDepository.Resolve<ILyricRenderSettingsService>().InitializeAsync();
        _ = AppDepository.Resolve<IPlaybackMemoryService>().InitializeAsync();
        DownloadedTrackIndex.ScheduleScan(TimeSpan.FromSeconds(40));
        StorageMaintenance.ScheduleTrim(TimeSpan.FromSeconds(30));
        ApplyRequestedTheme();
        AppDepository.Resolve<IBackgroundTaskRunner>()
            .Forget(InitializeThingsAsync, "initialize app cache and converters");
    }

    internal static Action? DesktopStarted { get; set; }
    internal static Action? DesktopStopping { get; set; }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var mainPage = new MainPage();
            var mainWindow = new MainWindow
            {
                MainContent = mainPage
            };
            desktop.MainWindow = mainWindow;
            desktop.Exit += OnDesktopExit;

            AppDepository.Resolve<AppearanceCustomizer>().ApplyFont();
            AppDepository.Resolve<IMemoryGovernor>().Attach(mainWindow);
            ResourceSaver.Attach();
            DesktopStarted?.Invoke();

            mainWindow.Opened += (_, _) =>
                AppDepository.Resolve<IBackgroundTaskRunner>()
                    .Forget(HandleStartupAsync(mainPage, desktop.Args), "handle desktop startup");
        }

        else if (ApplicationLifetime is IActivityApplicationLifetime activity)
        {
            activity.MainViewFactory = () =>
            {
                var page = new MainPage();
                AvaloniaPlatformBridge.TrackActivityView(page);
                page.Loaded += (_, _) =>
                {
                    AppDepository.Resolve<IBackgroundTaskRunner>()
                        .Forget(HandleStartupAsync(page, null), "handle activity startup");
                };
                return page;
            };
        }

        base.OnFrameworkInitializationCompleted();
    }

    private void ApplyRequestedTheme()
    {
        var uiSettings = AppDepository.Resolve<UISettings>();
        RequestedThemeVariant = uiSettings.ThemeRequest switch
        {
            ThemeRequest.Light => ThemeVariant.Light,
            ThemeRequest.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
    }

    private static void InitializeServices()
    {
        AppDepository.Initialize();
        HyPlayerComposition.ConfigureServices(AppDepository.Root);
        Ioc.Default.ConfigureServices(new DepositoryServiceProvider(AppDepository.Root));
    }

    private static void InitializeCommonServices()
    {
        var settings = AppDepository.Resolve<ApiSettings>();
        var neteaseProvider = AppDepository.Resolve<NeteaseProvider.NeteaseProvider>();
        neteaseProvider.ImportAdditionalConfiguration(settings.ApiAdditionalParametersJson);
        neteaseProvider.ConfigureFakeCheckToken(settings.EnableCheckTokenApi);
        var globalTimer = AppDepository.Resolve<IGlobalTimerService>();
        var teachingTip = AppDepository.Resolve<ITeachingTipService>();
        var playBarAutoHide = AppDepository.Resolve<IPlayBarAutoHideService>();
        AppDepository.Resolve<IDesktopLyricService>();
        globalTimer.SecondTick += (_, _) =>
        {
            teachingTip.Roll();
            playBarAutoHide.Tick();
        };
    }

    private static async Task InitializeThingsAsync()
    {
        AppDepository.Resolve<IBackgroundTaskRunner>().Forget(
            AppDepository.Resolve<IDynamicCoverService>().ClearCacheAsync(),
            "clear dynamic cover cache");
        try
        {
            await SimpleCacher.InitializeAsync();
            await ImageCache.Instance.InitializeAsync(
                AppData.Current.GetRootPath(AppDataArea.Cache),
                "ImageCache");
            var romajiPath = AppData.Current.GetPath(AppDataArea.Local, "Romaji");
            if (Directory.Exists(romajiPath))
                AppDepository.Resolve<IKawazuStateService>().Converter = new KawazuConverter(romajiPath);
        }
        catch
        {
            // Cache and optional converter initialization remains best-effort.
        }

        AppDepository.Resolve<IListenTogetherService>();
        if (AppDepository.Resolve<PlaybackSurfaceStore>().IsExpanded)
            AppDepository.Resolve<IBackgroundTaskRunner>().Forget(
                AppDepository.Resolve<IUIThreadDispatcher>().TryRunAsync(() =>
                {
                    AppDepository.Resolve<IPlaybackSurfaceCoordinator>().RestoreExpandedSurface();
                }),
                "navigate expanded player during app initialization");
    }

    private async Task HandleStartupAsync(MainPage mainPage, string[]? args)
    {
        var filePaths = args?
            .Select(TryResolveActivationFilePath)
            .Where(path => path is not null)
            .Cast<string>()
            .ToArray() ?? [];

        if (filePaths.Length > 0)
        {
            await OpenLocalFilesAsync(filePaths);
            return;
        }

        var shortcut = args?.FirstOrDefault(argument => argument is
            "search" or "account" or "likedsongs" or "local");
        if (shortcut is not null)
            mainPage.HandleActivationParameter(shortcut);
        else if (TryResolveProtocolRoute(args) is { } protocolRoute)
            await AppDepository.Resolve<IAppNavigator>().NavigateAsync(protocolRoute);

        if (!_playbackMemoryRestoreRequested)
        {
            _playbackMemoryRestoreRequested = true;
            await AppDepository.Resolve<IPlaybackMemoryService>().RestoreAsync();
        }
    }

    private static async Task OpenLocalFilesAsync(string[] filePaths)
    {
        if (!AppDepository.Resolve<PlaybackRestriction>().Allows(PlaybackRequest.PlayLocal))
            return;

        var playCore = AppDepository.Resolve<PlayCoreBase>();
        var localFileImport = AppDepository.Resolve<ILocalFileImportService>();
        var history = AppDepository.Resolve<IHistoryService>();
        var playbackMemory = AppDepository.Resolve<IPlaybackMemoryService>();
        var control = AppDepository.Resolve<IPlaybackControlService>();

        playCore.PlaySourceId = "local";
        await history.ClearCurrentPlayingListHistoryAsync();
        await playbackMemory.ClearAsync();
        await control.InitializeAsync();
        await control.StopAsync();
        await control.ClearQueueAsync();

        LocalSong? firstOpened = null;
        foreach (var filePath in filePaths)
        {
            var item = await localFileImport.LoadFileAsync(filePath);
            await playCore.InsertSongAsync(item);
            firstOpened ??= item;
        }

        playCore.PlaySourceId = "local";
        if (firstOpened is not null)
        {
            await playCore.MovePointerToAsync(firstOpened);
            if (playCore.CurrentSong is { } song)
            {
                await control.LoadAndPlayAsync(song, removeCurrentSongs: false);
                AppDepository.Resolve<IPlaybackSurfaceCoordinator>().Expand();
            }
        }
    }

    private static AppRoute? TryResolveProtocolRoute(string[]? args)
    {
        if (args is null) return null;
        foreach (var argument in args)
        {
            if (string.IsNullOrWhiteSpace(argument) ||
                !Uri.TryCreate(argument, UriKind.Absolute, out var uri) ||
                !string.Equals(uri.Scheme, "hyplayer", StringComparison.OrdinalIgnoreCase))
                continue;

            var token = string.IsNullOrEmpty(uri.Host)
                ? uri.AbsolutePath.Trim('/')
                : uri.Host.Trim('/');
            if (AppRoute.TryParseExternalResource(token, out var route))
                return route;
        }

        return null;
    }

    private static string? TryResolveActivationFilePath(string argument)
    {
        if (string.IsNullOrWhiteSpace(argument) || argument is
            "search" or "account" or "likedsongs" or "local")
            return null;

        try
        {
            var path = Uri.TryCreate(argument, UriKind.Absolute, out var uri) && uri.IsFile
                ? uri.LocalPath
                : Path.GetFullPath(argument);
            return File.Exists(path) ? path : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or UriFormatException)
        {
            return null;
        }
    }

    private void OnDesktopExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        try
        {
            DesktopStopping?.Invoke();
            Task.WhenAll(
                    AppDepository.Resolve<IPlaybackMemoryService>().SaveNowAsync(),
                    AppDepository.Resolve<IMemoryGovernor>().PauseAsync(),
                    DownloadedTrackIndex.StopAsync(),
                    StorageMaintenance.StopAsync(),
                    ResourceSaver.StopAsync())
                .Wait(TimeSpan.FromSeconds(3));
        }
        catch (Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"Application exit cleanup failed: {ex}");
        }
    }
}
