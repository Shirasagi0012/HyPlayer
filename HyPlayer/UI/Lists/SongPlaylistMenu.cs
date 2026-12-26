using System.Globalization;
using Avalonia.Controls;
using FluentAvalonia.UI.Controls;
using HyPlayer.NeteaseProvider.Constants;
using HyPlayer.Platform.Playback.LocalProvider;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UI.Dialogs;

namespace HyPlayer.UI.Lists;

public static class SongPlaylistMenu
{
    internal static string? GetSongId(SingleSongBase? song)
    {
        var id = song switch
        {
            LocalSong local => local.NeteaseId,
            { ProviderId: "ncm", TypeId: NeteaseTypeIds.SingleSong } => song.ActualId,
            _ => null
        };
        return ValidId(id) ? id : null;
    }

    private static bool ValidId(string? id) =>
        long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var value) && value > 0;

    public static MenuFlyout? ForSong(SingleSongBase? song) => ForId(GetSongId(song));

    public static MenuFlyout? ForId(string? id)
    {
        if (!ValidId(id)) return null;
        var add = new MenuItem { Header = "添加到歌单", Icon = new FASymbolIcon { Symbol = FASymbol.Add } };
        add.Click += async (_, _) => await new SongListSelect(id!).ShowAsync();
        var flyout = new MenuFlyout();
        flyout.Items.Add(add);
        return flyout;
    }
}
