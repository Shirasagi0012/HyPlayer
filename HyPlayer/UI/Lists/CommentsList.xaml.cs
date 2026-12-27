using Avalonia;
using Avalonia.Controls;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using ObservableCollections;

namespace HyPlayer.UI.Lists;

public sealed partial class CommentsList : UserControl
{
    public static readonly StyledProperty<NotifyCollectionChangedSynchronizedViewList<CommentBase>?> CommentsProperty =
        AvaloniaProperty.Register<CommentsList, NotifyCollectionChangedSynchronizedViewList<CommentBase>?>(
            nameof(Comments));

    private bool _isLoadingMore;

    public CommentsList()
    {
        InitializeComponent();
    }

    public NotifyCollectionChangedSynchronizedViewList<CommentBase>? Comments
    {
        get => GetValue(CommentsProperty);
        set => SetValue(CommentsProperty, value);
    }

    public ISupportIncrementalLoading? IncrementalSource { get; set; }

    public ScrollViewer CommentPresentScrollViewer => CommentsScrollViewer;

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == CommentsProperty)
            CommentsContainer.ItemsSource = change.GetNewValue<NotifyCollectionChangedSynchronizedViewList<CommentBase>?>();
    }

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
