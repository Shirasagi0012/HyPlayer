using System;
using System.Threading.Tasks;
using FluentAvalonia.UI.Controls;
using HyPlayer.Application.Navigation;
using HyPlayer.Domain.Music;
using HyPlayer.Domain.Navigation;

namespace HyPlayer.Shell.Navigation.Services;

public interface IAppNavigator : IAppRouteNavigator
{
    void AttachNavigationView(FANavigationView navigationView,
        FAFrame rootFrame,
        NavigationShellViewModel shellViewModel);

    void DetachNavigationView(FANavigationView navigationView);

    AppRoute? InferRoute(Type pageType, object? parameter);

    Task PlaySongAsync(string songId);

    void SetPlaybackSource(MusicResource resource);

    void NavigateBack();

    void SyncNavigationViewSelection(Type pageType, object? parameter);

    void ToggleNavigationPane();
}
