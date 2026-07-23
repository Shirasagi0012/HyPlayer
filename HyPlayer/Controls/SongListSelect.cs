using System.Collections.Generic;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using HyPlayer.Classes;
using HyPlayer.NeteaseApi;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Playlist;
using HyPlayer.Services.Abstractions;

namespace HyPlayer.Controls;

public sealed partial class SongListSelect : FAContentDialog
{
    protected override System.Type StyleKeyOverride => typeof(FAContentDialog);

    private readonly string _songId;

    public IReadOnlyList<NCPlayList> Playlists { get; }

    public SongListSelect() : this(string.Empty)
    {
    }

    public SongListSelect(string songid)
    {
        _songId = songid;
        Playlists = Ioc.Default.GetRequiredService<IAuthService>().MySongLists;
        InitializeComponent();
    }

    private async void ListViewSongList_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var selectedIndex = ListViewSongList.SelectedIndex;
        if ((uint)selectedIndex >= (uint)Playlists.Count)
            return;

        await Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>().RequestAsync(
            NeteaseApis.PlaylistTracksEditApi,
            new PlaylistTracksEditRequest
            {
                IsAdd = true,
                PlaylistId = Playlists[selectedIndex].PlaylistId,
                Id = _songId,
            });
        Hide();
    }
}
