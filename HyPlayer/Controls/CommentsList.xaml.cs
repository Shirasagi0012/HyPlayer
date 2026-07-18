using System.Collections.ObjectModel;
using Avalonia;
using Avalonia.Controls;
using HyPlayer.Classes;

namespace HyPlayer.Controls;

public sealed partial class CommentsList : UserControl
{
    public static readonly StyledProperty<ObservableCollection<Comment>> CommentsProperty =
        AvaloniaProperty.Register<CommentsList, ObservableCollection<Comment>>(nameof(Comments));

    public CommentsList()
    {
        InitializeComponent();
        Comments = [];
    }

    public ObservableCollection<Comment> Comments
    {
        get => GetValue(CommentsProperty);
        set => SetValue(CommentsProperty, value);
    }

    public ScrollViewer CommentPresentScrollViewer => CommentScrollViewer;
}
