#nullable enable
using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Shapes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;

namespace HyPlayer.UI.Controls.Primitives;

public sealed class FluidBar : Grid
{
    public static readonly StyledProperty<IBrush?> BarBrushProperty =
        AvaloniaProperty.Register<FluidBar, IBrush?>(nameof(BarBrush));

    public static readonly StyledProperty<double> ValueProperty =
        AvaloniaProperty.Register<FluidBar, double>(nameof(Value), 0d);

    private const double IdleScale = 0.5;

    private readonly Grid _bar = new() { Height = 8, VerticalAlignment = VerticalAlignment.Center };
    private readonly Border _track = new() { CornerRadius = new CornerRadius(4), Opacity = 0.25 };
    private readonly Border _fill = new() { CornerRadius = new CornerRadius(4), HorizontalAlignment = HorizontalAlignment.Left, Width = 0 };
    private readonly ScaleTransform _scale = new(1, IdleScale);
    private Ellipse? _thumb;

    private double _dragValue;
    private bool _isHovering;
    private bool _glowing;

    static FluidBar()
    {
        BarBrushProperty.Changed.AddClassHandler<FluidBar>((bar, _) => bar.OnBarBrushChanged());
        ValueProperty.Changed.AddClassHandler<FluidBar>((bar, _) =>
        {
            if (!bar.IsDragging) bar.UpdateFill();
        });
    }

    public FluidBar()
    {
        Height = 24;
        Background = Brushes.Transparent;
        _bar.RenderTransformOrigin = new RelativePoint(0.5, 0.5, RelativeUnit.Relative);
        _bar.RenderTransform = _scale;
        _bar.Children.Add(_track);
        _bar.Children.Add(_fill);
        Children.Add(_bar);

        _bar.SizeChanged += (_, _) => UpdateFill();
        PointerEntered += OnPointerEntered;
        PointerExited += OnPointerExited;
        PointerPressed += OnPointerPressed;
        PointerMoved += OnPointerMoved;
        PointerReleased += OnPointerReleased;
        PointerCaptureLost += OnPointerCaptureLost;
        Tapped += (_, e) => e.Handled = true;
        DoubleTapped += (_, e) => e.Handled = true;
    }

    public event Action<double>? ValueDragging;
    public event Action<double>? ValueCommitted;

    internal void DockToBottom()
    {
        Height = 20;
        _bar.Height = 6;
        _bar.VerticalAlignment = VerticalAlignment.Bottom;
        _bar.RenderTransformOrigin = new RelativePoint(0.5, 1, RelativeUnit.Relative);
        _track.CornerRadius = _fill.CornerRadius = new CornerRadius(0);
        _thumb = new Ellipse
        {
            Width = 10,
            Height = 10,
            Fill = BarBrush,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            IsVisible = false,
            IsHitTestVisible = false
        };
        Children.Add(_thumb);
    }

    public IBrush? BarBrush
    {
        get => GetValue(BarBrushProperty);
        set => SetValue(BarBrushProperty, value);
    }

    public bool IsDragging { get; private set; }

    public double Value
    {
        get => GetValue(ValueProperty);
        set => SetValue(ValueProperty, Math.Clamp(double.IsNaN(value) ? 0 : value, 0, 1));
    }

    public bool IsGlowing
    {
        get => _glowing;
        set
        {
            if (_glowing == value) return;
            _glowing = value;
            RefreshScale();
            _fill.BoxShadow = value && BarBrush is ISolidColorBrush sb
                ? new BoxShadows(new BoxShadow { Blur = 10, Color = sb.Color, Spread = 1 })
                : default;
        }
    }

    private void OnBarBrushChanged()
    {
        _track.Background = BarBrush;
        _fill.Background = BarBrush;
        if (_thumb is not null) _thumb.Fill = BarBrush;
        if (_glowing && BarBrush is ISolidColorBrush sb)
            _fill.BoxShadow = new BoxShadows(new BoxShadow { Blur = 10, Color = sb.Color, Spread = 1 });
    }

    private void UpdateFill()
    {
        var width = _bar.Bounds.Width;
        if (width <= 0) return;
        var v = Math.Clamp(IsDragging ? _dragValue : Value, 0, 1);
        _fill.Width = width * v;
        if (_thumb is not null)
            _thumb.Margin = new Thickness(Math.Clamp(_fill.Width - 5, 0, Math.Max(0, width - 10)), 0, 0, 0);
    }

    private void RefreshScale()
    {
        if (_thumb is not null) _thumb.IsVisible = _isHovering || IsDragging;
        _scale.ScaleY = _isHovering || IsDragging || _glowing ? 1.0 : IdleScale;
    }

    private double GetPointerValue(PointerEventArgs e)
    {
        var width = _bar.Bounds.Width;
        if (width <= 0) return Value;
        return Math.Clamp(e.GetPosition(_bar).X / width, 0, 1);
    }

    private void OnPointerEntered(object? sender, PointerEventArgs e)
    {
        _isHovering = true;
        RefreshScale();
    }

    private void OnPointerExited(object? sender, PointerEventArgs e)
    {
        _isHovering = false;
        RefreshScale();
    }

    private void OnPointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Mouse && !e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)
            return;
        e.Pointer.Capture(this);
        IsDragging = true;
        _dragValue = GetPointerValue(e);
        UpdateFill();
        RefreshScale();
        ValueDragging?.Invoke(_dragValue);
        e.Handled = true;
    }

    private void OnPointerMoved(object? sender, PointerEventArgs e)
    {
        if (!IsDragging) return;
        _dragValue = GetPointerValue(e);
        UpdateFill();
        ValueDragging?.Invoke(_dragValue);
        e.Handled = true;
    }

    private void OnPointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!IsDragging) return;
        _dragValue = GetPointerValue(e);
        EndDrag();
        e.Pointer.Capture(null);
        e.Handled = true;
    }

    private void OnPointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (IsDragging) EndDrag();
    }

    private void EndDrag()
    {
        IsDragging = false;
        Value = _dragValue;
        UpdateFill();
        RefreshScale();
        ValueCommitted?.Invoke(Value);
    }
}
