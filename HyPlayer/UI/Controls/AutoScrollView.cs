using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Avalonia.Threading;
using HyPlayer.UI.Controls.Primitives;
using System;
using System.Diagnostics;

namespace HyPlayer.UI.Controls;

/// <summary>
/// Displays a continuously scrolling duplicate of its child when the child exceeds the available width.
/// </summary>
public class AutoScrollView : RedirectVisualView
{
    private readonly DispatcherTimer _animationTimer = new(DispatcherPriority.Render)
    {
        Interval = TimeSpan.FromMilliseconds(16),
    };
    private readonly TranslateTransform _scrollTransform = new();
    private long _lastAnimationTimestamp;

    static AutoScrollView()
    {
        SpacingProperty.Changed.AddClassHandler<AutoScrollView>((sender, _) => sender.UpdateCloneLayout());
        IsPlayingProperty.Changed.AddClassHandler<AutoScrollView>((sender, _) => sender.UpdateAnimationState());
        ScrollingPixelsPreSecondProperty.Changed.AddClassHandler<AutoScrollView>((sender, _) => sender.UpdateCloneLayout());
    }

    public AutoScrollView()
    {
        RedirectVisualEnabled = false;
        _animationTimer.Tick += OnAnimationTick;
    }

    /// <summary>
    /// Space between each repeated child. Default value is 20.
    /// </summary>
    public double Spacing
    {
        get => GetValue(SpacingProperty);
        set => SetValue(SpacingProperty, value);
    }

    /// <summary>
    /// Play the animation when IsPlaying is true. Default value is true.
    /// </summary>
    public bool IsPlaying
    {
        get => GetValue(IsPlayingProperty);
        set => SetValue(IsPlayingProperty, value);
    }

    /// <summary>
    /// The pixels of the animation scroll per second. Default value is 30.
    /// </summary>
    public double ScrollingPixelsPreSecond
    {
        get => GetValue(ScrollingPixelsPreSecondProperty);
        set => SetValue(ScrollingPixelsPreSecondProperty, value);
    }

    public static readonly StyledProperty<double> SpacingProperty =
        AvaloniaProperty.Register<AutoScrollView, double>(nameof(Spacing), 20d, validate: value => value >= 0);

    public static readonly StyledProperty<bool> IsPlayingProperty =
        AvaloniaProperty.Register<AutoScrollView, bool>(nameof(IsPlaying), true);

    public static readonly StyledProperty<double> ScrollingPixelsPreSecondProperty =
        AvaloniaProperty.Register<AutoScrollView, double>(nameof(ScrollingPixelsPreSecond), 30d, validate: value => value > 0);

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        base.OnApplyTemplate(e);

        if (ChildHost is not null)
            ChildHost.RenderTransform = _scrollTransform;

        UpdateAnimationState();
    }

    protected override void OnAttachVisuals()
    {
        UpdateCloneLayout();
        StartAnimation();
    }

    protected override void OnDetachVisuals()
    {
        StopAnimation();
    }

    protected override void OnUpdateSize()
    {
        Dispatcher.UIThread.Post(UpdateAnimationState, DispatcherPriority.Render);
    }

    private void UpdateAnimationState()
    {
        if (!IsVisualTreeAttached || !IsPlaying || ChildPresenter is null || ChildHost is null)
        {
            RedirectVisualEnabled = false;
            return;
        }

        var childWidth = ChildPresenter.Bounds.Width;
        var viewportWidth = ChildHost.Bounds.Width;
        RedirectVisualEnabled = childWidth > viewportWidth && viewportWidth > 0;
    }

    private void UpdateCloneLayout()
    {
        if (ChildPresenter is null || ChildClone is null)
            return;

        var childBounds = ChildPresenter.Bounds;
        ChildClone.Width = childBounds.Width;
        ChildClone.Height = childBounds.Height;
        Canvas.SetLeft(ChildClone, childBounds.Width + Spacing);
        Canvas.SetTop(ChildClone, 0);
    }

    private void StartAnimation()
    {
        UpdateCloneLayout();
        _lastAnimationTimestamp = Stopwatch.GetTimestamp();
        _animationTimer.Start();
    }

    private void StopAnimation()
    {
        _animationTimer.Stop();
        _scrollTransform.X = 0;
    }

    private void OnAnimationTick(object? sender, EventArgs e)
    {
        if (ChildPresenter is null)
            return;

        var now = Stopwatch.GetTimestamp();
        var elapsedSeconds = (now - _lastAnimationTimestamp) / (double)Stopwatch.Frequency;
        _lastAnimationTimestamp = now;

        var cycleWidth = ChildPresenter.Bounds.Width + Spacing;
        if (cycleWidth <= 0)
            return;

        _scrollTransform.X -= elapsedSeconds * ScrollingPixelsPreSecond;
        while (_scrollTransform.X <= -cycleWidth)
            _scrollTransform.X += cycleWidth;
    }
}
