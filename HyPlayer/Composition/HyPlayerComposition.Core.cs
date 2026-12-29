using System.Net.Http;
using Depository.Abstraction.Enums;
using Depository.Abstraction.Interfaces;
using Depository.Abstraction.Interfaces.NotificationHub;
using Depository.Extensions;
using HyPlayer.Application.Diagnostics;
using HyPlayer.Application.Notifications;
using HyPlayer.Application.Sharing;
using HyPlayer.Application.State;
using HyPlayer.Application.Threading;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Account.Services;
using HyPlayer.Features.Downloads.Services;
using HyPlayer.Features.History.Services;
using HyPlayer.Features.ListenTogether;
using HyPlayer.Features.Lyrics.Services;
using HyPlayer.Features.Lyrics.Services.ThirdParty;
using HyPlayer.Features.Playback.Analysis;
using HyPlayer.Features.Playback.Analysis.Models;
using HyPlayer.Features.Playback.DynamicCover;
using HyPlayer.Features.Playback.Models;
using HyPlayer.Features.Playback.QueueProviders;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Features.Playback.Transitions;
using HyPlayer.Features.Radio.Services;
using HyPlayer.Features.Settings.Services;
using HyPlayer.Platform.Network;
using HyPlayer.Platform.Playback;
using HyPlayer.Platform.Playback.AudioServices;
using HyPlayer.Platform.Playback.LocalProvider;
using HyPlayer.Platform.Playback.MediaSources;
using HyPlayer.Platform.Runtime;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Platform.Storage;
using HyPlayer.Platform.SystemServices;
using HyPlayer.Platform.Xaml;
using HyPlayer.PlayCore;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.PlayCore.Abstraction.Interfaces.AudioServices;
using HyPlayer.PlayCore.Abstraction.Interfaces.Playback;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models.Notifications;
using HyPlayer.PlayCore.PlayListControllers;
using HyPlayer.Playback.Abstractions.Interfaces;
using HyPlayer.Shell.Playback;

namespace HyPlayer.Composition;

internal sealed class PlatformServiceRegistrar(IDepository depository)
{
    private readonly System.Collections.Generic.HashSet<System.Type> _registered = [];

    public IDepository Depository => depository;

    public void AddSingleton<TService, TImpl>()
        where TService : class
        where TImpl : class, TService
    {
        depository.AddSingleton<TService, TImpl>();
        _registered.Add(typeof(TService));
    }

    public void AddSingleton<TImpl>()
        where TImpl : class
    {
        depository.AddSingleton<TImpl>();
        _registered.Add(typeof(TImpl));
    }

    public void AddSingleton<TService>(TService instance)
        where TService : class
    {
        depository.AddSingleton<TService>(instance);
        _registered.Add(typeof(TService));
    }

    public void Add(
        System.Type serviceType,
        System.Type implementationType,
        DependencyLifetime lifetime,
        System.Func<IDepository, object> implementationFactory)
    {
        depository.Add(serviceType, implementationType, lifetime, implementationFactory: implementationFactory);
        _registered.Add(serviceType);
    }

    internal void RegisterFallback<TService, TImpl>()
        where TService : class
        where TImpl : class, TService
    {
        if (!_registered.Contains(typeof(TService)))
            depository.AddSingleton<TService, TImpl>();
    }
}

internal static partial class HyPlayerComposition
{
    internal static System.Action<IDepository>? RegisterAudioEngine { get; set; }
    internal static System.Action<IDepository>? RegisterAutoMixTransition { get; set; }
    internal static System.Action<PlatformServiceRegistrar>? RegisterSystemServices { get; set; }

    public static void ConfigureCoreServices(IDepository depository)
    {
        var playbackSettings = new PlaybackSettings();
        var uiSettings = new UISettings();
        var apiSettings = new ApiSettings();
        var lyricSettings = new LyricSettings();
        var downloadSettings = new DownloadSettings();
        var localLibrarySettings = new LocalLibrarySettings(downloadSettings);
        var autoMixSettings = new AutoMixSettings();
        // Keep the split settings facade registered while settings UI finishes migrating.
        var legacySettings = new Setting();

        depository.AddSingleton<PlaybackSettings>(playbackSettings);
        depository.AddSingleton<UISettings>(uiSettings);
        depository.AddSingleton<ApiSettings>(apiSettings);
        depository.AddSingleton<LyricSettings>(lyricSettings);
        depository.AddSingleton<DownloadSettings>(downloadSettings);
        depository.AddSingleton<LocalLibrarySettings>(localLibrarySettings);
        depository.AddSingleton<AutoMixSettings>(autoMixSettings);
        depository.AddSingleton<Setting>(legacySettings);

        var neteaseProvider = new NeteaseProvider.NeteaseProvider();
        neteaseProvider.ConfigureHttpClient(apiSettings.EnableProxy);
        var client = new HttpClient(
            new NetworkWatchHandler(
                NeteaseApi.NeteaseCloudMusicApiHandler.HttpClientHandler,
                ResourceSaver.ReportRequest));
        neteaseProvider.Handler.HttpClient = client;
        PodcastListApi.Register(neteaseProvider.Handler.Option);

        ConfigureProviders(depository, neteaseProvider, client);
        ConfigurePlayCore(depository);
        ConfigurePlaybackServices(depository);
        ConfigureCoreApplicationServices(depository);
    }

    private static void ConfigureProviders(
        IDepository depository,
        NeteaseProvider.NeteaseProvider neteaseProvider,
        HttpClient client)
    {
        depository.AddSingleton<HttpClient>(client);
        depository.AddSingleton<NeteaseProvider.NeteaseProvider>(neteaseProvider);
        depository.AddSingleton<ProviderBase>(neteaseProvider);
        depository.AddSingleton<IContainerManagementProvidable>(neteaseProvider);
        depository.AddSingleton<IAuthenticationProvidable>(neteaseProvider);
        depository.AddSingleton<ISearchSuggestionProvidable>(neteaseProvider);
        depository.AddSingleton<ICommentProvidable>(neteaseProvider);
        depository.AddSingleton<IProvidableItemCommentProvidable>(neteaseProvider);
        depository.AddSingleton<IProvableItemLikable>(neteaseProvider);
        depository.AddSingleton<ILyricProvidable>(neteaseProvider);
        depository.AddSingleton<IMusicResourceProvidable>(neteaseProvider);
        depository.AddSingleton<IProvidableItemProvidable>(neteaseProvider);
        depository.AddSingleton<IProvidableItemRangeProvidable>(neteaseProvider);
        depository.AddSingleton<ISearchableProvider>(neteaseProvider);
        depository.AddSingleton<IContainerPageProvidable>(neteaseProvider);
        depository.AddSingleton<IProviderKnownTypeIds>(neteaseProvider);
        depository.AddSingleton<IPersonalRadioProvidable>(neteaseProvider);
        depository.AddSingleton<IProvidableItemDynamicMetadataProvidable>(neteaseProvider);
        depository.AddSingleton<IProviderNetworkConfigurationProvidable>(neteaseProvider);
        depository.AddSingleton<IContainerItemManagementProvidable>(neteaseProvider);
        depository.AddSingleton<IProviderAdditionalConfigurationProvidable>(neteaseProvider);
        depository.AddSingleton<IProviderSearchCategoryTypeIds>(neteaseProvider);
        depository.AddSingleton<IUserLibraryTypeIds>(neteaseProvider);
        depository.AddSingleton<IUserLibraryProvidable>(neteaseProvider);
        depository.AddSingleton<IUserLibraryNavigationProvidable>(neteaseProvider);
        depository.AddSingleton<IProviderSpecialContainerTypeIds>(neteaseProvider);
        depository.AddSingleton<IResourceQualityTagProvidable>(neteaseProvider);
        depository.AddSingleton<IDynamicCoverProvidable>(neteaseProvider);
        depository.AddSingleton<IListenTogetherProvidable>(neteaseProvider);
        depository.AddSingleton<IListenTogetherSyncProvidable>(neteaseProvider);
        depository.AddSingleton<IMultiListenTogetherProvidable>(neteaseProvider);
        depository.AddSingleton<IRichMediaProvidable>(neteaseProvider);

        var localProvider = new LocalProvider();
        depository.AddSingleton<LocalProvider>(localProvider);
        depository.AddSingleton<ProviderBase>(localProvider);
        depository.AddSingleton<IMusicResourceProvidable>(localProvider);

        depository.AddSingleton<NeteaseSongUrlResolver>();
        depository.AddSingleton<IMediaSourceProvider, NeteaseStreamingProvider>();
        depository.AddSingleton<IMediaSourceProvider, CachedNeteaseProvider>();
        depository.AddSingleton<MediaSourceService>();
        depository.Add(
            typeof(IMediaSourceService),
            typeof(MediaSourceService),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<MediaSourceService>());

        depository.AddSingleton<FFTProcessor>();
        if (RegisterAudioEngine is { } registerAudio)
        {
            registerAudio(depository);
        }
        else
        {
            throw new System.InvalidOperationException(
                "No platform audio engine was registered. Set HyPlayerComposition.RegisterAudioEngine in the host entry point.");
        }
    }

    private static void ConfigurePlayCore(IDepository depository)
    {
        depository.AddSingleton<INotificationHub, PlayCoreNotificationHub>();
        depository.Add(
            typeof(IPlaybackQualitySelector),
            typeof(MediaSourceService),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<MediaSourceService>());
        depository.Add(
            typeof(IPlaybackResourceResolver),
            typeof(MediaSourceService),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<MediaSourceService>());
        depository.AddSingleton<DefaultPlayListManager>();
        depository.Add(
            typeof(PlayListManagerBase),
            typeof(DefaultPlayListManager),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<DefaultPlayListManager>());
        depository.AddSingleton<OrderedRollPlayController>();
        depository.Add(
            typeof(PlayControllerBase),
            typeof(OrderedRollPlayController),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<OrderedRollPlayController>());
        depository.Add(
            typeof(INotificationSubscriber<InnerPlayListChangedNotification>),
            typeof(OrderedRollPlayController),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<OrderedRollPlayController>());
        depository.AddSingleton<Chopin>();
        depository.Add(
            typeof(PlayCoreBase),
            typeof(Chopin),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<Chopin>());
        depository.Add(
            typeof(INotificationSubscriber<CurrentSongChangedNotification>),
            typeof(Chopin),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<Chopin>());
        depository.AddSingleton<NativeAudioService>();
        depository.Add(
            typeof(IPlaybackAudioController),
            typeof(NativeAudioService),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<NativeAudioService>());
        depository.Add(
            typeof(AudioServiceBase),
            typeof(NativeAudioService),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<NativeAudioService>());
        depository.Add(
            typeof(IPlayAudioTicketService),
            typeof(NativeAudioService),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<NativeAudioService>());
        depository.Add(
            typeof(IPauseAudioTicketService),
            typeof(NativeAudioService),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<NativeAudioService>());
        depository.Add(
            typeof(IStopAudioTicketService),
            typeof(NativeAudioService),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<NativeAudioService>());
        depository.Add(
            typeof(IAudioTicketSeekableService),
            typeof(NativeAudioService),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<NativeAudioService>());
        depository.Add(
            typeof(IOutgoingVolumeChangeable),
            typeof(NativeAudioService),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<NativeAudioService>());
        depository.Add(
            typeof(IAudioTicketVolumeChangeable),
            typeof(NativeAudioService),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<NativeAudioService>());
        depository.Add(
            typeof(IPlaybackSpeedChangeable.IPlaybackRateChangeableService),
            typeof(NativeAudioService),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<NativeAudioService>());
        depository.Add(
            typeof(IPreparedAudioTicketService),
            typeof(NativeAudioService),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<NativeAudioService>());
        depository.Add(
            typeof(IAudioTicketListProvidable),
            typeof(NativeAudioService),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<NativeAudioService>());
    }

    private static void ConfigurePlaybackServices(IDepository depository)
    {
        depository.AddSingleton<PlaybackStateService>();
        depository.AddSingleton<PlaybackRestriction>();
        depository.AddSingleton<IQueueSourceProvider, PlaylistQueueSourceProvider>();
        depository.AddSingleton<IQueueSourceProvider, AlbumQueueSourceProvider>();
        depository.AddSingleton<IQueueSourceProvider, RadioQueueSourceProvider>();
        depository.AddSingleton<IQueueSourceProvider, DailyRecommendQueueSourceProvider>();
        depository.AddSingleton<IQueueSourceProvider, SingerHotQueueSourceProvider>();
        depository.AddSingleton<IQueueSourceProvider, ArtistSongsQueueSourceProvider>();
        depository.AddSingleton<IQueueSourceProvider, SingleSongQueueSourceProvider>();
        depository.AddSingleton<ILocalFileImportService, LocalFileImportService>();
        depository.AddSingleton<ModelManager>();
        depository.AddSingleton<IBeatAnalyzer, BeatThisAnalyzer>();
        depository.AddSingleton<IKeyAnalyzer, SKeyAnalyzer>();
        depository.AddSingleton<IVocalAnalyzer, MdxVocalAnalyzer>();
        depository.AddSingleton<IAudioAnalysisService, AudioAnalysisService>();
        depository.AddSingleton<ITrackTransition, DirectTransition>();
        depository.AddSingleton<ITrackTransition, GaplessTransition>();
        depository.AddSingleton<ITrackTransition, CrossFadeTransition>();
        depository.AddSingleton<ITrackTransition, FadeTransition>();
        if (RegisterAutoMixTransition is { } registerAutoMix)
            registerAutoMix(depository);
        else
            depository.AddSingleton<ITrackTransition, AutoMixTransition>();
        depository.AddSingleton<IDynamicCoverService, DynamicCoverService>();
        depository.AddSingleton<IListenTogetherPrompt, ListenTogetherPrompt>();
        depository.AddSingleton<IListenTogetherService, ListenTogetherService>();
        depository.AddSingleton<IPlaybackControlService, PlaybackControlService>();
        depository.Add(
            typeof(INotificationSubscriber<PlaybackRequestFailedNotification>),
            typeof(PlaybackControlService),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<IPlaybackControlService>());
        depository.AddSingleton<IPlaybackQueueLoader, PlaybackQueueLoader>();
        depository.AddSingleton<PlayCoreStateSynchronizer>();
        depository.Add(
            typeof(INotificationSubscriber<CurrentSongChangedNotification>),
            typeof(PlayCoreStateSynchronizer),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<PlayCoreStateSynchronizer>());
        depository.Add(
            typeof(INotificationSubscriber<OrderedPlaylistChangedNotification>),
            typeof(PlayCoreStateSynchronizer),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<PlayCoreStateSynchronizer>());
        depository.Add(
            typeof(INotificationSubscriber<InnerPlayListChangedNotification>),
            typeof(PlayCoreStateSynchronizer),
            DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<PlayCoreStateSynchronizer>());
        depository.AddSingleton<ISongListQueueBuilder, SongListQueueBuilder>();
        depository.AddSingleton<ThirdPartyLyricSources>();
        depository.AddSingleton<LyricSourcePreferences>();
        depository.AddSingleton<ILyricService, LyricService>();
        depository.AddSingleton<IPlaybackNotificationService, PlaybackNotificationService>();
        depository.AddSingleton<IPlaybackMemoryService, PlaybackMemoryService>();
        depository.AddSingleton<PlaybackSurfaceStore>();
        depository.AddSingleton<PlaybackShellStateMachine>();
        depository.AddSingleton<IPlaybackSurfaceCoordinator, PlaybackSurfaceCoordinator>();
    }

    private static void ConfigureCoreApplicationServices(IDepository depository)
    {
        depository.AddSingleton<ShareRequestState>();
        depository.AddSingleton<IBackgroundTaskRunner, BackgroundTaskRunner>();
        depository.AddSingleton<IAuthSessionStore, AuthSessionStore>();
        depository.AddSingleton<IAuthService, AuthService>();
        depository.AddSingleton<IUIThreadDispatcher, UIThreadDispatcher>();
        depository.AddSingleton<INotificationService, NotificationService>();
        depository.AddSingleton<IAppLifecycleStateService, AppLifecycleStateService>();
        depository.AddSingleton<IUserLibraryStateService, UserLibraryStateService>();
        depository.AddSingleton<IHistoryService, HistoryService>();
        depository.AddSingleton<IDownloadService, DownloadService>();
        depository.AddSingleton<IKawazuStateService, KawazuStateService>();
        depository.AddSingleton<IDiagnosticsStateService, DiagnosticsStateService>();
        depository.AddSingleton<IGlobalTimerService, GlobalTimerService>();
        depository.AddSingleton<IMemoryGovernor, MemoryGovernor>();
        depository.AddSingleton<IPlaylistCollectionChangeNotifier, PlaylistCollectionChangeNotifier>();
        depository.AddSingleton<IPodcastLibraryService, PodcastLibraryService>();

        var registrar = new PlatformServiceRegistrar(depository);
        if (RegisterSystemServices is { } register)
        {
            register(registrar);
        }

        registrar.RegisterFallback<ISystemMediaSessionService, UnsupportedSystemMediaSessionService>();
        registrar.RegisterFallback<ISystemNotificationService, UnsupportedSystemNotificationService>();
        registrar.RegisterFallback<IDisplayKeepAwakeService, DisplayKeepAwakeService>();
        registrar.RegisterFallback<IAudioDeviceProvider, UnsupportedAudioDeviceProvider>();
        registrar.RegisterFallback<IDolbyDecodeTester, UnsupportedDolbyDecodeTester>();
        registrar.RegisterFallback<IPowerMonitorService, UnsupportedPowerMonitorService>();
        registrar.RegisterFallback<IDesktopLyricService, UnsupportedDesktopLyricService>();
        registrar.RegisterFallback<IStoreUpdateProvider, UnsupportedStoreUpdateProvider>();
        registrar.RegisterFallback<IPlatformAudioDecoder, UnsupportedPlatformAudioDecoder>();
    }
}
