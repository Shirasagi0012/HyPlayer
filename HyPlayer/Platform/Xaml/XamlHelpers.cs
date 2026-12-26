using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Domain.Settings;

namespace HyPlayer.Platform.Xaml;

/// <summary>
/// Static XAML binding helpers.
/// </summary>
public static class XamlHelpers
{
    public static Setting Setting => Ioc.Default.GetRequiredService<Setting>();

    public static UISettings UISettings => Ioc.Default.GetRequiredService<UISettings>();

    public static string LoopbackCommand =>
        "CheckNetIsolation LoopbackExempt -a -n=\"HyPlayer\"";

    public static void UIElement_RightTapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control control) return;
        var flyout = control.ContextFlyout ?? FlyoutBase.GetAttachedFlyout(control);
        if (flyout is PopupFlyoutBase popup)
            popup.ShowAt(control, true);
        else
            flyout?.ShowAt(control);
    }
}
