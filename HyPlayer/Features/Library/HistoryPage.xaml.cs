using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Application.Loading;
using HyPlayer.Features.History.Services;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.UI.Lists;

namespace HyPlayer.Features.Library;

public sealed partial class HistoryPage : UserControl
{
    public static readonly StyledProperty<ContainerBase?> HistoryContainerProperty =
        AvaloniaProperty.Register<HistoryPage, ContainerBase?>(nameof(HistoryContainer));

    private readonly LoadState _load = new("播放记录", Ioc.Default.GetRequiredService<ILoadEnvironment>());
    private readonly IUserLibraryProvidable _userLibraryProvider = Ioc.Default.GetRequiredService<IUserLibraryProvidable>();
    private readonly IUserLibraryTypeIds _userLibraryTypeIds = Ioc.Default.GetRequiredService<IUserLibraryTypeIds>();
    private readonly IHistoryService _history = Ioc.Default.GetRequiredService<IHistoryService>();

    private string? _currentSelectionName;
    private List<ProvidableItemBase>? _songHistoryCache;

    public HistoryPage()
    {
        InitializeComponent();
        DataContext = this;
        ItemsList.ContainerLoad = _load;
        HisModeNavView.SelectedItem = SongHis;
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    public ContainerBase? HistoryContainer
    {
        get => GetValue(HistoryContainerProperty);
        set => SetValue(HistoryContainerProperty, value);
    }

    private void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        ItemsList.ReleaseResources();
        _songHistoryCache = null;
    }

    private void NavigationView_SelectionChanged(object? sender, FANavigationViewSelectionChangedEventArgs args)
    {
        var selectedName = (HisModeNavView.SelectedItem as FANavigationViewItem)?.Name;
        if (string.Equals(_currentSelectionName, selectedName, StringComparison.Ordinal)
            && (HistoryContainer is not null || _load.IsLoading))
            return;

        _currentSelectionName = selectedName;
        var isRank = selectedName != nameof(SongHis);
        _load.Subject = isRank ? "听歌排行" : "播放记录";
        _load.EmptyText = isRank ? "还没有听歌排行" : "还没有播放记录";
        _load.RequiresAccount = isRank;
        ItemsList.EmptyText = _load.EmptyText;
        HistoryContainer = null;
        _ = _load.RunAsync(
            cancellationToken => selectedName switch
            {
                nameof(SongRankWeek) => LoadRank(_userLibraryTypeIds.RecentListeningHistoryTypeId, cancellationToken),
                nameof(SongRankAll) => LoadRank(_userLibraryTypeIds.AllListeningHistoryTypeId, cancellationToken),
                _ => LoadSongHistory()
            },
            container => HistoryContainer = container,
            static container => container is null);
    }

    private async Task<ContainerBase?> LoadSongHistory()
    {
        _songHistoryCache ??= [.. await _history.GetSongHistoryAsync()];
        return new StaticItemsContainer(_songHistoryCache, "最近播放", "history");
    }

    private Task<ContainerBase?> LoadRank(string libraryTypeId, CancellationToken cancellationToken)
    {
        return _userLibraryProvider.GetCurrentUserLibraryContainerAsync(libraryTypeId, cancellationToken);
    }
}
