using System;
using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using HyPlayer.Classes;
using HyPlayer.NeteaseApi;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Comment;
using HyPlayer.Services.Abstractions;

namespace HyPlayer.Controls;

public sealed partial class SingleComment : UserControl, INotifyPropertyChanged
{
    public static readonly StyledProperty<object?> AvatarSourceProperty =
        AvaloniaProperty.Register<SingleComment, object?>(nameof(AvatarSource));

    public static readonly StyledProperty<Comment?> MainCommentProperty =
        AvaloniaProperty.Register<SingleComment, Comment?>(nameof(MainComment));

    private string _time = "0";

    public new event PropertyChangedEventHandler? PropertyChanged;

    public ObservableCollection<Comment> FloorComments { get; } = [];
    public UserDisplay CommentUserDisplay { get; private set; } = null!;

    public SingleComment()
    {
        InitializeComponent();
    }

    public object? AvatarSource
    {
        get => GetValue(AvatarSourceProperty);
        set => SetValue(AvatarSourceProperty, value);
    }

    public Comment MainComment
    {
        get => GetValue(MainCommentProperty)!;
        set => SetValue(MainCommentProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == MainCommentProperty && change.NewValue is Comment comment)
            UpdateCommentPresentation(comment);
    }

    public void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private void FloorComments_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        OnPropertyChanged(nameof(FloorComments));

    private void UpdateCommentPresentation(Comment comment)
    {
        CommentUserDisplay = new UserDisplay(comment.CommentUser);
        OnPropertyChanged(nameof(CommentUserDisplay));

        if (ReplyCountIndicator is not null)
            ReplyCountIndicator.Text = comment.ReplyCount.ToString();
        if (LikeCountTB is not null)
            LikeCountTB.Text = comment.LikedCount.ToString();
        if (Like is not null)
            Like.IsChecked = comment.HasLiked;
        if (ReplyBtn is not null)
            ReplyBtn.IsVisible = true;
        if (FloorCommentsExpander is not null)
            FloorCommentsExpander.IsVisible = comment.IsMainComment;
    }

    private async Task LoadFloorComments(bool isLoadMoreComments)
    {
        if (!isLoadMoreComments)
            FloorComments.Clear();

        var result = await SimpleCacher.GetOrCreateCacheAsync(
            CacheType.Comments,
            $"{MainComment.ResourceType}_{MainComment.ResourceId}_{MainComment.CommentId}",
            async () =>
            {
                var response = await Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>()
                    .RequestAsync(NeteaseApis.CommentFloorApi, new CommentFloorRequest
                    {
                        ParentCommentId = MainComment.CommentId,
                        ResourceId = MainComment.ResourceId,
                        ResourceType = MainComment.ResourceType,
                        Time = !isLoadMoreComments ? 0 : long.Parse(_time)
                    });
                if (response.IsError)
                {
                    Ioc.Default.GetRequiredService<INotificationService>()
                        .ShowMessage("加载楼层评论错误", response.Error?.Message ?? "未知错误");
                    return null;
                }

                return response.Value;
            },
            TimeSpan.FromMinutes(5));

        if (result is null)
            return;

        foreach (var floorCommentDto in result.Data?.Comments ?? [])
        {
            var floorComment = floorCommentDto.MapToComment();
            floorComment.ResourceId = MainComment.ResourceId;
            floorComment.ResourceType = MainComment.ResourceType;
            floorComment.IsMainComment = false;
            FloorComments.Add(floorComment);
        }

        _time = result.Data?.Time.ToString() ?? "0";
        LoadMore.IsVisible = result.Data?.HasMore is true;
    }

    private async void Like_Click(object? sender, RoutedEventArgs e)
    {
        var result = await Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>()
            .RequestAsync(NeteaseApis.CommentLikeApi, new CommentLikeRequest
            {
                CommentId = MainComment.CommentId,
                ResourceType = MainComment.ResourceType,
                IsLike = !MainComment.HasLiked
            });
        if (result.IsError)
        {
            Ioc.Default.GetRequiredService<INotificationService>()
                .ShowMessage("点赞失败", result.Error?.Message ?? "未知错误");
            return;
        }

        MainComment.LikedCount += MainComment.HasLiked ? -1 : 1;
        MainComment.HasLiked = !MainComment.HasLiked;
        LikeCountTB.Text = MainComment.LikedCount.ToString();
        Like.IsChecked = MainComment.HasLiked;
    }

    private void NavToUser_Click(object? sender, RoutedEventArgs e) => NavigateToUser();

    private void NavigateToUser()
    {
        _ = Ioc.Default.GetRequiredService<INavigationService>()
            .NavigateToResourceAsync("us" + MainComment.CommentUser.Id);
    }

    private async void SendReply_Click(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(ReplyText.Text) &&
            Ioc.Default.GetRequiredService<IAuthService>().IsLoggedIn)
        {
            try
            {
                // NOTE: Comment send functionality remains disabled by the existing risk-control boundary.
                ReplyText.Text = string.Empty;
                await Task.Delay(1000);
                _ = LoadFloorComments(false);
            }
            catch (Exception ex)
            {
                await ShowMessageDialogAsync("出现问题，评论失败", ex.Message);
            }
        }
        else if (string.IsNullOrWhiteSpace(ReplyText.Text))
        {
            await ShowMessageDialogAsync("评论不能为空", string.Empty);
        }
        else
        {
            await ShowMessageDialogAsync("请先登录", string.Empty);
        }
    }

    private static async Task ShowMessageDialogAsync(string title, string message)
    {
        var dialog = new FAContentDialog
        {
            Title = title,
            Content = message,
            CloseButtonText = "确定"
        };
        await dialog.ShowAsync();
    }

    private void LoadMore_Click(object? sender, RoutedEventArgs e) =>
        _ = LoadFloorComments(true);

    private void UserControl_Loaded(object? sender, RoutedEventArgs e)
    {
        FloorComments.CollectionChanged -= FloorComments_CollectionChanged;
        FloorComments.CollectionChanged += FloorComments_CollectionChanged;
        UpdateCommentPresentation(MainComment);
    }

    private void FloorCommentsExpander_Expanding(object? sender, CancelRoutedEventArgs e) =>
        _ = LoadFloorComments(false);

    private void FloorCommentsExpander_Collapsed(object? sender, RoutedEventArgs e) =>
        FloorComments.Clear();

    private void UserControl_Unloaded(object? sender, RoutedEventArgs e) =>
        FloorComments.CollectionChanged -= FloorComments_CollectionChanged;
}
