using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;

namespace HyPlayer;

/// <summary>
/// Desktop window host for the cross-platform Avalonia shell.
/// </summary>
public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        UpdateMaximizeButtonGlyph();
    }

    public Control? MainContent
    {
        get => MainContentHost.Content as Control;
        set => MainContentHost.Content = value;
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
    }

    private void UpdateMaximizeButtonGlyph() =>
        MaximizeButton.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE739";
}
