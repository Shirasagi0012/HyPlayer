using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;

namespace HyPlayer.UI.Behaviors;

public static class HorizontalWheelScroll
{
    public static readonly AttachedProperty<bool> IsAnimatedProperty =
        AvaloniaProperty.RegisterAttached<ScrollViewer, bool>(
            "IsAnimated",
            typeof(HorizontalWheelScroll));

    static HorizontalWheelScroll()
    {
        IsAnimatedProperty.Changed.AddClassHandler<ScrollViewer>(OnIsAnimatedChanged);
    }

    public static bool GetIsAnimated(ScrollViewer viewer) => viewer.GetValue(IsAnimatedProperty);

    public static void SetIsAnimated(ScrollViewer viewer, bool value) => viewer.SetValue(IsAnimatedProperty, value);

    private static void OnIsAnimatedChanged(ScrollViewer viewer, AvaloniaPropertyChangedEventArgs e)
    {
        viewer.PointerWheelChanged -= OnPointerWheelChanged;
        if (e.NewValue is true)
            viewer.PointerWheelChanged += OnPointerWheelChanged;
    }

    private static void OnPointerWheelChanged(object? sender, PointerWheelEventArgs e)
    {
        if (sender is not ScrollViewer viewer)
            return;

        var deltaY = e.Delta.Y;
        if (Math.Abs(deltaY) < 0.001 || Math.Abs(e.Delta.X) > 0.001)
            return;

        var maxOffset = Math.Max(0, viewer.Extent.Width - viewer.Viewport.Width);
        if (maxOffset <= 0)
            return;

        var nextX = Math.Clamp(viewer.Offset.X - deltaY * 80, 0, maxOffset);
        viewer.Offset = new Vector(nextX, viewer.Offset.Y);
        e.Handled = true;
    }
}
