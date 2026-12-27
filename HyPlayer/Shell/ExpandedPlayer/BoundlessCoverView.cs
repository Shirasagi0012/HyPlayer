#nullable enable
using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace HyPlayer.Shell.ExpandedPlayer;

/// <summary>
/// Masks the live artwork visual with a smooth sine-eased horizontal fade-out on the right edge
/// so both static covers and dynamic covers blend seamlessly into the boundless background.
/// </summary>
public sealed class BoundlessCoverView : ContentControl
{
    public BoundlessCoverView()
    {
        Background = Brushes.Transparent;
        var brush = new LinearGradientBrush
        {
            StartPoint = new RelativePoint(0, 0, RelativeUnit.Relative),
            EndPoint = new RelativePoint(1, 0, RelativeUnit.Relative)
        };
        brush.GradientStops.Add(new GradientStop(Colors.White, 0.0));
        brush.GradientStops.Add(new GradientStop(Colors.White, 0.48));
        const int steps = 8;
        for (var i = 1; i <= steps; i++)
        {
            var t = (double)i / steps;
            var eased = 0.5 * (1.0 - Math.Cos(Math.PI * t)); // Sine EaseInOut
            var alpha = (byte)Math.Clamp(Math.Round((1.0 - eased) * 255.0), 0, 255);
            brush.GradientStops.Add(new GradientStop(Color.FromArgb(alpha, 255, 255, 255), 0.48 + 0.52 * t));
        }
        OpacityMask = brush;
    }
}
