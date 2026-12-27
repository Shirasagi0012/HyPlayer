using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Application.Loading;
using HyPlayer.Application.Notifications;
using HyPlayer.Domain.Settings;
using HyPlayer.Platform.Storage.Cache;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.UI.Lists;

namespace HyPlayer.Features.Library;

public sealed partial class MusicCloudPage : UserControl
{
    public static readonly StyledProperty<ContainerBase?> CloudContainerProperty =
        AvaloniaProperty.Register<MusicCloudPage, ContainerBase?>(nameof(CloudContainer));

    private CancellationTokenSource? _cancellationTokenSource = new();
    private readonly IContainerItemManagementProvidable _containerItemManagement =
        Ioc.Default.GetRequiredService<IContainerItemManagementProvidable>();
    private readonly LoadState _load = new("云盘", Ioc.Default.GetRequiredService<ILoadEnvironment>())
    {
        EmptyText = "没有找到云盘",
        RequiresAccount = true
    };
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly ApiSettings _setting = Ioc.Default.GetRequiredService<ApiSettings>();
    private readonly IUserLibraryProvidable _userLibraryProvider =
        Ioc.Default.GetRequiredService<IUserLibraryProvidable>();
    private readonly IUserLibraryTypeIds _userLibraryTypeIds = Ioc.Default.GetRequiredService<IUserLibraryTypeIds>();

    public MusicCloudPage()
    {
        ItemActions =
        [
            new ProvidableItemAction
            {
                Text = "从云盘删除",
                ExecuteAsync = DeleteCloudItemAsync
            }
        ];
        InitializeComponent();
        DataContext = this;
        SongContainer.ContainerLoad = _load;
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    public ContainerBase? CloudContainer
    {
        get => GetValue(CloudContainerProperty);
        set => SetValue(CloudContainerProperty, value);
    }

    public bool GreedyLoad => _setting.GreedilyLoadPlayContainerItems;
    public List<ProvidableItemAction> ItemActions { get; }

    private void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        _cancellationTokenSource?.Cancel();
        _cancellationTokenSource?.Dispose();
        _cancellationTokenSource = null;
        SongContainer.ReleaseResources();
    }

    private async void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        _cancellationTokenSource ??= new CancellationTokenSource();
        await LoadCloudContainerAsync();
    }

    private void ButtonDownloadAll_OnClick(object? sender, RoutedEventArgs e)
    {
        SongContainer.DownloadAllLoaded();
    }

    private async void BtnRefresh_OnClick(object? sender, RoutedEventArgs e)
    {
        await SimpleCacher.ResetCacheAsync(CacheType.Login, "userCloud_", true);
        await LoadCloudContainerAsync();
    }

    private Task LoadCloudContainerAsync()
    {
        return _load.RunAsync(
            cancellationToken => _userLibraryProvider.GetCurrentUserLibraryContainerAsync(
                _userLibraryTypeIds.CloudLibraryTypeId, cancellationToken),
            container => CloudContainer = container,
            static container => container is null);
    }

    private async Task DeleteCloudItemAsync(ProvidableItemRowViewModel row)
    {
        if (string.IsNullOrWhiteSpace(row.ItemId))
            return;

        try
        {
            await _containerItemManagement.RemoveItemFromContainerAsync(_userLibraryTypeIds.CloudLibraryTypeId,
                row.ItemId, _cancellationTokenSource?.Token ?? CancellationToken.None);
        }
        catch (Exception ex)
        {
            _notification.ShowFailure("删除云盘歌曲失败", ex);
            return;
        }

        _notification.ShowMessage("已从云盘删除", row.Title);
        try
        {
            await SimpleCacher.ResetCacheAsync(CacheType.Login, "userCloud_", true);
            await LoadCloudContainerAsync();
        }
        catch (Exception ex)
        {
            _notification.ShowFailure("歌曲已删除，但刷新云盘失败", ex);
        }
    }
}
