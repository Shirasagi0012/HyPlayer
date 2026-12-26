using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using HyPlayer.Application.Navigation;
using HyPlayer.Domain.Navigation;
using HyPlayer.PlayCore.Abstraction.Models.Containers;
using HyPlayer.Shell.Playback;

namespace HyPlayer.UI.Dialogs;

public sealed partial class ArtistSelectDialog : FAContentDialog
{
    private readonly List<PersonBase> _artists;

    protected override Type StyleKeyOverride => typeof(FAContentDialog);

    public ArtistSelectDialog(List<PersonBase> artists)
    {
        _artists = artists;
        InitializeComponent();
        ListViewArtists.ItemsSource = artists.Select(t => t.Name).ToList();
    }

    private void ListViewArtists_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ListViewArtists.SelectedIndex < 0 || ListViewArtists.SelectedIndex >= _artists.Count)
            return;

        var artistId = _artists[ListViewArtists.SelectedIndex].ActualId;
        if (!string.IsNullOrEmpty(artistId) &&
            Ioc.Default.GetService<IAppRouteNavigator>() is { } navigator)
            _ = navigator.NavigateAsync(new AppRoute.Artist(artistId));

        var surfaceCoordinator = Ioc.Default.GetRequiredService<IPlaybackSurfaceCoordinator>();
        if (surfaceCoordinator.IsExpanded) surfaceCoordinator.Collapse();

        Hide();
    }
}
