using Avalonia;
using Avalonia.Controls;

//https://go.microsoft.com/fwlink/?LinkId=234236 上介绍了“用户控件”项模板

namespace HyPlayer.UI.Controls;

public sealed partial class ScrollingTextBlock : UserControl
{
    // Retain the original public property name for existing bindings.
    public static readonly StyledProperty<double> HorizontalofsetProperty =
        AvaloniaProperty.Register<ScrollingTextBlock, double>(nameof(Horizontalofset));

    static ScrollingTextBlock()
    {
        HorizontalofsetProperty.Changed.AddClassHandler<ScrollingTextBlock>(
            (sender, args) => sender.UpdateHorizontalOffset(args.GetNewValue<double>()));
    }


    public ScrollingTextBlock()
    {
        InitializeComponent();
    }

    public string Text
    {
        set => Tb.Text = value;
    }

    public double Horizontalofset
    {
        get => GetValue(HorizontalofsetProperty);
        set => SetValue(HorizontalofsetProperty, value);
    }

    private void UpdateHorizontalOffset(double offset)
    {
        var scrollableWidth = scrolviewer.Extent.Width - scrolviewer.Viewport.Width;
        if (offset != 0 || scrollableWidth > offset)
        {
            scrolviewer.Offset = new Vector(offset, scrolviewer.Offset.Y);
        }
    }
}