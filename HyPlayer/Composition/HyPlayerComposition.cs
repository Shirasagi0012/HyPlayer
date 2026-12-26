using Depository.Abstraction.Interfaces;
using Depository.Extensions;
using HyPlayer.Application.Loading;
using HyPlayer.Application.Navigation;
using HyPlayer.Platform.Xaml;
using HyPlayer.Shell.Input;
using HyPlayer.Shell.Login;
using HyPlayer.Shell.Navigation;
using HyPlayer.Shell.Navigation.Services;
using HyPlayer.Shell.Search;
using HyPlayer.Shell.Services;
using HyPlayer.UI.Playback.PlayBar;
using HyPlayer.UI.TeachingTips;
using MeViewModel = HyPlayer.Features.User.MeViewModel;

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
        depository.AddSingleton<ILoadEnvironment, ShellLoadEnvironment>();
        depository.AddSingleton<IKeyboardShortcutService, KeyboardShortcutService>();
        depository.AddTransient<ShellSearchViewModel>();
        depository.AddSingleton<ShellLoginService>();
    }

    private static void ConfigureViewModels(IDepository depository)
    {
        depository.AddTransient<MeViewModel>();
        depository.AddTransient<PlayBarViewModel>();

        // PORT-TODO(M3): Register feature page ViewModels as their M3 views are migrated:
        // HomeViewModel, ExpandedPlayerViewModel, ArtistPageViewModel, SongListViewModel,
        // FavoriteViewModel, AlbumPageViewModel.
    }
}
