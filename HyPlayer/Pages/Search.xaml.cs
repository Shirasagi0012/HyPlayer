#region

using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Classes;
using HyPlayer.NeteaseApi;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Recommend;
using HyPlayer.NeteaseApi.Bases;
using HyPlayer.NeteaseApi.Models;
using HyPlayer.Services.Abstractions;
using System;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

#endregion

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace HyPlayer.Pages;

/// <summary>
///     可用于自身或导航至 Frame 内部的空白页。
/// </summary>
public sealed partial class Search : UserControl
{
    private readonly NeteaseCloudMusicApiHandler _api = Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();

    public static readonly StyledProperty<bool> HasNextPageProperty =
        AvaloniaProperty.Register<Search, bool>(nameof(HasNextPage));

    public static readonly StyledProperty<bool> HasPreviousPageProperty =
        AvaloniaProperty.Register<Search, bool>(nameof(HasPreviousPage));

    public ObservableCollection<NCSong> SongResults { get; } = [];
    private int page;
    private string searchText = "";
    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private readonly CancellationToken _cancellationToken;
    private Task? _loadResultTask;

    public Search()
    {
        InitializeComponent();
        _cancellationToken = _cancellationTokenSource.Token;
        HistoryComboBox.ItemsSource = HistoryManagement.GetSearchHistory();
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
        NavigationViewSelector.SelectedItem = NavigationViewSelector.MenuItems[0];
    }

    public bool HasNextPage
    {
        get => (bool)GetValue(HasNextPageProperty);
        set => SetValue(HasNextPageProperty, value);
    }

    public bool HasPreviousPage
    {
        get => (bool)GetValue(HasPreviousPageProperty);
        set => SetValue(HasPreviousPageProperty, value);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        if (e.Parameter is string parameter)
        {
            searchText = parameter;
            _loadResultTask = LoadResult();
        }

        //if (searchText != string.Empty) _ = LoadResult();
    }

    private async void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        if (_loadResultTask is { IsCompleted: false })
        {
            try
            {
                _cancellationTokenSource.Cancel();
                await _loadResultTask;
            }
            catch
            {
                //Ignore
            }
        }

        _cancellationTokenSource.Dispose();
    }

    private async Task LoadResult()
    {
        _cancellationToken.ThrowIfCancellationRequested();
        if (string.IsNullOrEmpty(searchText)) return;
        if (Convert.ToBase64String(searchText.ToByteArrayUtf8()) == "6Ieq5p2A")
        {
            if (TopLevel.GetTopLevel(this)?.Launcher is not { } launcher ||
                !await launcher.LaunchUriAsync(new Uri(@"http://music.163.com/m/topic/18926801")))
            {
                _notification.ShowMessage("无法打开链接", "当前平台未能启动默认浏览器");
            }
            return;
        }

        TBNoRes.IsVisible = false;
        HistoryManagement.AddSearchHistory(searchText);

        SearchResultContainer.ListItems!.Clear();
        SongResults.Clear();
        try
        {
            switch (((FANavigationViewItem)NavigationViewSelector.SelectedItem).Tag?.ToString())
            {
                case "1":
                    await LoadSongResult();
                    break;
                case "10":
                    await LoadAlbumResult();
                    break;
                case "100":
                    await LoadArtistResult();
                    break;
                case "1000":
                    await LoadPlaylistResult();
                    break;
                case "1002":
                    await LoadUserResult();
                    break;
                case "1006":
                    await LoadLyricResult();
                    break;
                case "1009":
                    await LoadRadioResult();
                    break;
            }
        }
        catch (Exception ex)
        {
            if (ex.GetType() != typeof(TaskCanceledException) && ex.GetType() != typeof(OperationCanceledException))
                _notification.ShowMessage(ex.Message, (ex.InnerException ?? new Exception()).Message);
        }
    }

    private async Task LoadSongResult()
    {
        var json = await _api.RequestAsync
        <SearchSongResponse,
            SearchRequest, SearchResponse, ErrorResultBase, SearchActualRequest>(NeteaseApis.SearchApi,
            new SearchRequest()
            {
                Keyword = searchText,
                Type = NeteaseResourceType.Song,
                Limit = 30,
                Offset = page * 30
            }, _cancellationToken);
        var i = 0;
        if (json.IsError)
        {
            _notification.ShowMessage("搜索歌曲时出错", json.Error.Message);
            return;
        }

        if (json.Value?.Result?.Count is null or 0)
        {
            TBNoRes.IsVisible = true;
            return;
        }

        foreach (var songJs in json.Value.Result?.Items ?? [])
        {
            _cancellationToken.ThrowIfCancellationRequested();
            SongResults.Add(songJs.MapNcSong());
            SearchResultContainer.ListItems.Add(
                new SimpleListItem
                {
                    Title = songJs.Name,
                    LineTwo = string.Join(" / ", songJs.Artists?.Select(t => t.Name) ?? []),
                    LineThree = songJs.Album?.Name,
                    LineOne = string.Join(" ", songJs.Translations ?? []) + " / " + string.Join("", songJs.Alias ?? []),
                    ResourceId = "ns" + songJs.Id,
                    CoverLink = songJs.Album?.PictureUrl,
                    Order = i++
                });
            if (json.Value.Result?.Count >= (page + 1) * 30)
                HasNextPage = true;
            else
                HasNextPage = false;
            if (page > 0)
                HasPreviousPage = true;
            else
                HasPreviousPage = false;
        }
    }

    private async Task LoadAlbumResult()
    {
        var json = await _api.RequestAsync
        <SearchAlbumResponse,
            SearchRequest, SearchResponse, ErrorResultBase, SearchActualRequest>(NeteaseApis.SearchApi,
            new SearchRequest()
            {
                Keyword = searchText,
                Type = NeteaseResourceType.Album,
                Limit = 30,
                Offset = page * 30
            }, _cancellationToken);
        var i = 0;
        if (json.IsError)
        {
            _notification.ShowMessage("搜索专辑时出错", json.Error.Message);
            return;
        }

        if (json.Value?.Result?.Count is null or 0)
        {
            TBNoRes.IsVisible = true;
            return;
        }

        foreach (var albumJs in json.Value.Result?.Items ?? [])
        {
            _cancellationToken.ThrowIfCancellationRequested();
            SearchResultContainer.ListItems.Add(
                new SimpleListItem
                {
                    Title = albumJs.Name,
                    LineOne = string.Join(" / ", albumJs.Artists?.Select(t => t.Name) ?? []),
                    LineTwo = string.Join(" / ", albumJs.Alias ?? []),
                    LineThree = $"歌曲数:{albumJs.Size}",
                    ResourceId = "al" + albumJs.Id,
                    CoverLink = albumJs.PictureUrl,
                    Order = i++
                });
        }

        if (json.Value.Result?.Count >= (page + 1) * 30)
            HasNextPage = true;
        else
            HasNextPage = false;

        if (page > 0)
            HasPreviousPage = true;
        else
            HasPreviousPage = false;
    }

    private async Task LoadArtistResult()
    {
        var json = await _api.RequestAsync
        <SearchArtistResponse,
            SearchRequest, SearchResponse, ErrorResultBase, SearchActualRequest>(NeteaseApis.SearchApi,
            new SearchRequest()
            {
                Keyword = searchText,
                Type = NeteaseResourceType.Artist,
                Limit = 30,
                Offset = page * 30
            }, _cancellationToken);
        var i = 0;
        if (json.IsError)
        {
            _notification.ShowMessage("搜索歌手时出错", json.Error.Message);
            return;
        }

        if (json.Value?.Result?.Count is null or 0)
        {
            TBNoRes.IsVisible = true;
            return;
        }

        foreach (var singerjson in json.Value.Result?.Items ?? [])
        {
            _cancellationToken.ThrowIfCancellationRequested();
            SearchResultContainer.ListItems.Add(new SimpleListItem
            {
                Title = singerjson.Name,
                LineOne = singerjson.Translation,
                LineTwo = string.Join("/", singerjson.Alias ?? []),
                LineThree = $"专辑数 {singerjson.AlbumSize} | MV 数 {singerjson.MvSize}",
                ResourceId = "ar" + singerjson.Id,
                CoverLink = singerjson.Img1v1Url,
                Order = i++,
                CanPlay = true
            });
        }

        if (json.Value.Result?.Count >= (page + 1) * 30)
            HasNextPage = true;
        else
            HasNextPage = false;

        if (page > 0)
            HasPreviousPage = true;
        else
            HasPreviousPage = false;
    }

    private async Task LoadPlaylistResult()
    {
        var json = await _api.RequestAsync
        <SearchPlaylistResponse,
            SearchRequest, SearchResponse, ErrorResultBase, SearchActualRequest>(NeteaseApis.SearchApi,
            new SearchRequest()
            {
                Keyword = searchText,
                Type = NeteaseResourceType.Playlist,
                Limit = 30,
                Offset = page * 30
            }, _cancellationToken);
        var i = 0;
        if (json.IsError)
        {
            _notification.ShowMessage("搜索歌单时出错", json.Error.Message);
            return;
        }

        if (json.Value?.Result?.Count is null or 0)
        {
            TBNoRes.IsVisible = true;
            return;
        }

        foreach (var playlistJs in json.Value.Result?.Items ?? [])
        {
            _cancellationToken.ThrowIfCancellationRequested();
            SearchResultContainer.ListItems.Add(
                new SimpleListItem
                {
                    Title = playlistJs.Name,
                    LineOne = playlistJs.Creator?.Nickname,
                    LineTwo = playlistJs.Description,
                    LineThree = $"歌曲数:{playlistJs.TrackCount}",
                    ResourceId = "pl" + playlistJs.Id,
                    CoverLink = playlistJs.CoverUrl,
                    Order = i++
                });
        }

        if (json.Value.Result?.Count >= (page + 1) * 30)
            HasNextPage = true;
        else
            HasNextPage = false;

        if (page > 0)
            HasPreviousPage = true;
        else
            HasPreviousPage = false;
    }

    private async Task LoadUserResult()
    {
        var json = await _api.RequestAsync
        <SearchUserResponse,
            SearchRequest, SearchResponse, ErrorResultBase, SearchActualRequest>(NeteaseApis.SearchApi,
            new SearchRequest()
            {
                Keyword = searchText,
                Type = NeteaseResourceType.User,
                Limit = 30,
                Offset = page * 30
            }, _cancellationToken);
        var i = 0;
        if (json.IsError)
        {
            _notification.ShowMessage("搜索用户时出错", json.Error.Message);
            return;
        }

        if (json.Value?.Result?.Count is null or 0)
        {
            TBNoRes.IsVisible = true;
            return;
        }

        foreach (var userJs in json.Value.Result?.Items ?? [])
        {
            _cancellationToken.ThrowIfCancellationRequested();
            SearchResultContainer.ListItems.Add(
                new SimpleListItem
                {
                    Title = userJs.Nickname,
                    LineOne = userJs.Signature,
                    ResourceId = "us" + userJs.UserId,
                    CoverLink = userJs.AvatarUrl,
                    Order = i++
                });
        }

        if (json.Value.Result?.Count >= (page + 1) * 30)
            HasNextPage = true;
        else
            HasNextPage = false;

        if (page > 0)
            HasPreviousPage = true;
        else
            HasPreviousPage = false;
    }

    private async Task LoadRadioResult()
    {
        var json = await _api.RequestAsync
        <SearchRadioResponse,
            SearchRequest, SearchResponse, ErrorResultBase, SearchActualRequest>(NeteaseApis.SearchApi,
            new SearchRequest()
            {
                Keyword = searchText,
                Type = NeteaseResourceType.RadioChannel,
                Limit = 30,
                Offset = page * 30
            }, _cancellationToken);
        var i = 0;
        if (json.IsError)
        {
            _notification.ShowMessage("搜索电台时出错", json.Error.Message);
            return;
        }

        if (json.Value?.Result?.Count is null or 0)
        {
            TBNoRes.IsVisible = true;
            return;
        }

        foreach (var radioJs in json.Value.Result?.Items ?? [])
        {
            _cancellationToken.ThrowIfCancellationRequested();
            SearchResultContainer.ListItems.Add(
                new SimpleListItem
                {
                    Title = radioJs.Name,
                    LineOne = radioJs.DjData?.Nickname,
                    LineTwo = radioJs.Description,
                    LineThree = $"节目数:{radioJs.ProgramCount}",
                    ResourceId = "rd" + radioJs.Id,
                    CoverLink = radioJs.CoverUrl,
                    Order = i++
                });
        }

        if (json.Value.Result?.Count >= (page + 1) * 30)
            HasNextPage = true;
        else
            HasNextPage = false;

        if (page > 0)
            HasPreviousPage = true;
        else
            HasPreviousPage = false;
    }



    private async Task LoadLyricResult()
    {
        var i = 0;
        var json = await _api.RequestAsync
        <SearchLyricResponse,
            SearchRequest, SearchResponse, ErrorResultBase, SearchActualRequest>(NeteaseApis.SearchApi,
            new SearchRequest()
            {
                Keyword = searchText,
                Type = NeteaseResourceType.Lyric,
                Limit = 30,
                Offset = page * 30
            }, _cancellationToken);
        if (json.IsError)
        {
            _notification.ShowMessage("搜索歌词时出错", json.Error.Message);
            return;
        }

        if (json.Value?.Result?.Count is null or 0)
        {
            TBNoRes.IsVisible = true;
            return;
        }

        foreach (var songJs in json.Value?.Result?.Items ?? [])
        {
            _cancellationToken.ThrowIfCancellationRequested();
            SearchResultContainer.ListItems.Add(
                new SimpleListItem
                {
                    Title = songJs.Name,
                    LineOne = string.Join(" / ", songJs.Artists?.Select(t => t.Name) ?? []),
                    LineTwo = songJs.Lyrics?.First(t => t.Contains("</b>")),
                    LineThree = string.Join("   ", songJs.Lyrics?.ToList() ?? []),
                    ResourceId = "ns" + songJs.Id,
                    CoverLink = songJs.Album?.PictureUrl,
                    Order = i++
                });
        }

        if (json.Value?.Result?.Count >= (page + 1) * 30)
            HasNextPage = true;
        else
            HasNextPage = false;
        if (page > 0)
            HasPreviousPage = true;
        else
            HasPreviousPage = false;
    }

    private void PrevPage_OnClick(object? sender, RoutedEventArgs e)
    {
        page--;
        _loadResultTask = LoadResult();
    }

    private void NextPage_OnClickPage_OnClick(object? sender, RoutedEventArgs e)
    {
        page++;
        _loadResultTask = LoadResult();
    }

    private void NavigationView_OnSelectionChanged(object? sender,
        FANavigationViewSelectionChangedEventArgs args)
    {
        page = 0;
        if (args.SelectedItem is FANavigationViewItem { Tag: "1" })
        {
            SongsSearchResultContainer.IsVisible = true;
            SearchResultContainer.IsVisible = false;
        }
        else
        {
            SongsSearchResultContainer.IsVisible = false;
            SearchResultContainer.IsVisible = true;
        }

        _loadResultTask = LoadResult();
    }

    private void SearchKeywordBox_LostFocus(object? sender, RoutedEventArgs e)
    {
        if (sender is AutoCompleteBox autoCompleteBox)
            autoCompleteBox.ItemsSource = null;
    }

    private void SearchKeywordBox_QuerySubmitted(object? sender, KeyEventArgs args)
    {
        if (args.Key != Key.Enter || sender is not AutoCompleteBox autoCompleteBox)
            return;

        searchText = autoCompleteBox.Text ?? "";
        _loadResultTask = LoadResult();
    }

    private async void SearchKeywordBox_TextChanged(object? sender, TextChangedEventArgs args)
    {
        if (sender is not AutoCompleteBox autoCompleteBox || string.IsNullOrEmpty(autoCompleteBox.Text))
            return;

        try
        {
            var json = await _api.RequestAsync(NeteaseApis.SearchSuggestionApi,
                new SearchSuggestionRequest()
                {
                    Keyword = autoCompleteBox.Text
                }, _cancellationToken);

            if (json.IsError)
            {
                _notification.ShowMessage("搜索建议时出错", json.Error.Message);
                return;
            }

            autoCompleteBox.ItemsSource = json.Value.Result?.AllMatch?.Select(t => t.Keyword)?.ToList() ?? [];
        }
        catch (Exception ex)
        {
            _notification.ShowMessage(ex.Message, (ex.InnerException ?? new Exception()).Message);
        }
    }


    private void HistoryComboBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        var item = (sender as ComboBox)?.SelectedItem;
        if (item is not null)
        {
            searchText = item.ToString();
            _loadResultTask = LoadResult();
        }
    }
}
