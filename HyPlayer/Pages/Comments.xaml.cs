using System;
using System.Collections.ObjectModel;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Classes;
using HyPlayer.NeteaseApi;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Comment;
using HyPlayer.NeteaseApi.Models;
using HyPlayer.Services.Abstractions;

namespace HyPlayer.Pages;

/// <summary>
/// Displays hot and paged comments for a Netease resource.
/// </summary>
public sealed partial class Comments : UserControl
{
    private readonly NeteaseCloudMusicApiHandler _api =
        Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
    private readonly INotificationService _notification =
        Ioc.Default.GetRequiredService<INotificationService>();
    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private readonly CancellationToken _cancellationToken;

    private ScrollViewer? _mainScroll;
    private ScrollViewer? _hotCommentsScroll;
    private string? _cursor;
    private int _page = 1;
    private string? _resourceId;
    private NeteaseResourceType _resourceType;
    private int _sortType = 1;
    private bool _isShiftingPage;
    private bool _suppressReturnToHot;
    private Task? _commentLoaderTask;
    private Task? _hotCommentLoaderTask;

    public ObservableCollection<Comment> HotCommentItems { get; } = [];
    public ObservableCollection<Comment> NormalCommentItems { get; } = [];

    public Comments()
    {
        _cancellationToken = _cancellationTokenSource.Token;
        InitializeComponent();
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        if (e.Parameter is string resource && resource.Length >= 2)
        {
            _resourceId = resource[2..];
            _resourceType = resource[..2] switch
            {
                "sg" => NeteaseResourceType.Song,
                "mv" => NeteaseResourceType.MV,
                "fm" => NeteaseResourceType.RadioProgram,
                "mb" => NeteaseResourceType.MLog,
                "al" => NeteaseResourceType.Album,
                "pl" => NeteaseResourceType.Playlist,
                _ => _resourceType
            };
        }

        LoadHotComments();
        _commentLoaderTask = LoadComments(_sortType);
    }

    private async void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        if (_commentLoaderTask is { IsCompleted: false })
        {
            try
            {
                await _cancellationTokenSource.CancelAsync();
                await _commentLoaderTask;
            }
            catch (Exception) when (_cancellationTokenSource.IsCancellationRequested)
            {
            }
        }

        if (_hotCommentLoaderTask is { IsCompleted: false })
        {
            try
            {
                await _cancellationTokenSource.CancelAsync();
                await _hotCommentLoaderTask;
            }
            catch (Exception) when (_cancellationTokenSource.IsCancellationRequested)
            {
            }
        }

        _cancellationTokenSource.Dispose();
    }

    private void LoadHotComments() => _hotCommentLoaderTask = LoadComments(2);

    private async Task LoadComments(int type)
    {
        if (string.IsNullOrEmpty(_resourceId) || _isShiftingPage)
            return;

        _cancellationToken.ThrowIfCancellationRequested();
        var isHotCommentsPage = HotCommentsContainer.IsVisible;
        var result = await _api.RequestAsync(NeteaseApis.CommentsApi, new CommentsRequest
        {
            ResourceType = _resourceType,
            ResourceId = _resourceId,
            CommentSortType = type switch
            {
                2 => CommentSortType.Hot,
                3 => CommentSortType.Time,
                _ => CommentSortType.Recommend
            },
            PageSize = 20,
            PageNo = _page,
            Cursor = _page != 1 && type == 3 ? _cursor : null
        }, _cancellationToken);

        if (result.IsError)
        {
            _notification.ShowMessage("加载评论时出错", result.Error.Message);
            return;
        }

        var target = type == 2 && isHotCommentsPage
            ? HotCommentItems
            : NormalCommentItems;
        target.Clear();

        foreach (var comment in result.Value?.Data?.Comments ?? [])
        {
            _cancellationToken.ThrowIfCancellationRequested();
            var mappedComment = comment.MapToComment();
            mappedComment.ResourceType = _resourceType;
            mappedComment.ResourceId = _resourceId;
            target.Add(mappedComment);
        }

        if (type == 3)
            _cursor = result.Value?.Data?.Cursor;

        NextPage.IsEnabled = result.Value?.Data?.HasMore is true;
        PrevPage.IsEnabled = _page > 1;
    }

    private void NextPage_Click(object? sender, RoutedEventArgs e)
    {
        _page++;
        _commentLoaderTask = LoadComments(_sortType);
        ScrollTop();
    }

    private void PrevPage_Click(object? sender, RoutedEventArgs e)
    {
        _page--;
        _commentLoaderTask = LoadComments(_sortType);
        ScrollTop();
    }

    private void SendComment_Click(object? sender, RoutedEventArgs e)
    {
        // NOTE: Comment risk control not yet implemented.
        _notification.ShowMessage("评论功能暂时关闭", "由于网易云音乐风控策略，评论功能暂时关闭");
    }

    private void ComboBoxSortType_OnSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        _sortType = ComboBoxSortType.SelectedIndex + 1;
        _commentLoaderTask = LoadComments(_sortType);
    }

    private void SkipPage_Click(object? sender, RoutedEventArgs e)
    {
        if (int.TryParse(PageSelect.Text, out _page))
        {
            _commentLoaderTask = LoadComments(_sortType);
            ScrollTop();
        }
    }

    private void PageSelect_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            SkipPage_Click(sender, e);
            e.Handled = true;
        }
    }

    private async void ScrollTop()
    {
        if (_mainScroll is null)
            return;

        _suppressReturnToHot = true;
        _mainScroll.ScrollToHome();
        await Task.Delay(320);
        var maximumOffset = Math.Max(0, _mainScroll.Extent.Height - _mainScroll.Viewport.Height);
        _mainScroll.Offset = new Vector(_mainScroll.Offset.X, Math.Min(25, maximumOffset));
        _suppressReturnToHot = false;
    }

    private void BackToTop_Click(object? sender, RoutedEventArgs e) => ScrollTop();

    private async void MainScroll_ScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (sender is not ScrollViewer scroll)
            return;

        BackToTop.IsVisible = scroll.Offset.Y > 25;
        if (scroll.Offset.Y >= 15 || _suppressReturnToHot || _isShiftingPage)
            return;

        await Task.Delay(90);
        if (scroll.Offset.Y < 15 && !_suppressReturnToHot)
            await ShiftCommentList(false);
    }

    private void HotComments_Loaded(object? sender, RoutedEventArgs e)
    {
        if (_hotCommentsScroll is not null)
            _hotCommentsScroll.ScrollChanged -= HotCommentsScroll_ScrollChanged;

        _hotCommentsScroll = HotComments.CommentPresentScrollViewer;
        _hotCommentsScroll.ScrollChanged += HotCommentsScroll_ScrollChanged;
    }

    private void HotCommentsScroll_ScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_hotCommentsScroll is null || _isShiftingPage)
            return;

        var remaining = _hotCommentsScroll.Extent.Height -
                        _hotCommentsScroll.Viewport.Height -
                        _hotCommentsScroll.Offset.Y;
        if (remaining <= 14)
            _ = ShiftCommentList(true);
    }

    private void Page_Unloaded(object? sender, RoutedEventArgs e)
    {
        if (_hotCommentsScroll is not null)
            _hotCommentsScroll.ScrollChanged -= HotCommentsScroll_ScrollChanged;
        if (_mainScroll is not null)
            _mainScroll.ScrollChanged -= MainScroll_ScrollChanged;
    }

    private async Task ShiftCommentList(bool showAllComments)
    {
        if (_isShiftingPage)
            return;

        _isShiftingPage = true;
        try
        {
            if (showAllComments)
            {
                AllCommentsContainer.IsVisible = true;
                var transform = (TranslateTransform)NormalComments.RenderTransform!;
                transform.Y = 1200;
                HotCommentsContainer.IsVisible = false;
                await Dispatcher.UIThread.InvokeAsync(
                    () => transform.Y = 0,
                    DispatcherPriority.Render);
                await Task.Delay(500);

                if (_mainScroll is not null)
                    _mainScroll.ScrollChanged -= MainScroll_ScrollChanged;
                _mainScroll = NormalComments.CommentPresentScrollViewer;
                _mainScroll.ScrollChanged += MainScroll_ScrollChanged;
                var maximumOffset = Math.Max(0, _mainScroll.Extent.Height - _mainScroll.Viewport.Height);
                _mainScroll.Offset = new Vector(_mainScroll.Offset.X, Math.Min(25, maximumOffset));
            }
            else
            {
                HotCommentsContainer.IsVisible = true;
                var transform = (TranslateTransform)HotComments.RenderTransform!;
                transform.Y = -1200;
                AllCommentsContainer.IsVisible = false;
                BackToTop.IsVisible = false;
                await Dispatcher.UIThread.InvokeAsync(
                    () => transform.Y = 0,
                    DispatcherPriority.Render);
            }
        }
        finally
        {
            _isShiftingPage = false;
        }
    }
}
