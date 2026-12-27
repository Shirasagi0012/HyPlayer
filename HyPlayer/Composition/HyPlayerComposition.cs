using Depository.Abstraction.Interfaces;
using Depository.Extensions;
using HyPlayer.Application.Loading;
using HyPlayer.Application.Navigation;
using HyPlayer.Features.Lyrics.Effects;
using HyPlayer.Platform.Xaml;
using HyPlayer.Shell.Input;
using HyPlayer.Shell.Login;
using HyPlayer.Shell.Navigation;
using HyPlayer.Shell.Navigation.Services;
using HyPlayer.Shell.Search;
using HyPlayer.Shell.Services;
using HyPlayer.UI.Playback.PlayBar;
using HyPlayer.UI.TeachingTips;
using AlbumPageViewModel = HyPlayer.Features.Album.AlbumPageViewModel;
using ArtistPageViewModel = HyPlayer.Features.Artist.ArtistPageViewModel;
using FavoriteViewModel = HyPlayer.Features.Library.FavoriteViewModel;
using HomeViewModel = HyPlayer.Features.Home.HomeViewModel;
using MeViewModel = HyPlayer.Features.User.MeViewModel;
using SongListViewModel = HyPlayer.Features.Playlist.SongListViewModel;

namespace HyPlayer.Composition;

internal static partial class HyPlayerComposition
{
    public static void ConfigureServices(IDepository depository)
    {
        ConfigureCoreServices(depository);
        ConfigureShellServices(depository);
        ConfigureViewModels(depository);
    }

    private static void ConfigureShellServices(IDepository depository)
    {
        depository.AddSingleton<INavigationService, NavigationService>();
        depository.AddSingleton<IAppNavigator, AppNavigator>();
        depository.Add(
            typeof(IAppRouteNavigator),
            typeof(AppNavigator),
            Depository.Abstraction.Enums.DependencyLifetime.Singleton,
            implementationFactory: dep => dep.Resolve<IAppNavigator>());
        depository.AddSingleton<ITeachingTipService, TeachingTipService>();
        depository.AddSingleton<IPlayBarAutoHideService, PlayBarAutoHideService>();
        depository.AddSingleton<SidebarLayout>();
        depository.AddSingleton<AppearanceCustomizer>();
        depository.AddSingleton<NavigationShellViewModel>();
        depository.AddSingleton<IShellHostStateService, ShellHostStateService>();
        depository.AddSingleton<ILyricRenderSettingsService, LyricRenderSettingsService>();
        depository.AddSingleton<ILoadEnvironment, ShellLoadEnvironment>();
        depository.AddSingleton<IKeyboardShortcutService, KeyboardShortcutService>();
        depository.AddTransient<ShellSearchViewModel>();
        depository.AddSingleton<ShellLoginService>();
    }

    private static void ConfigureViewModels(IDepository depository)
    {
        depository.AddTransient<HomeViewModel>();
        depository.AddTransient<MeViewModel>();
        depository.AddTransient<ArtistPageViewModel>();
        depository.AddTransient<SongListViewModel>();
        depository.AddTransient<FavoriteViewModel>();
        depository.AddTransient<AlbumPageViewModel>();
        depository.AddTransient<PlayBarViewModel>();

        // PORT-TODO(M4): Register ExpandedPlayerViewModel when ExpandedPlayer is migrated in M4.
    }
}
