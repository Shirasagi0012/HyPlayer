using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Domain.Settings;

namespace HyPlayer;

/// <summary>
/// Desktop window host for the cross-platform Avalonia shell.
/// </summary>
public sealed partial class MainWindow : Window
{
    private UISettings? _uiSettings;

    public MainWindow()
    {
        InitializeComponent();
        UpdateMaximizeButtonGlyph();
        Opened += OnWindowOpened;
        Closed += OnWindowClosed;
    }

    public Control? MainContent
    {
        get => MainContentHost.Content as Control;
        set => MainContentHost.Content = value;
    }

    private void OnWindowOpened(object? sender, EventArgs e)
    {
        _uiSettings ??= Ioc.Default.GetService<UISettings>();
        if (_uiSettings is not null)
        {
            _uiSettings.PropertyChanged -= OnUISettingsPropertyChanged;
            _uiSettings.PropertyChanged += OnUISettingsPropertyChanged;
        }

        ApplyBackdropMaterial();
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        if (_uiSettings is not null)
            _uiSettings.PropertyChanged -= OnUISettingsPropertyChanged;
    }

    private void OnUISettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UISettings.AcrylicBackgroundStatus))
            Dispatcher.UIThread.Post(ApplyBackdropMaterial);
    }

    private void ApplyBackdropMaterial()
    {
        var preferAcrylic = _uiSettings?.AcrylicBackgroundStatus == true;
        TransparencyLevelHint = preferAcrylic
            ? [WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.Blur, WindowTransparencyLevel.None]
            : [WindowTransparencyLevel.Mica, WindowTransparencyLevel.AcrylicBlur, WindowTransparencyLevel.None];
        UpdateTransparentBackground();
    }

    private void UpdateTransparentBackground()
    {
        if (ActualTransparencyLevel == WindowTransparencyLevel.Mica ||
            ActualTransparencyLevel == WindowTransparencyLevel.AcrylicBlur ||
            ActualTransparencyLevel == WindowTransparencyLevel.Blur)
            Background = Brushes.Transparent;
        else
            ClearValue(BackgroundProperty);
    }

    private void OnMinimizeButtonClick(object? sender, RoutedEventArgs e) =>
        WindowState = WindowState.Minimized;

    private void OnMaximizeButtonClick(object? sender, RoutedEventArgs e)
    {
        WindowState = WindowState == WindowState.Maximized
            ? WindowState.Normal
            : WindowState.Maximized;
    }

    private void OnCloseButtonClick(object? sender, RoutedEventArgs e) => Close();

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);

        if (change.Property == WindowStateProperty && MaximizeButton is not null)
            UpdateMaximizeButtonGlyph();
        else if (change.Property == ActualTransparencyLevelProperty)
            UpdateTransparentBackground();
    }

    private void UpdateMaximizeButtonGlyph() =>
        MaximizeButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE739";
}
