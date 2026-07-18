using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.Playback.Messages;
using HyPlayer.ViewModels;

namespace HyPlayer.Controls;

public sealed record GroupedSongsListHeaderItem(Control Content);
public sealed record GroupedSongsListFooterItem(Control Content);

public sealed partial class GroupedSongsList : UserControl
{
    private readonly INotificationService _notification =
        Ioc.Default.GetRequiredService<INotificationService>();
    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();
    private NCSong? _lastSelectedSong;
    private bool _restoringSongSelection;

    public static readonly StyledProperty<IReadOnlyList<DiscSongs>?> GroupedSongsProperty =
        AvaloniaProperty.Register<GroupedSongsList, IReadOnlyList<DiscSongs>?>(nameof(GroupedSongs));

    public static readonly StyledProperty<string?> ListSourceProperty =
        AvaloniaProperty.Register<GroupedSongsList, string?>(nameof(ListSource));

    public static readonly StyledProperty<bool> IsMySongListProperty =
        AvaloniaProperty.Register<GroupedSongsList, bool>(nameof(IsMySongList));

    public static readonly StyledProperty<Control?> ListHeaderProperty =
        AvaloniaProperty.Register<GroupedSongsList, Control?>(nameof(ListHeader));

    public static readonly StyledProperty<Control?> FooterProperty =
        AvaloniaProperty.Register<GroupedSongsList, Control?>(nameof(Footer));

    public GroupedSongsListViewModel ViewModel { get; } =
        Ioc.Default.GetRequiredService<GroupedSongsListViewModel>();

    public ObservableCollection<object> FlattenedItems { get; } = [];

    public GroupedSongsList()
    {
        InitializeComponent();
        WeakReferenceMessenger.Default.Register<TrackChangedMessage>(
            this,
            (recipient, message) =>
                ((GroupedSongsList)recipient).HyPlayListOnOnPlayItemChange(message.Item));
    }

    public IReadOnlyList<DiscSongs>? GroupedSongs
    {
        get => GetValue(GroupedSongsProperty);
        set => SetValue(GroupedSongsProperty, value);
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
        get => GetValue(IsMySongListProperty);
        set => SetValue(IsMySongListProperty, value);
    }

    public string? ListSource
    {
        get => GetValue(ListSourceProperty);
        set => SetValue(ListSourceProperty, value);
    }

    public bool CanViewComments => _setting.notClearMode;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == GroupedSongsProperty ||
            change.Property == ListHeaderProperty ||
            change.Property == FooterProperty)
            RebuildFlattenedItems();
    }

    private void RebuildFlattenedItems()
    {
        FlattenedItems.Clear();
        if (ListHeader is not null)
            FlattenedItems.Add(new GroupedSongsListHeaderItem(ListHeader));

        foreach (var disc in GroupedSongs ?? [])
        {
            FlattenedItems.Add(disc);
            foreach (var song in disc)
                FlattenedItems.Add(song);
        }

        if (Footer is not null)
            FlattenedItems.Add(new GroupedSongsListFooterItem(Footer));

        if (SongContainer is not null)
        {
            SongContainer.SelectedIndex = -1;
            HyPlayListOnOnPlayItemChange(ViewModel.NowPlayingItem);
        }
    }

    private void GroupedSongsList_Unloaded(object? sender, RoutedEventArgs e)
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);
    }

    private void HyPlayListOnOnPlayItemChange(HyPlayItem? playitem)
    {
        _ = _notification.InvokeOnUIThread(() =>
        {
            SongContainer.SelectedItem = null;
            if (playitem?.PlayItem is null || GroupedSongs is null) return;

            SongContainer.SelectedItem = GroupedSongs
                .SelectMany(disc => disc)
                .FirstOrDefault(song => song.SongId == playitem.Id);
        });
    }

    private void More_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Button button)
            OpenContextFlyout(button, button.DataContext as NCSong);
    }

    private async void FlyoutItemPlay_Click(object? sender, RoutedEventArgs e)
    {
        if (TryGetSelectedSong(out var selectedSong))
            await ViewModel.PlayNowAsync(GetSelectedSongs(), selectedSong);
    }

    private void FlyoutItemAddToPlayList_Click(object? sender, RoutedEventArgs e)
    {
        if (TryGetSelectedSong(out var selectedSong))
            ViewModel.AddToNext(GetSelectedSongs(), selectedSong);
    }

    private async void FlyoutItemSinger_Click(object? sender, RoutedEventArgs e)
    {
        if (TryGetSelectedSong(out var selectedSong))
            await ViewModel.OpenSingerAsync(selectedSong);
    }

    private void FlyoutItemAlbum_Click(object? sender, RoutedEventArgs e)
    {
        if (TryGetSelectedSong(out var selectedSong))
            ViewModel.OpenAlbum(selectedSong);
    }

    private void FlyoutItemComments_Click(object? sender, RoutedEventArgs e)
    {
        if (TryGetSelectedSong(out var selectedSong))
            ViewModel.OpenComments(selectedSong);
    }

    private void FlyoutItemDownload_Click(object? sender, RoutedEventArgs e)
    {
        if (TryGetSelectedSong(out var selectedSong))
            ViewModel.DownloadSong(selectedSong);
    }

    private async void FlyoutCollection_Click(object? sender, RoutedEventArgs e)
    {
        if (TryGetSelectedSong(out var selectedSong))
            await ViewModel.CollectAsync(selectedSong);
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
        SongContainer.SelectedItem = song;
        SongContainer.ContextFlyout?.ShowAt(anchor);
    }

    private async void SongContainer_OnItemTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Grid { DataContext: NCSong clickedSong }) return;
        SongContainer.SelectedItem = clickedSong;
        await ViewModel.PlayClickedSongAsync(clickedSong, ListSource ?? string.Empty, GetAllSongs());
    }

    private void SongContainer_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_restoringSongSelection) return;
        if (SongContainer.SelectedItem is NCSong song)
        {
            _lastSelectedSong = song;
            return;
        }

        if (SongContainer.SelectedItem is null) return;
        _restoringSongSelection = true;
        try
        {
            SongContainer.SelectedItem = _lastSelectedSong;
        }
        finally
        {
            _restoringSongSelection = false;
        }
    }

    private IReadOnlyList<NCSong> GetAllSongs() =>
        FlattenedItems.OfType<NCSong>().ToList();

    private IReadOnlyList<NCSong> GetSelectedSongs()
    {
        var selectedSongs = SongContainer.SelectedItems?.OfType<NCSong>().ToList();
        return selectedSongs is { Count: > 0 }
            ? selectedSongs
            : SongContainer.SelectedItem is NCSong song ? [song] : [];
    }

    private bool TryGetSelectedSong(out NCSong selectedSong)
    {
        if (SongContainer.SelectedItem is NCSong song)
        {
            selectedSong = song;
            return true;
        }

        selectedSong = null!;
        return false;
    }
}
