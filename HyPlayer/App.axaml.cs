using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using HyPlayer.Classes;
using HyPlayer.NeteaseApi;
using HyPlayer.Services;
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.AppData;
using HyPlayer.Services.Messages;
using HyPlayer.Services.Playback;
using HyPlayer.Services.Playback.MediaProviders;
using HyPlayer.Services.Playback.Messages;
using HyPlayer.Services.Playback.Strategies;
using HyPlayer.Services.Playback.Transitions;
using HyPlayer.Services.Platforms;
using HyPlayer.ViewModels;
using Kawazu;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Toolkit.Uwp.UI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading.Tasks;

namespace HyPlayer;

/// <summary>
/// Provides application-wide composition and the Avalonia desktop lifetime.
/// </summary>
public sealed partial class App : Application
{
    private static readonly object MessagingAnchor = new();

    public App()
    {
        InitializeServices();
        InitializeCommonServices();
        HistoryManagement.InitializeHistoryTrack();
        ApplyRequestedTheme();
        Ioc.Default.GetRequiredService<IBackgroundTaskRunner>()
            .Forget(InitializeThings, "initialize app cache and converters");
    }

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
            mainWindow.Opened += (_, _) => Ioc.Default.GetRequiredService<IBackgroundTaskRunner>()
                .Forget(
                    HandleStartupArgumentsAsync(mainPage, desktop.Args),
                    "handle desktop startup arguments");
        }

        base.OnFrameworkInitializationCompleted();
    }

    private static async Task HandleStartupArgumentsAsync(MainPage mainPage, string[]? args)
    {
        var shortcut = args?.FirstOrDefault(argument => argument is
            "search" or "account" or "likedsongs" or "local");
        if (shortcut is not null)
            mainPage.HandleActivationParameter(shortcut);

        var filePaths = args?
            .Select(TryResolveActivationFilePath)
            .Where(path => path is not null)
            .Cast<string>()
            .ToArray() ?? [];
        if (filePaths.Length == 0)
            return;

        var importer = Ioc.Default.GetRequiredService<ILocalFileImportService>();
        var notification = Ioc.Default.GetRequiredService<INotificationService>();
        var items = new List<HyPlayItem>(filePaths.Length);
        foreach (var filePath in filePaths)
        {
            try
            {
                items.Add(await importer.LoadLocalFileAsync(filePath));
            }
            catch (Exception ex)
            {
                notification.ShowMessage($"加载文件 {Path.GetFileName(filePath)} 失败", ex.Message);
            }
        }

        if (items.Count == 0)
            return;

        var playlist = Ioc.Default.GetRequiredService<IPlaylistService>();
        playlist.Clear();
        playlist.PlaySourceId = "local";
        playlist.AppendItems(items);
        playlist.NotifyAppendDone();
        Ioc.Default.GetRequiredService<IUIStateService>().IsExpanded = true;
        await playlist.MoveToAsync(items[0]);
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

    private static void InitializeServices()
    {
        var serviceCollection = new ServiceCollection();
        InitializeServices(serviceCollection);
        Ioc.Default.ConfigureServices(serviceCollection.BuildServiceProvider());
    }

    private static void InitializeCommonServices()
    {
        var setting = Ioc.Default.GetRequiredService<Setting>();
        var api = Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
        api.Option.AdditionalParameters = setting.ApiAdditionalParameters;
        api.Option.FakeCheckToken = setting.EnableCheckTokenApi;

        var uiState = Ioc.Default.GetRequiredService<IUIStateService>();
        uiState.GlobalSecondTimer.Elapsed += (_, _) => WeakReferenceMessenger.Default.Send(new GlobalSecondTimerMessage());
        WeakReferenceMessenger.Default.Register<GlobalSecondTimerMessage>(MessagingAnchor, (_, _) =>
        {
            uiState.RollTeachingTip();
            uiState.ChangePlaybarVisibility();
        });
    }

    private static void InitializeServices(ServiceCollection serviceCollection)
    {
        serviceCollection.AddSingleton(AppData.Current);
        var setting = new Setting();
        var handler = NeteaseCloudMusicApiHandler.HttpClientHandler;
        handler.UseProxy = setting.EnableProxy;
        var client = new HttpClient(handler);
        serviceCollection.AddSingleton(client);
        serviceCollection.AddSingleton(new NeteaseCloudMusicApiHandler(client));
        serviceCollection.AddSingleton(setting);
        PlatformServiceRegistration.AddPlatformServices(serviceCollection);

        // ── 播放核心：状态中心 ──
        serviceCollection.AddSingleton<PlaybackStateService>();

        // ── 播放核心：媒体源 Provider 链（注册顺序 = 优先级）──
        serviceCollection.AddSingleton<IMediaSourceProvider, NcmFileProvider>();
        serviceCollection.AddSingleton<IMediaSourceProvider, LocalFileProvider>();
        serviceCollection.AddSingleton<IMediaSourceProvider, CachedNeteaseProvider>();
        serviceCollection.AddSingleton<IMediaSourceProvider, NeteaseStreamingProvider>();
        serviceCollection.AddSingleton<IMediaSourceService, MediaSourceService>();

        // ── 播放核心：播放策略 ──
        serviceCollection.AddSingleton<IPlayStrategy, SequentialStrategy>();
        serviceCollection.AddSingleton<IPlayStrategy, SingleRepeatStrategy>();
        serviceCollection.AddSingleton<IPlayStrategy, ShuffleNoRepeatStrategy>();

        // ── 播放核心：曲目过渡策略 ──
        serviceCollection.AddSingleton<ITrackTransition, DirectTransition>();

        // ── 播放核心：服务 ──
        serviceCollection.AddSingleton<IBackgroundTaskRunner, BackgroundTaskRunner>();
        serviceCollection.AddSingleton<ILocalFileImportService, LocalFileImportService>();
        serviceCollection.AddSingleton<INeteaseQueueSourceService, NeteaseQueueSourceService>();
        serviceCollection.AddSingleton<IPlaybackControlService, PlaybackControlService>();
        serviceCollection.AddSingleton<IPlaylistService, PlaylistService>();
        serviceCollection.AddSingleton<ILyricService, LyricService>();
        serviceCollection.AddSingleton<IPlaybackNotificationService, PlaybackNotificationService>();
        // ── 应用核心：认证 / 导航 / 通知 / UI 状态 ──
        serviceCollection.AddSingleton<IAuthService, AuthService>();
        serviceCollection.AddSingleton<INavigationService, NavigationService>();
        serviceCollection.AddSingleton<INotificationService, NotificationService>();
        serviceCollection.AddSingleton<NotificationDispatcher>();
        serviceCollection.AddSingleton<IUIStateService, UIStateService>();
        serviceCollection.AddSingleton<INotificationHandler<PlaybarVisibilityChangedNotification>, PlaybarVisibilityChangedHandler>();
        serviceCollection.AddSingleton<INotificationHandler<EnterForegroundFromBackgroundNotification>, EnterForegroundHandler>();

        // ── ViewModels ──
        serviceCollection.AddTransient<HomeViewModel>();
        serviceCollection.AddTransient<MeViewModel>();
        serviceCollection.AddTransient<ExpandedPlayerViewModel>();
        serviceCollection.AddTransient<ArtistPageViewModel>();
        serviceCollection.AddTransient<SongListViewModel>();
        serviceCollection.AddTransient<FavoriteViewModel>();
        serviceCollection.AddTransient<AlbumPageViewModel>();
        serviceCollection.AddTransient<PlayBarViewModel>();
        serviceCollection.AddTransient<GroupedSongsListViewModel>();
    }

    private void ApplyRequestedTheme()
    {
        RequestedThemeVariant = Ioc.Default.GetRequiredService<Setting>().themeRequest switch
        {
            ThemeRequest.Light => ThemeVariant.Light,
            ThemeRequest.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default
        };
    }

    private static async Task InitializeThings()
    {
        try
        {
            await SimpleCacher.InitializeAsync();
            await ImageCache.Instance.InitializeAsync(
                AppData.Current.GetRootPath(AppDataArea.Cache),
                "ImageCache");
            var romajiPath = AppData.Current.GetPath(AppDataArea.Local, "Romaji");
            if (Directory.Exists(romajiPath))
                Ioc.Default.GetRequiredService<IUIStateService>().KawazuConv = new KawazuConverter(romajiPath);
        }
        catch
        {
            // Existing cache initialization behavior intentionally remains best-effort.
        }

        // PORT-TODO(Stage 1): Restore the prior expanded-player navigation after
        // MainPage and ExpandedPlayer are migrated to Avalonia.
    }

    private void OnDesktopExit(object? sender, ControlledApplicationLifetimeExitEventArgs e)
    {
        Ioc.Default.GetRequiredService<IBackgroundTaskRunner>()
            .Forget(SavePlaybackHistoryAsync, "save playback history during desktop exit");
    }

    private static async Task SavePlaybackHistoryAsync()
    {
        var playlist = Ioc.Default.GetRequiredService<IPlaylistService>();
        var neteaseItems = playlist.Items.Where(t => t.ItemType == HyPlayItemType.Netease).ToList();
        var currentItem = playlist.NowPlayingItem;
        var currentIndex = currentItem?.ItemType == HyPlayItemType.Netease
            ? neteaseItems.IndexOf(currentItem)
            : -1;
        await HistoryManagement.SetcurPlayingListHistory([.. neteaseItems.Select(t => t.Id)], currentIndex);
    }

    // PORT-TODO(Stage 2): Restore Windows toast and jump-list activation through the
    // unpackaged Avalonia desktop host when Windows validation resumes.
}
