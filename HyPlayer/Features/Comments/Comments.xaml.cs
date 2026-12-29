using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Application.Loading;
using HyPlayer.Application.Notifications;
using HyPlayer.Domain.Comments;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using ObservableCollections;

namespace HyPlayer.Features.Comments;

public sealed partial class Comments : UserControl
{
    private readonly IProvidableItemCommentProvidable _commentProvider =
        Ioc.Default.GetRequiredService<IProvidableItemCommentProvidable>();
    private readonly IProviderKnownTypeIds _knownTypeIds = Ioc.Default.GetRequiredService<IProviderKnownTypeIds>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();

    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private readonly CancellationToken _cancellationToken;
    private readonly Dictionary<string, Task> _commentLoadTasks = [];
    private readonly ObservableList<CommentBase> _hotComments = [];
    private readonly ObservableList<CommentBase> _normalComments = [];
    private readonly LoadState _hotLoad;
    private readonly LoadState _normalLoad;
    private Task? _commentLoaderTask;
    private Task? _hotCommentLoaderTask;
    private int _hotCommentsLoadVersion;
    private int _normalCommentsLoadVersion;
    private CommentCursorTrail _pageTrail = new();
    private int _page = 1;
    private string _resourceId = string.Empty;
    private string _resourceType = string.Empty;
    private int _sortType = 3;
    private int? _totalCount;

    public Comments()
    {
        HotCommentsView = _hotComments.ToNotifyCollectionChanged();
        NormalCommentsView = _normalComments.ToNotifyCollectionChanged();
        InitializeComponent();
        DataContext = this;
        _cancellationToken = _cancellationTokenSource.Token;
        var loadEnvironment = Ioc.Default.GetRequiredService<ILoadEnvironment>();
        _hotLoad = new LoadState("热评", loadEnvironment) { EmptyText = "还没有热评" };
        _normalLoad = new LoadState("评论", loadEnvironment) { EmptyText = "还没有评论" };
        _normalLoad.PropertyChanged += (_, _) => ShowNormalLoad();
        HotLoadView.State = _hotLoad;
        ShowNormalLoad();

        HotComments.CommentPresentScrollViewer.ScrollChanged += CommentsScrollViewer_ScrollChanged;
        NormalComments.CommentPresentScrollViewer.ScrollChanged += CommentsScrollViewer_ScrollChanged;

        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    public NotifyCollectionChangedSynchronizedViewList<CommentBase> HotCommentsView { get; }
    public NotifyCollectionChangedSynchronizedViewList<CommentBase> NormalCommentsView { get; }

    private void ShowNormalLoad()
    {
        var isListEmpty = _normalComments.Count == 0;
        NormalLoadView.State = isListEmpty ? _normalLoad : null;
        PageIndicator.Text = isListEmpty
            ? string.Empty
            : !_normalLoad.IsLoading
                ? CommentPageText.Format(_page, _totalCount)
                : _normalLoad.IsSlow
                    ? LoadState.SlowText
                    : _normalLoad.Title;
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        if (e.Parameter is CommentTarget target)
        {
            _resourceId = target.ResourceId;
            _resourceType = target.TypeId;
        }
        else if (e.Parameter is string resstr && CommentTarget.TryParseExternalResource(resstr, out target))
        {
            _resourceId = target.ResourceId;
            _resourceType = target.TypeId;
        }

        LoadHotComments();
        _commentLoaderTask = StartLoadComments(_sortType, targetHotComments: false);
    }

    private async void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        _hotLoad.Cancel();
        _normalLoad.Cancel();
        _cancellationTokenSource.Cancel();
        if (_commentLoaderTask is { IsCompleted: false })
        {
            try { await _commentLoaderTask; } catch { }
        }

        if (_hotCommentLoaderTask is { IsCompleted: false })
        {
            try { await _hotCommentLoaderTask; } catch { }
        }

        _cancellationTokenSource.Dispose();
    }

    private void LoadHotComments()
    {
        _hotCommentLoaderTask = StartLoadComments(2, targetHotComments: true);
    }

    private void HotTab_Click(object? sender, RoutedEventArgs e)
    {
        HotTabButton.IsChecked = true;
        AllTabButton.IsChecked = false;
        HotCommentsContainer.IsVisible = true;
        AllCommentsContainer.IsVisible = false;
        ComboBoxSortType.IsVisible = false;
        UpdateBackToTopVisibility();
    }

    private void AllTab_Click(object? sender, RoutedEventArgs e)
    {
        HotTabButton.IsChecked = false;
        AllTabButton.IsChecked = true;
        HotCommentsContainer.IsVisible = false;
        AllCommentsContainer.IsVisible = true;
        ComboBoxSortType.IsVisible = true;
        UpdateBackToTopVisibility();
        if (_normalComments.Count == 0 && !_normalLoad.IsLoading)
            _commentLoaderTask = StartLoadComments(_sortType, targetHotComments: false);
    }

    private void CommentsScrollViewer_ScrollChanged(object? sender, ScrollChangedEventArgs e) =>
        UpdateBackToTopVisibility();

    private void UpdateBackToTopVisibility()
    {
        var activeScroller = HotCommentsContainer.IsVisible
            ? HotComments.CommentPresentScrollViewer
            : NormalComments.CommentPresentScrollViewer;
        BackToTop.IsVisible = activeScroller.Offset.Y > 300;
    }

    private void BackToTop_Click(object? sender, RoutedEventArgs e)
    {
        var activeScroller = HotCommentsContainer.IsVisible
            ? HotComments.CommentPresentScrollViewer
            : NormalComments.CommentPresentScrollViewer;
        activeScroller.Offset = new Avalonia.Vector(activeScroller.Offset.X, 0);
    }

    private async Task LoadComments(int type, bool targetHotComments)
    {
        if (string.IsNullOrEmpty(_resourceId)) return;
        _cancellationToken.ThrowIfCancellationRequested();

        var requestVersion = targetHotComments
            ? ++_hotCommentsLoadVersion
            : ++_normalCommentsLoadVersion;

        var load = targetHotComments ? _hotLoad : _normalLoad;
        var attempt = targetHotComments
            ? load.Begin(() =>
            {
                LoadHotComments();
                return _hotCommentLoaderTask!;
            }, out _)
            : load.Begin(() => _commentLoaderTask = StartLoadComments(_sortType, targetHotComments: false), out _);

        var page = targetHotComments ? 1 : _page;
        var openedPage = page;
        ProviderPageResult<CommentBase> result;
        try
        {
            if (targetHotComments)
                result = await LoadProviderCommentsAsync(1, null, 2);
            else
                (result, openedPage) = await _pageTrail.OpenAsync(page,
                    (number, token) => LoadProviderCommentsAsync(number, token, type));
        }
        catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            if (!load.IsCurrent(attempt))
                return;

            if (!targetHotComments)
            {
                _normalComments.Clear();
                NextPage.IsEnabled = false;
                PrevPage.IsEnabled = _page > 1;
            }

            load.Fail(attempt, exception);
            return;
        }

        if (targetHotComments
                ? requestVersion != _hotCommentsLoadVersion
                : requestVersion != _normalCommentsLoadVersion)
            return;

        if (!targetHotComments && openedPage != page)
        {
            _page = openedPage;
            PageSelect.Text = openedPage.ToString();
            _notification.ShowMessage($"无法直接跳到第 {page} 页", $"此排序只能逐页加载，已停在第 {openedPage} 页");
        }

        if (targetHotComments)
            _hotComments.Clear();
        else
            _normalComments.Clear();

        foreach (var comment in result.Items)
        {
            _cancellationToken.ThrowIfCancellationRequested();
            comment.ProvidableItemId = CreateProvidableItemId(_resourceType, _resourceId);
        }

        if (targetHotComments)
        {
            _hotComments.AddRange(result.Items);
        }
        else
        {
            _normalComments.AddRange(result.Items);
            _totalCount = result.TotalCount;
            NextPage.IsEnabled = result.HasMore;
            PrevPage.IsEnabled = _page > 1;
        }

        load.Complete(attempt, result.Items.Count > 0);
        if (!targetHotComments)
            ShowNormalLoad();
    }

    private Task StartLoadComments(int type, bool targetHotComments)
    {
        if (string.IsNullOrEmpty(_resourceId))
            return Task.CompletedTask;

        var key = $"{_resourceId}:{_resourceType}:{(targetHotComments ? 1 : _page)}:{type}:{targetHotComments}";
        if (_commentLoadTasks.TryGetValue(key, out var runningTask) && !runningTask.IsCompleted)
            return runningTask;

        var task = LoadComments(type, targetHotComments);
        _commentLoadTasks[key] = task;
        _ = RemoveCommentLoadTaskWhenCompletedAsync(key, task);
        return task;
    }

    private async Task RemoveCommentLoadTaskWhenCompletedAsync(string key, Task task)
    {
        try { await task; } catch { }
        if (_commentLoadTasks.TryGetValue(key, out var cachedTask) && ReferenceEquals(cachedTask, task))
            _commentLoadTasks.Remove(key);
    }

    private Task<ProviderPageResult<CommentBase>> LoadProviderCommentsAsync(int page, string? pageToken, int type)
    {
        return LoadRequestProbe.GuardAsync(
            () => pageToken is not null && _commentProvider is IProvidableItemCommentPageTokenProvidable tokenProvider
                ? tokenProvider.GetCommentsPageAsync(
                    _resourceId,
                    _resourceType,
                    pageToken,
                    CommentPageText.PageSize,
                    type,
                    _cancellationToken)
                : _commentProvider.GetCommentsAsync(
                    _resourceId,
                    _resourceType,
                    (page - 1) * CommentPageText.PageSize,
                    CommentPageText.PageSize,
                    type,
                    _cancellationToken),
            static result => result?.Items is not { Count: > 0 });
    }

    private string CreateProvidableItemId(string typeId, string actualId) =>
        _knownTypeIds.Id + typeId + actualId;

    private void NextPage_Click(object? sender, RoutedEventArgs e)
    {
        _page++;
        PageSelect.Text = string.Empty;
        _commentLoaderTask = StartLoadComments(_sortType, targetHotComments: false);
    }

    private void PrevPage_Click(object? sender, RoutedEventArgs e)
    {
        if (_page <= 1) return;
        _page--;
        PageSelect.Text = string.Empty;
        _commentLoaderTask = StartLoadComments(_sortType, targetHotComments: false);
    }

    private void SendComment_Click(object? sender, RoutedEventArgs e)
    {
        _notification.ShowMessage("评论功能暂时关闭", "由于网易云音乐风控策略，评论功能暂时关闭");
    }

    private void ComboBoxSortType_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ComboBoxSortType is null) return;
        _sortType = ComboBoxSortType.SelectedIndex + 1;
        _page = 1;
        _pageTrail = new CommentCursorTrail();
        if (PageSelect is not null) PageSelect.Text = string.Empty;
        _commentLoaderTask = StartLoadComments(_sortType, targetHotComments: false);
    }

    private void SkipPage_Click(object? sender, RoutedEventArgs e) => JumpToSelectedPage();

    private void PageSelect_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) JumpToSelectedPage();
    }

    private void JumpToSelectedPage()
    {
        if (!int.TryParse(PageSelect.Text, out var page) || page < 1)
            return;

        _page = page;
        _commentLoaderTask = StartLoadComments(_sortType, targetHotComments: false);
    }
}
