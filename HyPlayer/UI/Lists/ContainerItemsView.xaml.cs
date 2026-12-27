using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using AsyncAwaitBestPractices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Application.Loading;
using HyPlayer.Application.Navigation;
using HyPlayer.Application.Notifications;
using HyPlayer.Domain.Comments;
using HyPlayer.Domain.Music;
using HyPlayer.Domain.Navigation;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Downloads.Services;
using HyPlayer.Features.Playback.Services;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Platform.Xaml;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UI.Dialogs;
using HyPlayer.UI.Lists.IncrementalLoading;
using ObservableCollections;

namespace HyPlayer.UI.Lists;

public sealed partial class ContainerItemsView : UserControl
{
    private const int DefaultPageSize = 500;
    private const string DailyRecommendContainerTypeId = "daily";

    public static readonly StyledProperty<ContainerBase?> ContainerProperty =
        AvaloniaProperty.Register<ContainerItemsView, ContainerBase?>(nameof(Container));

    public static readonly StyledProperty<object?> ListHeaderProperty =
        AvaloniaProperty.Register<ContainerItemsView, object?>(nameof(ListHeader));

    public static readonly StyledProperty<object?> FooterProperty =
        AvaloniaProperty.Register<ContainerItemsView, object?>(nameof(Footer));

    public static readonly StyledProperty<bool> IsSearchEnabledProperty =
        AvaloniaProperty.Register<ContainerItemsView, bool>(nameof(IsSearchEnabled));

    public static readonly StyledProperty<bool> CanViewCommentsProperty =
        AvaloniaProperty.Register<ContainerItemsView, bool>(nameof(CanViewComments));

    public static readonly StyledProperty<bool> IsMySongListProperty =
        AvaloniaProperty.Register<ContainerItemsView, bool>(nameof(IsMySongList));

    public static readonly StyledProperty<bool> GreedyLoadProperty =
        AvaloniaProperty.Register<ContainerItemsView, bool>(nameof(GreedyLoad));

    public static readonly StyledProperty<SongListQueueScope> QueueScopeProperty =
        AvaloniaProperty.Register<ContainerItemsView, SongListQueueScope>(nameof(QueueScope), SongListQueueScope.Visible);

    public static readonly StyledProperty<IList?> ExtraItemActionsProperty =
        AvaloniaProperty.Register<ContainerItemsView, IList?>(nameof(ExtraItemActions));

    public static readonly StyledProperty<IList?> ExtraSelectionActionsProperty =
        AvaloniaProperty.Register<ContainerItemsView, IList?>(nameof(ExtraSelectionActions));

    public static readonly StyledProperty<string> LoadingTextProperty =
        AvaloniaProperty.Register<ContainerItemsView, string>(nameof(LoadingText), "正在加载…");

    public static readonly StyledProperty<string> EmptyTextProperty =
        AvaloniaProperty.Register<ContainerItemsView, string>(nameof(EmptyText), LoadState.DefaultEmptyText);

    public static readonly StyledProperty<LoadState?> ContainerLoadProperty =
        AvaloniaProperty.Register<ContainerItemsView, LoadState?>(nameof(ContainerLoad));

    private readonly IPlaybackControlService _control = Ioc.Default.GetRequiredService<IPlaybackControlService>();
    private readonly ILoadEnvironment _loadEnvironment = Ioc.Default.GetRequiredService<ILoadEnvironment>();
    private readonly ProvidableItemDisplayResolver _displayResolver = ProvidableItemDisplayResolver.CreateDefault();
    private readonly SwitchingIncrementalSource<ProvidableItemRowViewModel> _rowsSource = new();
    private readonly IncrementalLoadingCollection<SwitchingIncrementalSource<ProvidableItemRowViewModel>, ProvidableItemRowViewModel> _rows;
    private readonly IProviderKnownTypeIds _knownTypeIds = Ioc.Default.GetRequiredService<IProviderKnownTypeIds>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly PlayCoreBase _playCore = Ioc.Default.GetRequiredService<PlayCoreBase>();
    private readonly PlaybackRestriction _restriction = Ioc.Default.GetRequiredService<PlaybackRestriction>();
    private readonly ISongListQueueBuilder _queueBuilder = Ioc.Default.GetRequiredService<ISongListQueueBuilder>();
    private readonly UISettings _setting = Ioc.Default.GetRequiredService<UISettings>();
    private readonly PlaybackStateService _state = Ioc.Default.GetRequiredService<PlaybackStateService>();
    private readonly IBackgroundTaskRunner _taskRunner = Ioc.Default.GetRequiredService<IBackgroundTaskRunner>();

    private bool _isStateSubscribed;
    private bool _isPlayingClickedRow;
    private bool _isReleased;
    private bool _isRowsLoadSuperseded;
    private bool _isViewLoaded;
    private int _moreAttempt;
    private int _rowsAttempt;
    private int _rowsCountAtLoadStart;
    private LoadState? _subscribedContainerLoad;
    private ProvidableItemRowViewModel? _queuedClick;
    private ProvidableItemRowViewModel? _contextRow;
    private CancellationTokenSource? _eagerLoadCts;

    public ContainerItemsView()
    {
        _rows = new IncrementalLoadingCollection<SwitchingIncrementalSource<ProvidableItemRowViewModel>, ProvidableItemRowViewModel>(
            _rowsSource,
            DefaultPageSize,
            RowsLoadingStarted,
            RowsLoadCompleted,
            RowsLoadFailed);
        State = new ContainerItemsViewState(_rows, _loadEnvironment);
        State.Load.PropertyChanged += Load_PropertyChanged;
        InitializeComponent();
        AttachStateChanged();
        UpdateListHeader(ListHeader);
        State.ActiveItemsSource = State.RowsView;
        SyncLoadState();
    }

    public ContainerItemsViewState State { get; }
    public ObservableList<ProvidableItemRowViewModel> Rows => State.Rows;
    public IReadOnlyCollection<ProvidableItemRowViewModel> VisibleRows => State.VisibleRows;
    public ObservableList<ProvidableItemRowGroup> GroupedItems => State.GroupedItems;

    public ContainerBase? Container
    {
        get => GetValue(ContainerProperty);
        set => SetValue(ContainerProperty, value);
    }

    public object? ListHeader
    {
        get => GetValue(ListHeaderProperty);
        set => SetValue(ListHeaderProperty, value);
    }

    public object? Footer
    {
        get => GetValue(FooterProperty);
        set => SetValue(FooterProperty, value);
    }

    public bool IsSearchEnabled
    {
        get => GetValue(IsSearchEnabledProperty);
        set => SetValue(IsSearchEnabledProperty, value);
    }

    public bool CanViewComments
    {
        get => GetValue(CanViewCommentsProperty) && _setting.NotClearMode;
        set => SetValue(CanViewCommentsProperty, value);
    }

    public bool IsMySongList
    {
        get => GetValue(IsMySongListProperty);
        set => SetValue(IsMySongListProperty, value);
    }

    public bool GreedyLoad
    {
        get => GetValue(GreedyLoadProperty);
        set => SetValue(GreedyLoadProperty, value);
    }

    public string LoadingText
    {
        get => GetValue(LoadingTextProperty);
        set => SetValue(LoadingTextProperty, value);
    }

    public string EmptyText
    {
        get => GetValue(EmptyTextProperty);
        set => SetValue(EmptyTextProperty, value);
    }

    public LoadState? ContainerLoad
    {
        get => GetValue(ContainerLoadProperty);
        set => SetValue(ContainerLoadProperty, value);
    }

    public SongListQueueScope QueueScope
    {
        get => GetValue(QueueScopeProperty);
        set => SetValue(QueueScopeProperty, value);
    }

    public IList? ExtraItemActions
    {
        get => GetValue(ExtraItemActionsProperty);
        set => SetValue(ExtraItemActionsProperty, value);
    }

    public IList? ExtraSelectionActions
    {
        get => GetValue(ExtraSelectionActionsProperty);
        set => SetValue(ExtraSelectionActionsProperty, value);
    }

    public IReadOnlyList<SingleSongBase> LoadedProviderSongs =>
        Rows.Select(row => row.AsPlayableSong).OfType<SingleSongBase>().ToArray();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == ContainerProperty)
            OnContainerChanged();
        else if (change.Property == ListHeaderProperty)
            UpdateListHeader(change.NewValue);
        else if (change.Property == GreedyLoadProperty)
            RestartEagerLoading();
        else if (change.Property == LoadingTextProperty || change.Property == EmptyTextProperty)
            UpdateLoadingState();
        else if (change.Property == ContainerLoadProperty)
            OnContainerLoadChanged(change.OldValue as LoadState);
    }

    public Task LoadMoreAsync() =>
        State.CanRetry ? RetryLoadAsync() : LoadNextPageAsync();

    public async Task PlayAllAsync()
    {
        if (BuildMusicResource(Container) is { } resource &&
            Ioc.Default.GetService<IAppRouteNavigator>() is { } navigator)
        {
            await navigator.PlayAsync(resource);
            return;
        }

        var songs = LoadedProviderSongs.ToList();
        if (songs.Count == 0 || !_restriction.Allows(PlaybackRequest.PlayItems, songs)) return;

        await _control.StopAsync();
        await _control.ClearQueueAsync();
        await _playCore.InsertSongRangeAsync(songs);
        await _control.MoveNextAndPlayAsync(true);
    }

    public async Task AddAllToPlaylistAsync()
    {
        if (BuildMusicResource(Container) is { } resource &&
            Ioc.Default.GetService<IAppRouteNavigator>() is { } navigator)
        {
            await navigator.AppendAsync(resource);
            return;
        }

        var songs = LoadedProviderSongs.ToList();
        if (songs.Count > 0 && _restriction.Allows(PlaybackRequest.PlayItems, songs))
            await _playCore.InsertSongRangeAsync(songs);
    }

    public void DownloadAllLoaded()
    {
        var songs = LoadedProviderSongs.ToList();
        if (songs.Count > 0)
            DownloadManager.AddDownload(songs);
    }

    private void OnContainerChanged()
    {
        if (_isReleased) return;

        if (Container is not null)
        {
            StartLoadForContainer();
            return;
        }

        StopEagerLoading();
        _isRowsLoadSuperseded = _rows.IsLoading;
        _rowsSource.Reset(null);
        _rows.Clear();
        State.IsGrouped = false;
        UpdateItemsSource();
        State.Load.Cancel();
        State.MoreLoad.Cancel();
    }

    private void Load_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(LoadState.Phase))
            UpdateLoadingState();
    }

    private void OnContainerLoadChanged(LoadState? previous)
    {
        if (previous is not null && ReferenceEquals(previous, _subscribedContainerLoad))
            DetachContainerLoad();

        if (_isViewLoaded)
            AttachContainerLoad();
        UpdateLoadingState();
    }

    private void AttachContainerLoad()
    {
        if (_isReleased || ReferenceEquals(_subscribedContainerLoad, ContainerLoad))
            return;

        DetachContainerLoad();
        _subscribedContainerLoad = ContainerLoad;
        if (_subscribedContainerLoad is not null)
            _subscribedContainerLoad.PropertyChanged += Load_PropertyChanged;
    }

    private void DetachContainerLoad()
    {
        if (_subscribedContainerLoad is null)
            return;

        _subscribedContainerLoad.PropertyChanged -= Load_PropertyChanged;
        _subscribedContainerLoad = null;
    }

    private void UpdateLoadingState()
    {
        if (LoadingPanel is null || _isReleased) return;
        State.Load.LoadingText = LoadingText;
        State.Load.EmptyText = EmptyText;
        State.ActiveLoad = ContainerLoad is { IsVisible: true } containerLoad ? containerLoad : State.Load;
    }

    private void ContainerItemsView_Loaded(object? sender, RoutedEventArgs e)
    {
        if (_isReleased) return;
        _isViewLoaded = true;
        AttachStateChanged();
        State.MultiSelect = false;
        AttachContainerLoad();
        UpdateLoadingState();
        if (Rows.Count == 0 && _rows.HasMoreItems && !_rows.IsLoading)
            LoadFirstPageAsync().SafeFireAndForget();
        RestartEagerLoading();
    }

    private void ContainerItemsView_Unloaded(object? sender, RoutedEventArgs e)
    {
        _isViewLoaded = false;
        StopEagerLoading();
        DetachStateChanged();
        DetachContainerLoad();
    }

    private void UpdateListHeader(object? header)
    {
        if (HeaderPanel is null || HeaderContentControl is null)
            return;

        HeaderPanel.Margin = header is not null || IsSearchEnabled
            ? new Thickness(0, 0, 0, 16)
            : new Thickness(0);

        HeaderContentControl.Content = header;
    }

    private void StartLoadForContainer()
    {
        StopEagerLoading();
        _isRowsLoadSuperseded = _rows.IsLoading;
        var source = ContainerIncrementalPageSource.Create(Container, DefaultPageSize);
        var mappedSource = source is null
            ? null
            : new MappingIncrementalSource<ProvidableItemBase, ProvidableItemRowViewModel>(
                source,
                (item, index, cancellationToken) =>
                    _displayResolver.CreateRowAsync(item, index, cancellationToken));
        _rowsSource.Reset(mappedSource);
        _rows.Clear();
        State.IsGrouped = ShouldGroupByDisc();
        UpdateItemsSource();
        QueueScope = BuildQueueScope(Container);
        LoadFirstPageAsync().SafeFireAndForget();
    }

    private async Task LoadFirstPageAsync()
    {
        if (_isReleased || Container is null) return;
        await _rows.RefreshAsync();
        if (!_isReleased)
            RestartEagerLoading();
    }

    private async Task LoadNextPageAsync()
    {
        if (_isReleased || Container is null || _rows.IsLoading || !_rows.HasMoreItems) return;
        await _rows.LoadMoreItemsAsync(DefaultPageSize);
    }

    private async Task RetryLoadAsync()
    {
        if (_isReleased || _rows.IsLoading) return;
        await _rows.RetryAsync();
        RestartEagerLoading();
    }

    private void RowsLoadingStarted()
    {
        State.CanRetry = false;
        _rowsCountAtLoadStart = Rows.Count;
        _isRowsLoadSuperseded = false;
        if (Rows.Count == 0)
        {
            State.MoreLoad.Cancel();
            _rowsAttempt = State.Load.Begin(RetryLoadAsync, out _);
        }
        else
        {
            _moreAttempt = State.MoreLoad.Begin(RetryLoadAsync, out _);
        }

        SyncLoadState();
    }

    private void RowsLoadCompleted()
    {
        SyncLoadState();
        if (_isRowsLoadSuperseded) return;

        UpdateCurrentItem(_state.NowPlayingProviderItem, _rowsCountAtLoadStart);
        State.MoreLoad.Complete(_moreAttempt, true);
        if (!State.Load.IsLoading) return;

        State.Load.Complete(_rowsAttempt, Rows.Count > 0);
    }

    private void RowsLoadFailed(Exception exception)
    {
        State.CanRetry = true;
        if (Rows.Count == 0)
            State.Load.Fail(_rowsAttempt, exception);
        else
            State.MoreLoad.Fail(_moreAttempt, exception);
    }

    private void SyncLoadState()
    {
        State.IsLoading = _rows.IsLoading;
        State.HasMore = _rows.HasMoreItems;
    }

    private void RefreshVisibleRows()
    {
        var filterText = FilterBox?.Text ?? string.Empty;
        State.ApplyFilter(filterText);
    }

    private void UpdateItemsSource()
    {
        State.ActiveItemsSource = AlbumTrackListSource.Resolve(State);
    }

    private bool ShouldGroupByDisc() =>
        Container?.TypeId == _knownTypeIds.AlbumTypeId;

    private void UpdateCurrentItem(SingleSongBase? providerItem, int startIndex = 0)
    {
        for (var i = startIndex; i < Rows.Count; i++)
        {
            var row = Rows[i];
            row.IsCurrent = providerItem is not null
                            && row.Item.ProviderId == providerItem.ProviderId
                            && row.Item.TypeId == providerItem.TypeId
                            && row.Item.ActualId == providerItem.ActualId;
        }
    }

    private void FilterBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            RefreshVisibleRows();
    }

    private void LoadMoreButton_Click(object? sender, RoutedEventArgs e) =>
        LoadMoreAsync().SafeFireAndForget();

    private void ListScrollViewer_ScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_isReleased
            || !_isViewLoaded
            || Container is null
            || ListScrollViewer.Extent.Height <= 0
            || !string.IsNullOrWhiteSpace(FilterBox?.Text)
            || !_rows.HasMoreItems
            || _rows.IsLoading)
            return;

        var remaining = ListScrollViewer.Extent.Height - ListScrollViewer.Viewport.Height - ListScrollViewer.Offset.Y;
        if (remaining <= 240)
            LoadNextPageAsync().SafeFireAndForget();
    }

    private async void ItemList_Tapped(object? sender, TappedEventArgs e)
    {
        if (ItemList.SelectionMode == SelectionMode.Multiple) return;
        if (FindRowFromSource(e.Source) is not { } row) return;

        if (row.AsPlayableSong is not null)
        {
            if (!row.IsAvailable)
            {
                _notification.ShowMessage("项目不可用", $"{row.Title} 当前不可用");
                return;
            }

            ItemList.SelectedItem = row;
            if (_isPlayingClickedRow)
            {
                _queuedClick = row;
                return;
            }

            await PlayClickedRowAsync(row);
            return;
        }

        if (TryBuildRoute(row) is { } route &&
            Ioc.Default.GetService<IAppRouteNavigator>() is { } navigator)
            await navigator.NavigateAsync(route);
    }

    private async Task PlayClickedRowAsync(ProvidableItemRowViewModel row)
    {
        while (row.AsPlayableSong is { } clickedSong)
        {
            _isPlayingClickedRow = true;
            try
            {
                await _queueBuilder.BuildAndPlayAsync(
                    clickedSong,
                    GetEffectiveQueueScope(),
                    VisibleRows.Select(visibleRow => visibleRow.AsPlayableSong).OfType<SingleSongBase>().ToList());
            }
            catch (Exception ex)
            {
                _notification.ShowFailure($"播放失败：{row.Title}", ex);
            }
            finally
            {
                _isPlayingClickedRow = false;
            }

            if (_queuedClick is not { } queued) return;
            _queuedClick = null;
            if (ReferenceEquals(queued, row)) return;
            row = queued;
        }
    }

    private void Row_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.GetCurrentPoint(this).Properties.IsRightButtonPressed &&
            sender is Control { DataContext: ProvidableItemRowViewModel row })
            _contextRow = row;
    }

    private void More_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { DataContext: ProvidableItemRowViewModel row } anchor)
        {
            _contextRow = row;
            ItemList.ContextFlyout?.ShowAt(anchor);
        }
    }

    private static ProvidableItemRowViewModel? FindRowFromSource(object? source)
    {
        if (source is not Visual visual) return null;
        foreach (var ancestor in visual.GetSelfAndVisualAncestors())
        {
            if (ancestor is Button) return null;
            if (ancestor is Control { DataContext: ProvidableItemRowViewModel row })
                return row;
        }

        return null;
    }

    private void RowMenu_Closed(object? sender, EventArgs e) => _contextRow = null;

    private void ContextFlyout_Opening(object? sender, EventArgs e)
    {
        if (_contextRow is not { } row) return;

        FlyoutItemPlay.IsVisible = CanPlay(row);
        FlyoutItemEnqueue.IsVisible = row.AsPlayableSong is not null;
        FlyoutItemNavigate.IsVisible = TryBuildRoute(row) is not null;
        FlyoutItemCreators.IsVisible = row.CanOpenCreators;
        FlyoutItemAlbum.IsVisible = row.Album is not null;
        FlyoutItemComments.IsVisible = row.CanOpenComments;
        FlyoutItemDownload.IsVisible = row.CanDownload;
        FlyoutItemRichMedia.IsVisible = row.CanOpenRichMedia;
        FlyoutItemAddToSongList.Tag = Container is NeteasePersonalFMContainer
            ? null : SongPlaylistMenu.GetSongId(row.AsPlayableSong);
        FlyoutItemAddToSongList.IsVisible = FlyoutItemAddToSongList.Tag is string;

        if (sender is MenuFlyout flyout)
        {
            RemoveInjectedActions(flyout);
            if (ExtraItemActions is not null)
                foreach (var action in ExtraItemActions.OfType<ProvidableItemAction>())
                {
                    if (action.CanExecute is not null && !action.CanExecute(row))
                        continue;

                    var item = new MenuItem { Header = action.Text, Tag = action };
                    item.Click += async (_, _) => await action.ExecuteAsync(row);
                    flyout.Items.Add(item);
                }

            var selectedRows = GetSelectedRows();
            if (ExtraSelectionActions is not null && selectedRows.Count > 0)
                foreach (var action in ExtraSelectionActions.OfType<ProvidableSelectionAction>())
                {
                    if (action.CanExecute is not null && !action.CanExecute(selectedRows))
                        continue;

                    var item = new MenuItem { Header = action.Text, Tag = action };
                    item.Click += async (_, _) => await action.ExecuteAsync(selectedRows);
                    flyout.Items.Add(item);
                }
        }
    }

    private static void RemoveInjectedActions(MenuFlyout flyout)
    {
        for (var i = flyout.Items.Count - 1; i >= 0; i--)
            if (flyout.Items[i] is MenuItem { Tag: ProvidableItemAction or ProvidableSelectionAction })
                flyout.Items.RemoveAt(i);
    }

    private async void FlyoutItemPlay_Click(object? sender, RoutedEventArgs e)
    {
        if (_contextRow is not { } row) return;
        if (row.AsPlayableSong is { } song)
        {
            if (!_restriction.Allows(PlaybackRequest.PlayItems, song)) return;
            await _playCore.InsertSongAsync(song);
            await _playCore.MovePointerToAsync(song);
            if (_playCore.CurrentSong is { } currentSong)
                await _control.LoadAndPlayAsync(currentSong, removeCurrentSongs: false);
            return;
        }

        if (TryBuildMusicResource(row) is { } resource &&
            Ioc.Default.GetService<IAppRouteNavigator>() is { } navigator)
            await navigator.PlayAsync(resource);
    }

    private void FlyoutItemEnqueue_Click(object? sender, RoutedEventArgs e)
    {
        var songs = GetSelectedRows().Select(row => row.AsPlayableSong).OfType<SingleSongBase>().ToList();
        if (songs.Count == 0 || !_restriction.Allows(PlaybackRequest.PlayItems, songs)) return;

        _ = _playCore.InsertSongRangeAsync(songs, _state.NowPlayingIndex + 1);
        if (_state.ActiveStrategyId == "shn")
            _ = _playCore.ReRandomAsync();
    }

    private async void FlyoutItemNavigate_Click(object? sender, RoutedEventArgs e)
    {
        if (_contextRow is { } row && TryBuildRoute(row) is { } route &&
            Ioc.Default.GetService<IAppRouteNavigator>() is { } navigator)
            await navigator.NavigateAsync(route);
    }

    private async void FlyoutItemCreators_Click(object? sender, RoutedEventArgs e)
    {
        if (_contextRow is not { } row || row.Creators.Count == 0) return;
        if (row.Creators.Count > 1)
            await new ArtistSelectDialog([.. row.Creators]).ShowAsync();
        else if (row.Creators[0].ActualId is { Length: > 0 } artistId &&
                 Ioc.Default.GetService<IAppRouteNavigator>() is { } navigator)
            await navigator.NavigateAsync(new AppRoute.Artist(artistId));
    }

    private void FlyoutItemAlbum_Click(object? sender, RoutedEventArgs e)
    {
        if (_contextRow is { } row && row.Album?.ActualId is { Length: > 0 } albumId &&
            Ioc.Default.GetService<IAppRouteNavigator>() is { } navigator)
            _ = navigator.NavigateAsync(new AppRoute.Album(albumId));
    }

    private void FlyoutItemComments_Click(object? sender, RoutedEventArgs e)
    {
        if (_contextRow is not { } row ||
            Ioc.Default.GetService<IAppRouteNavigator>() is not { } navigator) return;
        var target = row.TypeId == _knownTypeIds.PlaylistTypeId
            ? CommentTarget.Playlist(row.ActualId)
            : row.TypeId == _knownTypeIds.RichMediaTypeId
                ? CommentTarget.MV(row.ActualId)
                : CommentTarget.Song(row.ActualId);
        _ = navigator.NavigateAsync(new AppRoute.Comments(target));
    }

    private void FlyoutItemDownload_Click(object? sender, RoutedEventArgs e)
    {
        var songs = GetSelectedRows().Select(row => row.AsPlayableSong).OfType<SingleSongBase>().ToList();
        if (songs.Count > 0)
            DownloadManager.AddDownload(songs);
    }

    private void FlyoutItemRichMedia_Click(object? sender, RoutedEventArgs e)
    {
        // Built-in MV playback removed per migration scope.
    }

    private async void FlyoutItemAddToSongList_Click(object? sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string songId })
            await new SongListSelect(songId).ShowAsync();
    }

    private void FocusingCurrent_Click(object? sender, RoutedEventArgs e)
    {
        var providerItem = _state.NowPlayingProviderItem;
        if (providerItem is null) return;
        var row = VisibleRows.FirstOrDefault(row =>
            row.Item.ProviderId == providerItem.ProviderId
            && row.Item.TypeId == providerItem.TypeId
            && row.Item.ActualId == providerItem.ActualId);
        if (row is not null)
            ItemList.ScrollIntoView(row);
    }

    private void CommentsToolbarButton_Click(object? sender, RoutedEventArgs e)
    {
        if (Container?.ActualId is { Length: > 0 } id &&
            Ioc.Default.GetService<IAppRouteNavigator>() is { } navigator)
            _ = navigator.NavigateAsync(new AppRoute.Comments(CommentTarget.Playlist(id)));
    }

    private SongListQueueScope GetEffectiveQueueScope() =>
        ResolveEffectiveQueueScope(QueueScope, FilterBox?.Text);

    internal static SongListQueueScope ResolveEffectiveQueueScope(
        SongListQueueScope queueScope,
        string? filterText) =>
        string.IsNullOrWhiteSpace(filterText) ? queueScope : SongListQueueScope.Visible;

    private bool CanPlay(ProvidableItemRowViewModel row) =>
        row.AsPlayableSong is not null || TryBuildMusicResource(row) is not null;

    private AppRoute? TryBuildRoute(ProvidableItemRowViewModel row)
    {
        if (string.IsNullOrWhiteSpace(row.ActualId)) return null;

        if (row.TypeId == _knownTypeIds.SingleSongTypeId) return new AppRoute.Song(row.ActualId);
        if (row.TypeId == _knownTypeIds.AlbumTypeId) return new AppRoute.Album(row.ActualId);
        if (row.TypeId == _knownTypeIds.ArtistTypeId) return new AppRoute.Artist(row.ActualId);
        if (row.TypeId == _knownTypeIds.PlaylistTypeId) return new AppRoute.Playlist(row.ActualId);
        if (row.TypeId == _knownTypeIds.UserTypeId) return new AppRoute.Me(row.ActualId);
        if (_knownTypeIds.RichMediaTypeId is not null && row.TypeId == _knownTypeIds.RichMediaTypeId)
            return new AppRoute.MV(row.ActualId);
        if (_knownTypeIds.RadioChannelTypeId is not null && row.TypeId == _knownTypeIds.RadioChannelTypeId)
            return new AppRoute.Radio(row.ActualId);

        return null;
    }

    private MusicResource? TryBuildMusicResource(ProvidableItemRowViewModel row)
    {
        if (string.IsNullOrWhiteSpace(row.ActualId)) return null;

        if (row.TypeId == _knownTypeIds.SingleSongTypeId) return new MusicResource.Song(row.ActualId);
        if (row.TypeId == _knownTypeIds.AlbumTypeId) return new MusicResource.Album(row.ActualId);
        if (row.TypeId == _knownTypeIds.ArtistTypeId) return new MusicResource.Artist(row.ActualId);
        if (row.TypeId == _knownTypeIds.PlaylistTypeId) return new MusicResource.Playlist(row.ActualId);
        if (_knownTypeIds.RadioChannelTypeId is not null && row.TypeId == _knownTypeIds.RadioChannelTypeId)
            return new MusicResource.Radio(row.ActualId);

        return null;
    }

    private SongListQueueScope BuildQueueScope(ContainerBase? container)
    {
        if (container is null || string.IsNullOrWhiteSpace(container.ActualId))
            return SongListQueueScope.Visible;

        if (container.TypeId == _knownTypeIds.AlbumTypeId) return SongListQueueScope.Album(container.ActualId);
        if (container.TypeId == _knownTypeIds.PlaylistTypeId) return SongListQueueScope.Playlist(container.ActualId);
        if (_knownTypeIds.RadioChannelTypeId is not null && container.TypeId == _knownTypeIds.RadioChannelTypeId)
            return SongListQueueScope.Radio(container.ActualId);
        if (container.TypeId == DailyRecommendContainerTypeId)
            return SongListQueueScope.DailyRecommend(container.ActualId);

        return SongListQueueScope.Visible;
    }

    private MusicResource? BuildMusicResource(ContainerBase? container)
    {
        if (container is null || string.IsNullOrWhiteSpace(container.ActualId)) return null;

        if (container.TypeId == _knownTypeIds.AlbumTypeId) return new MusicResource.Album(container.ActualId);
        if (container.TypeId == _knownTypeIds.PlaylistTypeId) return new MusicResource.Playlist(container.ActualId);
        if (_knownTypeIds.RadioChannelTypeId is not null && container.TypeId == _knownTypeIds.RadioChannelTypeId)
            return new MusicResource.Radio(container.ActualId);
        if (container.TypeId == DailyRecommendContainerTypeId)
            return new MusicResource.DailyRecommend(container.ActualId);

        return null;
    }

    private void RestartEagerLoading()
    {
        StopEagerLoading();
        if (_isReleased || !GreedyLoad || !_rows.HasMoreItems || State.CanRetry) return;

        _eagerLoadCts = new CancellationTokenSource();
        RunEagerLoadingAsync(_eagerLoadCts.Token).SafeFireAndForget();
    }

    private async Task RunEagerLoadingAsync(CancellationToken cancellationToken)
    {
        try
        {
            while (!_isReleased && GreedyLoad && _rows.HasMoreItems && !State.CanRetry)
            {
                await Task.Delay(TimeSpan.FromSeconds(3), cancellationToken);
                if (_isReleased) return;
                await _rows.LoadMoreItemsAsync(DefaultPageSize);
                if (_isReleased || State.CanRetry) return;
            }
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void StopEagerLoading()
    {
        _eagerLoadCts?.Cancel();
        _eagerLoadCts?.Dispose();
        _eagerLoadCts = null;
    }

    private void OnPlaybackStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(PlaybackStateService.NowPlayingProviderItem))
            _taskRunner.Forget(
                this.RunOnUIThreadAsync(() => UpdateCurrentItem(_state.NowPlayingProviderItem)),
                "update current container item");
    }

    private void AttachStateChanged()
    {
        if (_isStateSubscribed) return;
        _state.PropertyChanged += OnPlaybackStatePropertyChanged;
        _isStateSubscribed = true;
    }

    private void DetachStateChanged()
    {
        if (!_isStateSubscribed) return;
        _state.PropertyChanged -= OnPlaybackStatePropertyChanged;
        _isStateSubscribed = false;
    }

    public void ReleaseResources()
    {
        if (_isReleased) return;

        _isReleased = true;
        StopEagerLoading();
        DetachStateChanged();
        DetachContainerLoad();
        ContainerLoad?.Cancel();
        State.Load.PropertyChanged -= Load_PropertyChanged;
        _rowsSource.Dispose();

        _rows.OnStartLoading = null;
        _rows.OnEndLoading = null;
        _rows.OnError = null;

        _queuedClick = null;
        State.ActiveItemsSource = null;
        ItemList.ItemsSource = null;
        HeaderContentControl.Content = null;
        ListHeader = null;
        Footer = null;
        Container = null;
        ExtraItemActions = null;
        ExtraSelectionActions = null;

        _rows.Clear();
        GroupedItems.Clear();
        State.Dispose();
    }

    private List<ProvidableItemRowViewModel> GetSelectedRows()
    {
        if (_contextRow is not { } row) return [];
        if (ItemList.SelectionMode != SelectionMode.Multiple ||
            ItemList.SelectedItems is null ||
            !ItemList.SelectedItems.Contains(row))
            return [row];
        return ItemList.SelectedItems.OfType<ProvidableItemRowViewModel>().ToList();
    }

    public static IBrush GetBrush(bool isAvailable)
    {
        if (!isAvailable)
            return new SolidColorBrush(Color.FromArgb(255, 128, 128, 128));

        if (Avalonia.Application.Current?.TryGetResource("TextFillColorPrimaryBrush", null, out var res) == true &&
            res is IBrush brush)
            return brush;

        return Brushes.Gray;
    }
}
