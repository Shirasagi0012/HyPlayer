using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using System;
using System.Collections.Generic;
using System.Linq;

namespace HyPlayer.UI.Controls;

/// <summary>
/// WrapPanel is a panel that position child control vertically or horizontally based on the orientation and when max width / max height is reached a new row (in case of horizontal) or column (in case of vertical) is created to fit new controls.
/// </summary>
public partial class AlignableWrapPanel : Panel
{
    static AlignableWrapPanel()
    {
        AffectsMeasure<AlignableWrapPanel>(
            HorizontalSpacingProperty,
            VerticalSpacingProperty,
            OrientationProperty,
            PaddingProperty,
            StretchChildProperty);
        AffectsArrange<AlignableWrapPanel>(
            HorizontalSpacingProperty,
            VerticalSpacingProperty,
            OrientationProperty,
            HorizontalContentAlignmentProperty,
            PaddingProperty,
            StretchChildProperty);
    }

    /// <summary>
    /// Gets or sets a uniform Horizontal distance (in pixels) between items when <see cref="Orientation"/> is set to Horizontal,
    /// or between columns of items when <see cref="Orientation"/> is set to Vertical.
    /// </summary>
    public double HorizontalSpacing
    {
        get => GetValue(HorizontalSpacingProperty);
        set => SetValue(HorizontalSpacingProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="HorizontalSpacing"/> dependency property.
    /// </summary>
    public static readonly StyledProperty<double> HorizontalSpacingProperty =
        AvaloniaProperty.Register<AlignableWrapPanel, double>(nameof(HorizontalSpacing));

    /// <summary>
    /// Gets or sets a uniform Vertical distance (in pixels) between items when <see cref="Orientation"/> is set to Vertical,
    /// or between rows of items when <see cref="Orientation"/> is set to Horizontal.
    /// </summary>
    public double VerticalSpacing
    {
        get => GetValue(VerticalSpacingProperty);
        set => SetValue(VerticalSpacingProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="VerticalSpacing"/> dependency property.
    /// </summary>
    public static readonly StyledProperty<double> VerticalSpacingProperty =
        AvaloniaProperty.Register<AlignableWrapPanel, double>(nameof(VerticalSpacing));

    /// <summary>
    /// Gets or sets the orientation of the WrapPanel.
    /// Horizontal means that child controls will be added horizontally until the width of the panel is reached, then a new row is added to add new child controls.
    /// Vertical means that children will be added vertically until the height of the panel is reached, then a new column is added.
    /// </summary>
    public Orientation Orientation
    {
        get => GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="Orientation"/> dependency property.
    /// </summary>
    public static readonly StyledProperty<Orientation> OrientationProperty =
        AvaloniaProperty.Register<AlignableWrapPanel, Orientation>(nameof(Orientation));

    public HorizontalAlignment HorizontalContentAlignment
    {
        get => GetValue(HorizontalContentAlignmentProperty);
        set => SetValue(HorizontalContentAlignmentProperty, value);
    }
    public static readonly StyledProperty<HorizontalAlignment> HorizontalContentAlignmentProperty =
        AvaloniaProperty.Register<AlignableWrapPanel, HorizontalAlignment>(nameof(HorizontalContentAlignment));
    /// <summary>
    /// Gets or sets the distance between the border and its child object.
    /// </summary>
    /// <returns>
    /// The dimensions of the space between the border and its child as a Thickness value.
    /// Thickness is a structure that stores dimension values using pixel measures.
    /// </returns>
    public Thickness Padding
    {
        get => GetValue(PaddingProperty);
        set => SetValue(PaddingProperty, value);
    }

    /// <summary>
    /// Identifies the Padding dependency property.
    /// </summary>
    /// <returns>The identifier for the <see cref="Padding"/> dependency property.</returns>
    public static readonly StyledProperty<Thickness> PaddingProperty =
        AvaloniaProperty.Register<AlignableWrapPanel, Thickness>(nameof(Padding));

    /// <summary>
    /// Gets or sets a value indicating how to arrange child items
    /// </summary>
    public StretchChild StretchChild
    {
        get => GetValue(StretchChildProperty);
        set => SetValue(StretchChildProperty, value);
    }

    /// <summary>
    /// Identifies the <see cref="StretchChild"/> dependency property.
    /// </summary>
    /// <returns>The identifier for the <see cref="StretchChild"/> dependency property.</returns>
    public static readonly StyledProperty<StretchChild> StretchChildProperty =
        AvaloniaProperty.Register<AlignableWrapPanel, StretchChild>(nameof(StretchChild));

    private readonly List<Row> _rows = new List<Row>();

    /// <inheritdoc />
    protected override Size MeasureOverride(Size availableSize)
    {
        var childAvailableSize = new Size(
            availableSize.Width - Padding.Left - Padding.Right,
            availableSize.Height - Padding.Top - Padding.Bottom);
        foreach (var child in Children)
        {
            child.Measure(childAvailableSize);
        }

        var requiredSize = UpdateRows(availableSize);
        return requiredSize;
    }

    /// <inheritdoc />
    protected override Size ArrangeOverride(Size finalSize)
    {
        if ((Orientation == Orientation.Horizontal && finalSize.Width < DesiredSize.Width) ||
            (Orientation == Orientation.Vertical && finalSize.Height < DesiredSize.Height))
        {
            // We haven't received our desired size. We need to refresh the rows.
            UpdateRows(finalSize);
        }

        if (_rows.Count > 0)
        {
            // Now that we have all the data, we do the actual arrange pass
            var childIndex = 0;
            foreach (var row in _rows)
            {
                var pos = row.ChildrenRects[0].Position;
                if (HorizontalContentAlignment is HorizontalAlignment.Center)
                {
                    pos.U = (finalSize.Width - row.Rect.Size.U) / 2 + Padding.Left;
                }
                else if (HorizontalContentAlignment is HorizontalAlignment.Right)
                {
                    pos.U = finalSize.Width - row.Rect.Size.U - Padding.Left;
                }

                foreach (var rect in row.ChildrenRects)
                {
                    var child = Children[childIndex++];


                    while (!child.IsVisible)
                    {
                        // Collapsed children are not added into the rows,
                        // we skip them.
                        child = Children[childIndex++];
                    }

                    var arrangeRect = new UvRect
                    {
                        Position = pos,
                        Size = new UvMeasure { U = rect.Size.U, V = row.Size.V },
                    };

                    var finalRect = arrangeRect.ToRect(Orientation);
                    child.Arrange(finalRect);
                    pos.U += rect.Size.U + HorizontalSpacing;
                }
            }
        }

        return finalSize;
    }

    private Size UpdateRows(Size availableSize)
    {
        _rows.Clear();

        var paddingStart = new UvMeasure(Orientation, Padding.Left, Padding.Top);
        var paddingEnd = new UvMeasure(Orientation, Padding.Right, Padding.Bottom);

        if (Children.Count == 0)
        {
            var emptySize = paddingStart.Add(paddingEnd).ToSize(Orientation);
            return emptySize;
        }

        var parentMeasure = new UvMeasure(Orientation, availableSize.Width, availableSize.Height);
        var spacingMeasure = new UvMeasure(Orientation, HorizontalSpacing, VerticalSpacing);
        var position = new UvMeasure(Orientation, Padding.Left, Padding.Top);

        var currentRow = new Row(new List<UvRect>(), default);
        var finalMeasure = new UvMeasure(Orientation, width: 0.0, height: 0.0);
        void ArrangeChild(Control child, bool isLast = false)
        {
            if (!child.IsVisible)
            {
                return; // if an item is collapsed, avoid adding the spacing
            }

            var desiredMeasure = new UvMeasure(Orientation, child.DesiredSize);
            if ((desiredMeasure.U + position.U + paddingEnd.U) > parentMeasure.U)
            {
                // next row!
                position.U = paddingStart.U;
                position.V += currentRow.Size.V + spacingMeasure.V;

                _rows.Add(currentRow);
                currentRow = new Row(new List<UvRect>(), default);
            }

            // Stretch the last item to fill the available space
            if (isLast)
            {
                desiredMeasure.U = parentMeasure.U - position.U;
            }

            currentRow.Add(position, desiredMeasure);

            // adjust the location for the next items
            position.U += desiredMeasure.U + spacingMeasure.U;
            finalMeasure.U = Math.Max(finalMeasure.U, position.U);
        }

        var lastIndex = Children.Count - 1;
        for (var i = 0; i < lastIndex; i++)
        {
            ArrangeChild(Children[i]);
        }

        ArrangeChild(Children[lastIndex], StretchChild == StretchChild.Last);
        if (currentRow.ChildrenRects.Count > 0)
        {
            _rows.Add(currentRow);
        }

        if (_rows.Count == 0)
        {
            var emptySize = paddingStart.Add(paddingEnd).ToSize(Orientation);
            return emptySize;
        }

        // Get max V here before computing final rect
        var lastRowRect = _rows.Last().Rect;
        finalMeasure.V = lastRowRect.Position.V + lastRowRect.Size.V;
        var finalRect = finalMeasure.Add(paddingEnd).ToSize(Orientation);
        return finalRect;
    }
}

/// <summary>
/// Options for whether the final child fills the remaining space in its row or column.
/// </summary>
public enum StretchChild
{
    /// <summary>Do not apply additional stretching.</summary>
    None,

    /// <summary>Stretch the final child to fill the remaining space.</summary>
    Last,
}