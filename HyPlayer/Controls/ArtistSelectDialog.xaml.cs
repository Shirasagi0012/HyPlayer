using System.Collections.Generic;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using HyPlayer.Classes;
using HyPlayer.Pages;
using HyPlayer.Services.Abstractions;

namespace HyPlayer.Controls;

public sealed partial class ArtistSelectDialog : FAContentDialog
{
    protected override System.Type StyleKeyOverride => typeof(FAContentDialog);

    public IReadOnlyList<NCArtist> Artists { get; }

    public ArtistSelectDialog() : this([])
    {
    }

    public ArtistSelectDialog(List<NCArtist> artists)
    {
        Artists = artists;
        InitializeComponent();
    }

    private void ListViewArtists_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var selectedIndex = ListViewArtists.SelectedIndex;
        if ((uint)selectedIndex >= (uint)Artists.Count)
            return;

        var navigation = Ioc.Default.GetRequiredService<INavigationService>();
        navigation.Navigate(typeof(ArtistPage), Artists[selectedIndex].Id);
        if (Ioc.Default.GetRequiredService<IUIStateService>().IsExpanded)
        {
            if (Ioc.Default.GetRequiredService<Setting>().forceMemoryGarbage)
                navigation.Navigate(typeof(BlankPage));
            ((PlayBar)Ioc.Default.GetRequiredService<IUIStateService>().BarPlayBar!).CollapseExpandedPlayer();
        }

        Hide();
    }
}
