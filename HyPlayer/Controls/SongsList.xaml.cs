#region

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using FluentAvalonia.UI.Controls;
using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using HyPlayer.NeteaseApi;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Cloud;
using HyPlayer.NeteaseApi.ApiContracts.Playlist;
using HyPlayer.Pages;
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.Playback;
using HyPlayer.Services.Playback.Messages;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Linq;
using System.Threading.Tasks;

#endregion

// The User Control item template is documented at https://go.microsoft.com/fwlink/?LinkId=234236

namespace HyPlayer.Controls;

public sealed partial class SongsList : UserControl
{
    private readonly IPlaylistService _playlist = Ioc.Default.GetRequiredService<IPlaylistService>();
    private readonly PlaybackStateService _state = Ioc.Default.GetRequiredService<PlaybackStateService>();
    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();
    private readonly NeteaseCloudMusicApiHandler _api = Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly INavigationService _navigation = Ioc.Default.GetRequiredService<INavigationService>();
    private readonly IBackgroundTaskRunner _taskRunner = Ioc.Default.GetRequiredService<IBackgroundTaskRunner>();

    public static readonly StyledProperty<bool> MultiSelectProperty =
        AvaloniaProperty.Register<SongsList, bool>(nameof(MultiSelect));

    public static readonly StyledProperty<bool> IsSearchEnabledProperty =
        AvaloniaProperty.Register<SongsList, bool>(nameof(IsSearchEnabled));

    public static readonly StyledProperty<ObservableCollection<NCSong>?> SongsProperty =
        AvaloniaProperty.Register<SongsList, ObservableCollection<NCSong>?>(nameof(Songs));

    public static readonly StyledProperty<string?> ListSourceProperty =
        AvaloniaProperty.Register<SongsList, string?>(nameof(ListSource));

    public static readonly StyledProperty<bool> IsMySongListProperty =
        AvaloniaProperty.Register<SongsList, bool>(nameof(IsMySongList));

    public static readonly StyledProperty<bool> IsCloudStorageListProperty =
        AvaloniaProperty.Register<SongsList, bool>(nameof(IsCloudStorageList));

    public static readonly StyledProperty<Control?> ListHeaderProperty =
        AvaloniaProperty.Register<SongsList, Control?>(nameof(ListHeader));

    public static readonly StyledProperty<Control?> FooterProperty =
        AvaloniaProperty.Register<SongsList, Control?>(nameof(Footer));

    public ObservableCollection<NCSong> VisibleSongs { get; } = [];
    public ObservableCollection<object> ScrollItems { get; } = [];

    private bool _suppressScrollItemsRefresh;

    public static readonly StyledProperty<bool> CanViewCommentsProperty =
        AvaloniaProperty.Register<SongsList, bool>(nameof(CanViewComments));
    //public bool IsManualSelect = true;

    public SongsList()
    {
        InitializeComponent();
        VisibleSongs.CollectionChanged += VisibleSongs_CollectionChanged;
        WeakReferenceMessenger.Default.Register<TrackChangedMessage>(this, (r, m) => ((SongsList)r).HyPlayListOnOnPlayItemChange(m.Item));
    }

    private void SongsList_Unloaded(object? sender, RoutedEventArgs e)
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);
        Songs?.CollectionChanged -= Songs_CollectionChanged;
    }

    public bool MultiSelect
    {
        get => (bool)GetValue(MultiSelectProperty);
        set => SetValue(MultiSelectProperty, value);
    }

    public Control? ListHeader
    {
        get => GetValue(ListHeaderProperty);
        set => SetValue(ListHeaderProperty, value);
    }

    public Control? Footer
    {
        get => GetValue(FooterProperty);
        set => SetValue(FooterProperty, value);
    }


    public bool IsMySongList
    {
        get => (bool)GetValue(IsMySongListProperty);
        set => SetValue(IsMySongListProperty, value);
    }

    public bool IsCloudStorageList
    {
        get => (bool)GetValue(IsCloudStorageListProperty);
        set => SetValue(IsCloudStorageListProperty, value);
    }

    public bool IsSearchEnabled
    {
        get => (bool)GetValue(IsSearchEnabledProperty);
        set => SetValue(IsSearchEnabledProperty, value);
    }

    public ObservableCollection<NCSong>? Songs
    {
        get => GetValue(SongsProperty);
        set => SetValue(SongsProperty, value);
    }

    public bool CanViewComments
    {
        get => (bool)GetValue(CanViewCommentsProperty) && _setting.notClearMode;
        set => SetValue(CanViewCommentsProperty, value);
    }

    public string? ListSource
    {
        get => GetValue(ListSourceProperty);
        set => SetValue(ListSourceProperty, value);
    }

    public bool IsAddingSongToPlaylist = false;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == SongsProperty)
        {
            if (change.OldValue is ObservableCollection<NCSong> oldSongs)
                oldSongs.CollectionChanged -= Songs_CollectionChanged;
            if (change.NewValue is ObservableCollection<NCSong> newSongs)
                newSongs.CollectionChanged += Songs_CollectionChanged;

            _suppressScrollItemsRefresh = true;
            try
            {
                VisibleSongs.Clear();
                if (change.NewValue is IEnumerable<NCSong> songs)
                    foreach (var song in songs)
                        VisibleSongs.Add(song);
            }
            finally
            {
                _suppressScrollItemsRefresh = false;
                RebuildScrollItems();
            }
        }
        else if (change.Property == ListHeaderProperty ||
                 change.Property == FooterProperty ||
                 change.Property == IsSearchEnabledProperty)
        {
            RebuildScrollItems();
        }
    }

    public bool ItemBackgroundAcrylicBlur => _setting.itemOfListBackgroundAcrylicBlur;

    private void HyPlayListOnOnPlayItemChange(HyPlayItem playitem)
    {
        if (playitem?.ItemType is HyPlayItemType.Local or HyPlayItemType.LocalProgressive || playitem?.PlayItem == null)
        {
            RunOnUIThread(() =>
            {
                if (MultiSelect) return;
                //IsManualSelect = false;
                SongContainer.SelectedIndex = -1;
                //IsManualSelect = true;
            });
            return;
        }

        var song = VisibleSongs.FirstOrDefault(t => t.SongId == playitem.Id);
        if (song is null) return;
        RunOnUIThread(() =>
        {
            //IsManualSelect = false;
            SongContainer.SelectedItem = song;
            //IsManualSelect = true;
        });
    }

    private void VisibleSongs_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (!_suppressScrollItemsRefresh)
            RebuildScrollItems();
    }

    private void RebuildScrollItems()
    {
        ScrollItems.Clear();

        if (ListHeader is not null || IsSearchEnabled)
            ScrollItems.Add(new SongsListHeaderItem(ListHeader));

        foreach (var song in VisibleSongs)
            ScrollItems.Add(song);

        if (Footer is not null)
            ScrollItems.Add(new SongsListFooterItem(Footer));
    }

    private void Songs_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.NewItems != null)
        {
            foreach (var item in e.NewItems)
                if (item is NCSong ncSong)
                {
                    VisibleSongs.Add(ncSong);
                }
        }

        else
        {
            VisibleSongs.Clear();
        }
    }


    private void More_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button)
            OpenContextFlyout(button, button.DataContext as NCSong);
    }

    private async void FlyoutItemPlay_Click(object? sender, RoutedEventArgs e)
    {
        var selectedSongs = GetSelectedSongs();
        if (selectedSongs.Count == 0) return;
        if (!selectedSongs[0].IsAvailable)
        {
            _notification.ShowMessage("歌曲不可用", $"歌曲 {selectedSongs[0].SongName} 当前不可用");
            return;
        }

        foreach (var ncsong in selectedSongs)
            _playlist.AppendNcSong(ncsong);
        if (SongContainer.SelectedItem is NCSong selectedSong)
        {
            var targetPlayItem =
                _playlist.Items.ToList().Find(t => t.Id == selectedSong.SongId);
            await _playlist.MoveToAsync(targetPlayItem);
        }
    }

    private void FlyoutItemAddToPlaylist_Click(object? sender, RoutedEventArgs e)
    {
        var selectedSongs = GetSelectedSongs();
        if (selectedSongs.Count == 0) return;
        if (!selectedSongs[0].IsAvailable)
        {
            _notification.ShowMessage("歌曲不可用", $"歌曲 {selectedSongs[0].SongName} 当前不可用");
            return;
        }

        var playItems = _playlist.AppendNcSongRange(selectedSongs,
            _playlist.NowPlayingIndex + 1);
        if (_state.ActiveStrategyId == "shn")
        {
            List<int> playItemIndexes = [];
            foreach (var item in playItems)
            {
                var index = _playlist.Items.ToList().IndexOf(item);
                playItemIndexes.Add(index);
            }

            for (int i = 0; i < playItemIndexes.Count; i++)
            {
                var item = playItemIndexes[i];
                var currentIndex = _playlist.ShuffleList.IndexOf(_playlist.NowPlayingIndex);
                if (currentIndex + playItemIndexes.Count >= _playlist.ShuffleList.Count) break; // 如果调不了顺序（歌单剩余空位不足）就算了
                var nextIndex = currentIndex + i + 1;
                var targetIndex = _playlist.ShuffleList.IndexOf(item);
                var t = _playlist.ShuffleList[nextIndex];
                _playlist.ShuffleList[targetIndex] = t;
                _playlist.ShuffleList[nextIndex] = item;
            }
        }

        if (selectedSongs.Any(t => !t.IsAvailable))
        {
            var unAvailableSongNames = selectedSongs.Where(t => !t.IsAvailable)
                .Select(t => t.SongName).ToArray();
            _notification.ShowMessage("歌曲不可用", $"歌曲 {string.Join("/", unAvailableSongNames)} 当前不可用\r已从播放列表中移除");
        }
    }

    private async void FlyoutItemSinger_Click(object? sender, RoutedEventArgs e)
    {
        if (SongContainer.SelectedItem is not NCSong selectedSong) return;
        if (selectedSong.Artist.FirstOrDefault().Type == HyPlayItemType.Radio)
        {
            _navigation.Navigate(typeof(Me), selectedSong.Artist.FirstOrDefault().Id);
        }
        else
        {
            if (selectedSong.Artist.Count > 1)
                await new ArtistSelectDialog(selectedSong.Artist).ShowAsync();
            else
                _navigation.Navigate(typeof(ArtistPage),
                    selectedSong.Artist.FirstOrDefault().Id);
        }
    }

    private void FlyoutItemAlbum_Click(object? sender, RoutedEventArgs e)
    {
        if (SongContainer.SelectedItem is not NCSong selectedSong) return;
        if (selectedSong.Album.Id == "0")
        {
            _notification.ShowMessage("此歌曲无专辑页面");
        }
        else
        {
            _navigation.Navigate(typeof(AlbumPage), selectedSong.Album);
        }
    }

    private void FlyoutItemComments_Click(object? sender, RoutedEventArgs e)
    {
        if (SongContainer.SelectedItem is not NCSong selectedSong) return;
        _navigation.Navigate(typeof(Comments), "sg" + selectedSong.SongId);
    }

    private void FlyoutItemDownload_Click(object? sender, RoutedEventArgs e)
    {
        if (SongContainer.SelectedItem is NCSong song)
            DownloadManager.AddDownload(song);
    }

    private async void FlyoutCollection_Click(object? sender, RoutedEventArgs e)
    {
        if (SongContainer.SelectedItem is not NCSong selectedSong) return;
        await new SongListSelect(selectedSong.SongId).ShowAsync();
    }

    private async void Btn_Del_Click(object? sender, RoutedEventArgs e)
    {
        var selectedSongs = GetSelectedSongs();
        if (selectedSongs.Count == 0) return;
        var ids = selectedSongs.Select(t => t.SongId).ToList();
        if (!IsCloudStorageList)
        {
            await _api.RequestAsync(NeteaseApis.PlaylistTracksEditApi,
            new PlaylistTracksEditRequest()
            {
                IdList = ids,
                IsAdd = false,
                PlaylistId = ListSource.Substring(2)
            });
        }
        else
        {
            await _api.RequestAsync(NeteaseApis.CloudDeleteApi,
            new CloudDeleteRequest()
            {
                IdList = ids
            });

        }
        if (SongContainer.SelectedItem is NCSong selectedSong)
            VisibleSongs.Remove(selectedSong);
    }

    private void Grid_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (sender is not Grid element ||
            !e.GetCurrentPoint(element).Properties.IsRightButtonPressed)
            return;

        OpenContextFlyout(element, element.DataContext as NCSong);
        e.Handled = true;
    }

    private void OpenContextFlyout(Control anchor, NCSong? song)
    {
        if (song is null) return;
        if (SongContainer.SelectionMode == SelectionMode.Single)
            SongContainer.SelectedItem = song;

        SongContainer.ContextFlyout?.ShowAt(anchor);
    }

    private List<NCSong> GetSelectedSongs()
    {
        return SongContainer.SelectedItems?.OfType<NCSong>().ToList()
               ?? (SongContainer.SelectedItem is NCSong song ? [song] : []);
    }

    public static IBrush GetBrush(bool isAvailable)
    {
        if (!isAvailable)
            return new SolidColorBrush(Color.FromArgb(255, 128, 128, 128));

        if (Application.Current?.Resources.TryGetResource(
                "DefaultTextForegroundThemeBrush",
                Application.Current.ActualThemeVariant,
                out var resource) == true && resource is IBrush brush)
            return brush;

        return Brushes.White;
    }

    private static bool Filter(NCSong ncsong, string filterText)
    {
        if (ncsong == null) return false;
        return (ncsong.SongName ?? "").Contains(filterText, StringComparison.CurrentCultureIgnoreCase) ||
               (ncsong.ArtistString ?? "").Contains(filterText, StringComparison.CurrentCultureIgnoreCase) ||
               (ncsong.Album?.Name ?? "").Contains(filterText, StringComparison.CurrentCultureIgnoreCase) ||
               (ncsong.TranslatedName ?? "").Contains(filterText, StringComparison.CurrentCultureIgnoreCase) ||
               (ncsong.Alias ?? "").Contains(filterText, StringComparison.CurrentCultureIgnoreCase);
    }

    private void SongListRoot_Loaded(object? sender, RoutedEventArgs e)
    {
        MultiSelect = false;
    }

    private async void SongContainer_ItemTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Grid { DataContext: NCSong ncSong } || IsAddingSongToPlaylist) return;
        if (SongContainer.SelectionMode == SelectionMode.Multiple) return;
        SongContainer.SelectedItem = ncSong;
        bool shiftSong = ncSong.SongId == _state.NowPlayingItem?.Id;

        if (!ncSong.IsAvailable)
        {
            _notification.ShowMessage("歌曲不可用", $"歌曲 {ncSong.SongName} 当前不可用");
            return;
        }

        IsAddingSongToPlaylist = true;
        try
        {
            if (ListSource != null && ListSource != "Content" && Songs?.Count == VisibleSongs.Count)
            {
                if (_playlist.PlaySourceId != ListSource ||
                    _playlist.Items.Count != VisibleSongs.Count(t => t.IsAvailable))
                {
                    // Change Music Source
                    _playlist.Clear(!shiftSong);
                    await _playlist.AppendNcSourceAsync(ListSource);
                }
            }
            /*else if (ListSource == null)
            {
                var NcSong = VisibleSongs[SongContainer.SelectedIndex];
                _playlist.AppendNcSong(NcSong);
                _playlist.NotifyAppendDone();
                var target = _playlist.Items.ToList().Find(t => t.Id == NcSong.SongId);
                if (target != null) await _playlist.MoveToAsync(target);
            }*/
            else
            {
                _playlist.AppendNcSongs(VisibleSongs, clearFirst: !shiftSong, currentSongId: ncSong.SongId);
            }

            if (ListSource == "Content")
            {
                _playlist.PlaySourceId = "Content";
            }

            if (ListSource?[..2] == "pl" ||
                ListSource?[..2] == "al")
                _playlist.PlaySourceId = ListSource;

            if (!shiftSong)
            {
                await _playlist.MoveToAsync(_playlist.Items.ToList().Find(t => t?.Id == ncSong.SongId));
            }
            else
            {
                _notification.ShowMessage("无感歌单切换", "成功无感切换到歌单 " + ListSource);
                var targetIndex = _playlist.Items.ToList().FindIndex(song => song.Id == ncSong.SongId);
                if (targetIndex != -1)
                {
                    _playlist.RestoreNowPlayingIndex(targetIndex);
                    _playlist.NotifyAppendDone();
                }
            }
        }
        finally
        {
            IsAddingSongToPlaylist = false;
        }
    }

    private void FilterBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not AutoCompleteBox filterBox) return;
        ApplyFilter(filterBox.Text ?? string.Empty);
        e.Handled = true;
    }

    private void ApplyFilter(string filterText)
    {
        if (Songs is null) return;
        var vpos = -1;
        for (var b = 0; b < VisibleSongs.Count; b++)
            if (!Songs.Contains(VisibleSongs[b]))
                VisibleSongs.RemoveAt(b);

        for (var i = 0; i < Songs.Count; i++)
            if (string.IsNullOrWhiteSpace(filterText) || Filter(Songs[i], filterText))
            {
                vpos++;
                if (!VisibleSongs.Contains(Songs[i])) VisibleSongs.Insert(vpos, Songs[i]);
            }
            else
            {
                VisibleSongs.Remove(Songs[i]);
            }
    }

    private void ToolbarNavigationView_ItemInvoked(object? sender, FANavigationViewItemInvokedEventArgs args)
    {
        var item = args.InvokedItemContainer;
        switch (item.Tag?.ToString())
        {
            case "FocusingCurrent":
                if (_state.NowPlayingItem?.PlayItem is null) return;
                var idx = VisibleSongs.ToList().FindIndex(t => t.SongId == _state.NowPlayingItem.Id);
                if (idx == -1) return;
                SongContainer.ScrollIntoView(VisibleSongs[idx]);
                break;
            case "Comments":
                var page = this.FindAncestorOfType<SongListDetail>();
                if (page is not null)
                    _navigation.Navigate(typeof(Comments), "pl" + page.ViewModel.PlayList.PlaylistId);
                break;
            default:
                break;
        }
    }
    private void RunOnUIThread(Action action)
    {
        _taskRunner.Forget(_notification.InvokeOnUIThread(action), "SongsList UI update");
    }
}

public sealed record SongsListHeaderItem(Control? Content);

public sealed record SongsListFooterItem(Control Content);
