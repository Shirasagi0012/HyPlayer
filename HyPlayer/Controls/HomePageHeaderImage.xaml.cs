#nullable enable
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Microsoft.Toolkit.Uwp.UI.Controls;
using System;

namespace HyPlayer.Controls;

public sealed partial class HomePageHeaderImage : UserControl
{
    private const double GradientSize = 120;

    public HomePageHeaderImage()
    {
        InitializeComponent();
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        UpdateBottomGradient(Bounds.Height);
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        ResetImage(HeroImage);
        ResetImage(HeroOverlayImage);
    }

    private void OnSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        UpdateBottomGradient(e.NewSize.Height);
    }

    private void OnImageOpened(object sender, ImageExOpenedEventArgs e)
    {
        AnimateImage();
    }

    private void AnimateImage()
    {
        HeroImage.Opacity = 1;
        HeroOverlayImage.Opacity = 0.5;
        SetScale(HeroImage, 1);
        SetScale(HeroOverlayImage, 1);
    }

    private void UpdateBottomGradient(double height)
    {
        if (height <= 0 ||
            ImageGrid.OpacityMask is not LinearGradientBrush mask ||
            mask.GradientStops.Count < 3)
            return;

        mask.GradientStops[1].Offset = Math.Clamp((height - GradientSize) / height, 0, 1);
    }

    private static void ResetImage(ImageEx image)
    {
        image.Opacity = 0;
        SetScale(image, 1.1);
    }

    private static void SetScale(ImageEx image, double scale)
    {
        if (image.RenderTransform is ScaleTransform transform)
        {
            transform.ScaleX = scale;
            transform.ScaleY = scale;
        }
    }
}
