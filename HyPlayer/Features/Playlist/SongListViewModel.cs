using System;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using AsyncAwaitBestPractices;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using HyPlayer.Application.Loading;
using HyPlayer.Application.Navigation;
using HyPlayer.Application.Notifications;
using HyPlayer.Application.State;
using HyPlayer.Domain.Comments;
using HyPlayer.Domain.Navigation;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Netease.Legacy;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.Platform.Storage.Cache;
using HyPlayer.PlayCore.Abstraction.Interfaces.ProvidableItem;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;
using ColorHelper = HyPlayer.Platform.Imaging.ColorHelper;

namespace HyPlayer.Features.Playlist;

public partial class SongListViewModel : ObservableObject, IDisposable
{
    private readonly IProvidableItemProvidable _itemProvider;
    private readonly IProviderKnownTypeIds _knownTypeIds;
    private readonly IContainerItemManagementProvidable _containerItemManagement;
    private readonly ApiSettings _apiSettings;
    private readonly UISettings _uiSettings;
    private readonly INotificationService _notification;
    private readonly IAppRouteNavigator _navigator;
    private readonly IUserLibraryStateService _userLibraryState;
    private readonly HttpClient _httpClient;

    public SongListViewModel(
        IProvidableItemProvidable itemProvider,
        IProviderKnownTypeIds knownTypeIds,
        IContainerItemManagementProvidable containerItemManagement,
        ApiSettings apiSettings,
        UISettings uiSettings,
        INotificationService notification,
        IAppRouteNavigator navigator,
        IUserLibraryStateService userLibraryState,
        HttpClient httpClient,
        ILoadEnvironment loadEnvironment)
    {
        PageLoad = new LoadState("歌单", loadEnvironment) { EmptyText = "没有找到这个歌单" };
        _itemProvider = itemProvider;
        _knownTypeIds = knownTypeIds;
        _containerItemManagement = containerItemManagement;
        _apiSettings = apiSettings;
        _uiSettings = uiSettings;
        _notification = notification;
        _navigator = navigator;
        _userLibraryState = userLibraryState;
        _httpClient = httpClient;
    }

    public LoadState PageLoad { get; }

    [ObservableProperty] public partial ContainerBase? PlayList { get; set; }

    [ObservableProperty] public partial bool IsDailyRecommend { get; set; }

    [ObservableProperty] public partial bool IntelligenceModeVisible { get; set; }

    [ObservableProperty] public partial bool IsMySongList { get; set; }

    [ObservableProperty] public partial bool GreedyLoad { get; set; }

    [ObservableProperty] public partial string DescriptionBoxContent { get; set; } = string.Empty;

    [ObservableProperty] public partial string CreatorName { get; set; } = string.Empty;

    [ObservableProperty] public partial string? CreatorId { get; set; }

    [ObservableProperty] public partial bool Subscribed { get; set; }

    [ObservableProperty] public partial string? UpdateTime { get; set; }

    [ObservableProperty] public partial Uri? CoverUri { get; set; }

    [ObservableProperty] public partial Color AlbumColor { get; set; } = Colors.Transparent;

    private CancellationTokenSource? _albumImageCancellationTokenSource;
    private bool _disposed;
    private Task? _loadAlbumImageTask;
    private string? _loadedAlbumImageUrl;
    private bool _loadedDailyRecommend;
    private bool _loadedPlaylistDetail;
    private string? _loadedPlaylistId;

    private ContainerBase? _playlistContainer;
    private ContainerBase? _deferredContainer;

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        PageLoad.Cancel();
        CancelAlbumImageLoad();
        _playlistContainer = null;
        _deferredContainer = null;
        PlayList = null;
    }

    public Task LoadPageData(ContainerBase playlist)
    {
        _playlistContainer = playlist;
        _deferredContainer = playlist;
        if (!IsDailyRecommend)
            PlayList = playlist;
        return LoadPageData(playlist.ActualId);
    }

    public Task LoadPageData(string playlistId, bool loadPlaylist = false)
    {
        PageLoad.RequiresAccount = IsDailyRecommend;
        return PageLoad.RunAsync(async cancellationToken =>
        {
            await LoadPageDataCore(playlistId, loadPlaylist, cancellationToken);
            return PlayList is not null;
        });
    }

    private async Task LoadPageDataCore(string playlistId, bool loadPlaylist, CancellationToken cancellationToken)
    {
        var playlistChanged = !string.Equals(_loadedPlaylistId, playlistId, StringComparison.Ordinal)
                              || _loadedDailyRecommend != IsDailyRecommend;
        if (playlistChanged)
        {
            _playlistContainer = null;
            CancelAlbumImageLoad();
            _loadedAlbumImageUrl = null;
            _loadedPlaylistDetail = false;
            _loadedDailyRecommend = false;
            IntelligenceModeVisible = false;
        }

        _loadedPlaylistId = playlistId;

        if (loadPlaylist && (playlistChanged || PlayList?.ActualId != playlistId ||
                             _playlistContainer?.ActualId != playlistId))
        {
            var loaded = await LoadProviderPlaylistAsync(playlistId, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            _playlistContainer = loaded;
            if (_playlistContainer is null)
                return;

            PlayList = _playlistContainer;
            _loadedPlaylistDetail = false;
        }

        await LoadPlayListItems();
        cancellationToken.ThrowIfCancellationRequested();
        if (PlayList is null) return;

        DescriptionBoxContent = PlayList is IHasDescription descriptionProvider
            ? descriptionProvider.Description ?? string.Empty
            : string.Empty;
        await LoadCreatorAsync(PlayList);
        cancellationToken.ThrowIfCancellationRequested();
        Subscribed = PlayList is IHasLibraryState { IsInCurrentUserLibrary: true };
        IsMySongList = PlayList is IHasLibraryState { IsOwnedByCurrentUser: true };
        GreedyLoad = _apiSettings.GreedilyLoadPlayContainerItems;
        var cover = _uiSettings.NoImage ? null : await GetCoverUriAsync(PlayList);
        cancellationToken.ThrowIfCancellationRequested();
        CoverUri = cover;
        StartAlbumImageLoad();
        UpdateTime = string.Empty;
        _loadedDailyRecommend = IsDailyRecommend;
    }

    public Task LoadPlayListItems()
    {
        if (_loadedPlaylistDetail)
            return Task.CompletedTask;

        _playlistContainer ??= PlayList ?? _deferredContainer;
        if (_playlistContainer is null)
            return Task.CompletedTask;

        PlayList = _playlistContainer;
        if (IsLikedMusicPlaylist(_playlistContainer))
            IntelligenceModeVisible = true;

        _loadedPlaylistDetail = true;
        return Task.CompletedTask;
    }

    private bool IsLikedMusicPlaylist(ContainerBase playlist) =>
        _userLibraryState.IsLikedSongsPlaylist(playlist.ActualId);

    public async Task LoadAlbumImage(CancellationToken cancellationToken)
    {
        if (CoverUri is not { IsAbsoluteUri: true } coverUri ||
            (coverUri.Scheme != Uri.UriSchemeHttp && coverUri.Scheme != Uri.UriSchemeHttps)) return;
        try
        {
            using var result = await _httpClient.GetAsync(coverUri, cancellationToken);
            if (result.IsSuccessStatusCode)
            {
                await using var responseStream = await result.Content.ReadAsStreamAsync(cancellationToken);
                using var ms = new MemoryStream();
                await responseStream.CopyToAsync(ms, cancellationToken);
                ms.Position = 0;
                var imageMainColor =
                    await ColorHelper.ExtractThemeColorFromStream(ms, _uiSettings.ColorGeneratorType);
                cancellationToken.ThrowIfCancellationRequested();
                AlbumColor = imageMainColor;
            }
        }
        catch
        {
        }
    }

    private void StartAlbumImageLoad()
    {
        if (_disposed)
            return;

        var coverUrl = CoverUri?.ToString();
        if (string.Equals(_loadedAlbumImageUrl, coverUrl, StringComparison.Ordinal) &&
            _loadAlbumImageTask is { IsCompleted: false })
            return;

        if (string.Equals(_loadedAlbumImageUrl, coverUrl, StringComparison.Ordinal) &&
            _loadAlbumImageTask is { IsCompletedSuccessfully: true })
            return;

        CancelAlbumImageLoad();
        _loadedAlbumImageUrl = coverUrl;
        _albumImageCancellationTokenSource = new CancellationTokenSource();
        _loadAlbumImageTask = LoadAlbumImage(_albumImageCancellationTokenSource.Token);
        _loadAlbumImageTask.SafeFireAndForget();
    }

    private void CancelAlbumImageLoad()
    {
        _albumImageCancellationTokenSource?.Cancel();
        _albumImageCancellationTokenSource?.Dispose();
        _albumImageCancellationTokenSource = null;
        _loadAlbumImageTask = null;
    }

    [RelayCommand]
    private void NavigateToComments()
    {
        if (PlayList?.ActualId is { Length: > 0 } playlistId)
            _ = _navigator.NavigateAsync(new AppRoute.Comments(CommentTarget.Playlist(playlistId)));
    }

    public async Task<bool> ReloadFromProviderAsync()
    {
        if (_disposed || PlayList is null) return false;
        var playlistId = PlayList.ActualId;
        await SimpleCacher.ResetCacheAsync(CacheType.PlaylistTracks, playlistId);
        await SimpleCacher.ResetCacheAsync(CacheType.PlaylistTracksDetail, playlistId, true);
        await SimpleCacher.ResetCacheAsync(CacheType.PlaylistDetail, playlistId);

        var playlist = await LoadProviderPlaylistAsync(playlistId);
        if (_disposed || playlist is null)
            return false;

        _playlistContainer = playlist;
        _loadedPlaylistDetail = false;
        PlayList = playlist;
        await LoadPageData(playlistId);
        return true;
    }

    public async Task ResetCacheAsync()
    {
        try
        {
            if (await ReloadFromProviderAsync())
                _notification.ShowMessage("清除缓存成功", "已从网络重新加载当前歌单");
            else
                _notification.ShowMessage("刷新歌单失败", "服务端未返回歌单信息");
        }
        catch (Exception ex)
        {
            _notification.ShowFailure("刷新歌单失败", ex);
        }
    }

    [RelayCommand]
    private void EnterIntelligencePlay()
    {
        if (PlayList?.ActualId is { Length: > 0 } id)
            Api.EnterIntelligencePlay(id).SafeFireAndForget();
    }

    [RelayCommand]
    private async Task LikePlaylist()
    {
        if (PlayList is null) return;
        try
        {
            if (Subscribed)
            {
                await _containerItemManagement.RemoveItemFromContainerAsync(PlayList.TypeId, PlayList.ActualId);
                Subscribed = false;
            }
            else
            {
                _notification.ShowMessage("暂不支持收藏", "当前抽象只支持从集合中移出项目");
            }
        }
        catch (Exception ex)
        {
            _notification.ShowFailure("操作失败", ex);
        }
    }

    [RelayCommand]
    private void NavigateToAuthor()
    {
        if (!string.IsNullOrWhiteSpace(CreatorId))
            _ = _navigator.NavigateAsync(new AppRoute.Me(CreatorId));
    }

    private async Task<ContainerBase?> LoadProviderPlaylistAsync(string playlistId,
        CancellationToken cancellationToken = default)
    {
        return await LoadRequestProbe.GuardAsync(
            () => _itemProvider.GetProvidableItemByIdAsync(_knownTypeIds.PlaylistTypeId + playlistId,
                cancellationToken),
            static item => item is not ContainerBase) as ContainerBase;
    }

    private async Task LoadCreatorAsync(ContainerBase container)
    {
        var creators = container is IHasCreators creatorsProvider ? await creatorsProvider.GetCreatorsAsync() : null;
        var creator = creators?.FirstOrDefault();
        CreatorName = creator?.Name ?? string.Empty;
        CreatorId = creator?.ActualId;
    }

    private static async Task<Uri?> GetCoverUriAsync(ContainerBase container)
    {
        if (container is not IHasCover coverProvider)
            return null;

        var cover = await coverProvider.GetCoverAsync(new NeteaseImageResourceQualityTag(300, 300));
        return cover is IResourceResultOf<Uri?> uriResult ? await uriResult.GetResourceAsync() : null;
    }
}
