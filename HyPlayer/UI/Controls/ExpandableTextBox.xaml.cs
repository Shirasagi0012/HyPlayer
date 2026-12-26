using System;
using System.Linq;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;

namespace HyPlayer.UI.Controls;

public sealed partial class ExpandableTextBox : UserControl
{
    public static readonly StyledProperty<string> ButtonTextProperty =
        AvaloniaProperty.Register<ExpandableTextBox, string>(nameof(ButtonText), "展开");

    public static readonly StyledProperty<bool> SelectableProperty =
        AvaloniaProperty.Register<ExpandableTextBox, bool>(nameof(Selectable), true);

    public static readonly StyledProperty<string?> TextProperty =
        AvaloniaProperty.Register<ExpandableTextBox, string?>(nameof(Text));

    public static readonly StyledProperty<int> MaxLinesProperty =
        AvaloniaProperty.Register<ExpandableTextBox, int>(nameof(MaxLines), 3);

    public static readonly StyledProperty<TextWrapping> TextWrappingProperty =
        AvaloniaProperty.Register<ExpandableTextBox, TextWrapping>(nameof(TextWrapping));

    private static readonly StyledProperty<int> ActualMaxLineProperty =
        AvaloniaProperty.Register<ExpandableTextBox, int>(nameof(ActualMaxLine), 7);

    private bool _isExpanded;

    public ExpandableTextBox()
    {
        InitializeComponent();
        MyTextBlock.LayoutUpdated += MyTextBlock_LayoutUpdated;
    }

    public string ButtonText
    {
        get => GetValue(ButtonTextProperty);
        set => SetValue(ButtonTextProperty, value);
    }

    public bool Selectable
    {
        get => GetValue(SelectableProperty);
        set => SetValue(SelectableProperty, value);
    }

    public string? Text
    {
        get => GetValue(TextProperty);
        set => SetValue(TextProperty, value);
    }

    public int MaxLines
    {
        get => GetValue(MaxLinesProperty);
        set => SetValue(MaxLinesProperty, value);
    }

    public TextWrapping TextWrapping
    {
        get => GetValue(TextWrappingProperty);
        set => SetValue(TextWrappingProperty, value);
    }

    public int ActualMaxLine
    {
        get => GetValue(ActualMaxLineProperty);
        private set => SetValue(ActualMaxLineProperty, value);
    }

    private void MyTextBlock_LayoutUpdated(object? sender, EventArgs e)
    {
        var isTrimmed = MyTextBlock.TextLayout.TextLines.LastOrDefault()?.HasCollapsed == true;
        ExpandButton.IsVisible = isTrimmed || _isExpanded;
    }

    private void ExpandOrCollapseText(object? sender, RoutedEventArgs e)
    {
        if (_isExpanded)
        {
            ButtonText = "展开";
            ActualMaxLine = MaxLines;
        }
        else
        {
            ButtonText = "收起";
            ActualMaxLine = int.MaxValue;
        }

        _isExpanded = !_isExpanded;
    }
}
