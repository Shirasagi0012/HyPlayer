using System.ComponentModel;
using AsyncAwaitBestPractices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using HyPlayer.Application.Loading;

namespace HyPlayer.UI.Controls;

public sealed partial class LoadStateView : UserControl
{
    public static readonly StyledProperty<LoadState?> StateProperty =
        AvaloniaProperty.Register<LoadStateView, LoadState?>(nameof(State));

    public static readonly StyledProperty<double> RingSizeProperty =
        AvaloniaProperty.Register<LoadStateView, double>(nameof(RingSize), 32d);

    private bool _isLoaded;
    private LoadState? _subscribed;

    public LoadStateView()
    {
        InitializeComponent();
    }

    public LoadState? State
    {
        get => GetValue(StateProperty);
        set => SetValue(StateProperty, value);
    }

    public double RingSize
    {
        get => GetValue(RingSizeProperty);
        set => SetValue(RingSizeProperty, value);
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == StateProperty)
            OnStateChanged(change.OldValue as LoadState);
        else if (change.Property == RingSizeProperty)
            ApplyRingSize();
    }

    private void OnStateChanged(LoadState? previous)
    {
        if (previous is not null && ReferenceEquals(previous, _subscribed))
            Unsubscribe();

        if (_isLoaded)
            Subscribe();
        Render();
    }

    private void LoadStateView_Loaded(object? sender, RoutedEventArgs e)
    {
        _isLoaded = true;
        ApplyRingSize();
        Subscribe();
        Render();
    }

    private void LoadStateView_Unloaded(object? sender, RoutedEventArgs e)
    {
        _isLoaded = false;
        Unsubscribe();
    }

    private void Subscribe()
    {
        if (ReferenceEquals(_subscribed, State))
            return;

        Unsubscribe();
        _subscribed = State;
        if (_subscribed is not null)
            _subscribed.PropertyChanged += State_PropertyChanged;
    }

    private void Unsubscribe()
    {
        if (_subscribed is null)
            return;

        _subscribed.PropertyChanged -= State_PropertyChanged;
        _subscribed = null;
    }

    private void State_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
            Render();
        else
            Dispatcher.UIThread.Post(Render);
    }

    private void ApplyRingSize()
    {
        if (Ring is null)
            return;

        Ring.Width = RingSize;
        Ring.Height = RingSize;
    }

    private void Render()
    {
        if (ContentPanel is null)
            return;

        var state = State;
        if (state is not { IsVisible: true })
        {
            Ring.IsActive = false;
            ContentPanel.Opacity = 0;
            IsVisible = false;
            return;
        }

        var loading = state.IsLoading;
        Ring.IsActive = loading;
        Ring.IsVisible = loading;
        TitleText.Text = state.Title;
        var detail = state.Detail;
        DetailText.Text = detail;
        DetailText.IsVisible = loading || detail.Length > 0;
        RetryButton.IsVisible = state.CanRetry;
        IsVisible = true;
        ContentPanel.Opacity = 1;
    }

    private void RetryButton_Click(object? sender, RoutedEventArgs e)
    {
        State?.RetryAsync().SafeFireAndForget();
    }
}
