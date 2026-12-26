using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Metadata;
using Avalonia.Controls.Presenters;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Shapes;
using Avalonia.Media;

namespace HyPlayer.UI.Controls.Primitives;

[TemplatePart("PART_LayoutRoot", typeof(Border))]
[TemplatePart("PART_ChildHost", typeof(Canvas))]
[TemplatePart("PART_ChildPresenter", typeof(ContentPresenter))]
[TemplatePart("PART_ChildClone", typeof(Rectangle))]
public class RedirectVisualView : ContentControl
{
    private bool _redirectVisualEnabled = true;
    private bool _isAttachedToVisualTree;
    private bool _visualsAttached;

    protected virtual bool ChildVisualBrushOffsetEnabled => true;

    protected bool MeasureChildInBoundingBox
    {
        get;
        set
        {
            if (field != value)
            {
                field = value;
                InvalidateMeasure();
            }
        }
    } = true;

    protected bool RedirectVisualAttached => _visualsAttached;

    protected bool IsVisualTreeAttached => _isAttachedToVisualTree;

    protected bool RedirectVisualEnabled
    {
        get => _redirectVisualEnabled;
        set
        {
            if (_redirectVisualEnabled == value)
                return;

            _redirectVisualEnabled = value;
            UpdateRedirectVisualState();
        }
    }

    // Retain the original public content contract while using Avalonia's ContentControl pipeline.
    public Control? Child
    {
        get => Content as Control;
        set => Content = value;
    }

    protected Border? LayoutRoot { get; private set; }

    protected Canvas? ChildHost { get; private set; }

    protected ContentPresenter? ChildPresenter { get; private set; }

    protected Rectangle? ChildClone { get; private set; }

    protected override void OnApplyTemplate(TemplateAppliedEventArgs e)
    {
        DetachVisuals();
        base.OnApplyTemplate(e);

        if (ChildPresenter is not null)
            ChildPresenter.PropertyChanged -= OnChildPresenterPropertyChanged;

        LayoutRoot = e.NameScope.Find<Border>("PART_LayoutRoot");
        ChildHost = e.NameScope.Find<Canvas>("PART_ChildHost");
        ChildPresenter = e.NameScope.Find<ContentPresenter>("PART_ChildPresenter");
        ChildClone = e.NameScope.Find<Rectangle>("PART_ChildClone");

        if (ChildPresenter is not null)
            ChildPresenter.PropertyChanged += OnChildPresenterPropertyChanged;

        if (ChildClone?.Fill is VisualBrush brush)
            brush.Visual = ChildPresenter;

        UpdateRedirectVisualState();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _isAttachedToVisualTree = true;
        UpdateRedirectVisualState();
        OnUpdateSize();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        DetachVisuals();
        _isAttachedToVisualTree = false;
        base.OnDetachedFromVisualTree(e);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == BoundsProperty || change.Property == PaddingProperty)
            OnUpdateSize();
    }

    protected virtual void OnAttachVisuals()
    {
    }

    protected virtual void OnDetachVisuals()
    {
    }

    protected virtual void OnUpdateSize()
    {
    }

    private void OnChildPresenterPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == BoundsProperty)
            OnUpdateSize();
    }

    private void UpdateRedirectVisualState()
    {
        if (!_redirectVisualEnabled || !_isAttachedToVisualTree)
        {
            DetachVisuals();
            return;
        }

        AttachVisuals();
    }

    private void AttachVisuals()
    {
        if (_visualsAttached)
            return;

        _visualsAttached = true;
        if (ChildClone is not null)
            ChildClone.IsVisible = true;

        OnAttachVisuals();
    }

    private void DetachVisuals()
    {
        if (!_visualsAttached)
            return;

        _visualsAttached = false;
        if (ChildClone is not null)
            ChildClone.IsVisible = false;

        OnDetachVisuals();
    }
}
