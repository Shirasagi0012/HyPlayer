using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Application.Loading;
using HyPlayer.Application.Notifications;
using HyPlayer.Features.History.Services;
using HyPlayer.Platform.SystemServices;
using HyPlayer.PlayCore.Abstraction.Interfaces.PlayListContainer;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.Containers;
using HyPlayer.UI.Lists;

namespace HyPlayer.Features.Search;

public sealed partial class Search : UserControl
{
    public static readonly StyledProperty<ContainerBase?> CurrentResultContainerProperty =
        AvaloniaProperty.Register<Search, ContainerBase?>(nameof(CurrentResultContainer));

    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private readonly CancellationToken _cancellationToken;
    private readonly IHistoryService _history = Ioc.Default.GetRequiredService<IHistoryService>();
    private readonly Dictionary<ContainerBase, List<ProvidableItemBase>> _linerSearchItems = new();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly Dictionary<string, ContainerBase> _searchContainers = new(StringComparer.Ordinal);
    private readonly ISearchableProvider _searchProvider = Ioc.Default.GetRequiredService<ISearchableProvider>();
    private readonly IProviderSearchCategoryTypeIds _searchTypeIds =
        Ioc.Default.GetRequiredService<IProviderSearchCategoryTypeIds>();

    private string _cachedSearchText = string.Empty;
    private Task? _loadResultTask;
    private string _searchText = string.Empty;

    public Search()
    {
        InitializeComponent();
        DataContext = this;
        _cancellationToken = _cancellationTokenSource.Token;
        HistoryComboBox.ItemsSource = HistoryManagement.GetSearchHistory();
        if (NavigationViewSelector.MenuItems.Count > 0)
            NavigationViewSelector.SelectedItem = NavigationViewSelector.MenuItems[0];

        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    public ContainerBase? CurrentResultContainer
    {
        get => GetValue(CurrentResultContainerProperty);
        set => SetValue(CurrentResultContainerProperty, value);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        HistoryComboBox.ItemsSource = HistoryManagement.GetSearchHistory();
        if (e.Parameter is string keyword && !string.IsNullOrWhiteSpace(keyword))
        {
            _searchText = keyword;
            _loadResultTask = LoadResult();
        }
    }

    private async void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        SearchResultContainer.ReleaseResources();
        if (_loadResultTask is not null && !_loadResultTask.IsCompleted)
        {
            try
            {
                _cancellationTokenSource.Cancel();
                await _loadResultTask;
            }
            catch
            {
            }
        }

        _cancellationTokenSource.Dispose();
    }

    private async Task LoadResult()
    {
        if (_cancellationToken.IsCancellationRequested || string.IsNullOrEmpty(_searchText))
            return;

        ResetSearchCachesIfKeywordChanged();
        if (Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(_searchText)) == "6Ieq5p2A")
        {
            _ = AvaloniaPlatformBridge.TryLaunchUriAsync(new Uri("http://music.163.com/m/topic/18926801"));
            return;
        }

        _history.AddSearchHistory(_searchText);
        HistoryComboBox.ItemsSource = HistoryManagement.GetSearchHistory();

        CurrentResultContainer = null;
        try
        {
            await LoadCurrentCategoryResult();
        }
        catch (Exception ex)
        {
            _notification.ShowFailure("搜索失败", ex, _cancellationToken);
        }
    }

    private Task LoadCurrentCategoryResult()
    {
        var typeId = GetCurrentSearchTypeId();
        if (string.IsNullOrWhiteSpace(typeId))
            return Task.CompletedTask;

        CurrentResultContainer = new DelegateProgressiveContainer(
            (offset, count, cancellationToken) =>
                LoadSearchItemsAsync(typeId, offset, count, cancellationToken),
            _searchText,
            $"search:{typeId}:{_searchText}",
            typeId,
            pageSize: 30);
        return Task.CompletedTask;
    }

    private string? GetCurrentSearchTypeId()
    {
        return (NavigationViewSelector.SelectedItem as FANavigationViewItem)?.Tag?.ToString() switch
        {
            "1" => _searchTypeIds.SingleSongSearchTypeId,
            "10" => _searchTypeIds.AlbumSearchTypeId,
            "100" => _searchTypeIds.ArtistSearchTypeId,
            "1000" => _searchTypeIds.PlaylistSearchTypeId,
            "1002" => _searchTypeIds.UserSearchTypeId,
            "1004" => _searchTypeIds.RichMediaSearchTypeId,
            "1006" => _searchTypeIds.LyricSearchTypeId,
            "1009" => _searchTypeIds.RadioChannelSearchTypeId,
            "1014" => _searchTypeIds.ShortVideoSearchTypeId,
            _ => null
        };
    }

    private async Task<(bool HasMore, List<ProvidableItemBase> Items)> LoadSearchItemsAsync(
        string typeId,
        int offset,
        int count,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var cacheKey = $"{_searchText}\u001f{typeId}";
        if (!_searchContainers.TryGetValue(cacheKey, out var container))
        {
            container = await _searchProvider.SearchProvidableItemsAsync(_searchText, typeId, cancellationToken);
            _searchContainers[cacheKey] = container;
        }

        return await GetPagedItemsAsync(container, offset, count, cancellationToken);
    }

    private void ResetSearchCachesIfKeywordChanged()
    {
        if (string.Equals(_cachedSearchText, _searchText, StringComparison.Ordinal))
            return;

        _searchContainers.Clear();
        _linerSearchItems.Clear();
        _cachedSearchText = _searchText;
    }

    private async Task<(bool HasMore, List<ProvidableItemBase> Items)> GetPagedItemsAsync(
        ContainerBase container,
        int offset,
        int count,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (container is IProgressiveLoadingContainer progressive)
        {
            var (hasMore, items) = await progressive.GetProgressiveItemsListAsync(
                offset, count, cancellationToken);
            return (hasMore, items ?? []);
        }

        if (container is LinerContainerBase liner)
        {
            if (!_linerSearchItems.TryGetValue(container, out var items))
            {
                items = await liner.GetAllItemsAsync(cancellationToken) ?? [];
                _linerSearchItems[container] = items;
            }

            return (items.Count > offset + count, items.Skip(offset).Take(count).ToList());
        }

        return (false, []);
    }

    private void NavigationView_OnSelectionChanged(object? sender, FANavigationViewSelectionChangedEventArgs args)
    {
        TitleText.Text = ((NavigationViewSelector.SelectedItem as FANavigationViewItem)?.Content as string) switch
        {
            null or "单曲" => "搜索歌曲",
            "MV" => "搜索 MV",
            var category => $"搜索{category}"
        };
        _loadResultTask = LoadResult();
    }

    private void HistoryComboBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (HistoryComboBox.SelectedItem is string item && !string.IsNullOrWhiteSpace(item))
        {
            _searchText = item;
            _loadResultTask = LoadResult();
        }
    }
}
