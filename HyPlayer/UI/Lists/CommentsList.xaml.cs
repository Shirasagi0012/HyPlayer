using Avalonia.Controls;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using ObservableCollections;

namespace HyPlayer.UI.Lists;

public sealed partial class CommentsList : UserControl
{
    private NotifyCollectionChangedSynchronizedViewList<CommentBase>? _comments;
    private bool _isLoadingMore;

    public CommentsList()
    {
        InitializeComponent();
    }

    public NotifyCollectionChangedSynchronizedViewList<CommentBase>? Comments
    {
        get => _comments;
        set
        {
            if (ReferenceEquals(_comments, value)) return;
            _comments = value;
            CommentsContainer.ItemsSource = value;
        }
    }

    public ISupportIncrementalLoading? IncrementalSource { get; set; }

    public ScrollViewer CommentPresentScrollViewer => CommentsScrollViewer;

    private async void CommentsScrollViewer_ScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (_isLoadingMore || IncrementalSource is not { HasMoreItems: true } incrementalSource)
            return;

        var remaining = CommentsScrollViewer.Extent.Height - CommentsScrollViewer.Viewport.Height - CommentsScrollViewer.Offset.Y;
        if (remaining > 200)
            return;

        _isLoadingMore = true;
        try
        {
            await incrementalSource.LoadMoreItemsAsync(20);
        }
        finally
        {
            _isLoadingMore = false;
        }
    }
}
