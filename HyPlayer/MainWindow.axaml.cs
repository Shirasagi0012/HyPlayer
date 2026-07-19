using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.NeteaseApi;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Recommend;
using HyPlayer.Services.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Linq;

namespace HyPlayer;

/// <summary>
/// Desktop window boundary for the application title bar and migrated MainPage shell.
/// </summary>
public sealed partial class MainWindow : Window
{
    private readonly INavigationService _navigation;
    private readonly INotificationService _notification;
    private readonly NeteaseCloudMusicApiHandler _api;
    private FAFrame? _navigationFrame;

    public MainWindow()
    {
        InitializeComponent();
        UpdateMaximizeButtonGlyph();
        _navigation = Ioc.Default.GetRequiredService<INavigationService>();
        _notification = Ioc.Default.GetRequiredService<INotificationService>();
        _api = Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
    }

    public event EventHandler? PaneButtonClickRequested;

    public event EventHandler<string>? SearchSubmitted;

    public Control? MainContent
    {
        get => MainContentHost.Content as Control;
        set => MainContentHost.Content = value;
    }

    public void AttachNavigationFrame(FAFrame frame)
    {
        if (ReferenceEquals(_navigationFrame, frame))
            return;

        if (_navigationFrame is not null)
            _navigationFrame.Navigated -= OnNavigationFrameNavigated;

        _navigationFrame = frame;
        _navigationFrame.Navigated += OnNavigationFrameNavigated;
        UpdateBackButtonState();
    }

    private void OnNavigationFrameNavigated(object sender, FANavigationEventArgs e) =>
        UpdateBackButtonState();

    private void UpdateBackButtonState()
    {
        BackButton.IsVisible = _navigationFrame?.CanGoBack == true;
        BackButton.IsEnabled = BackButton.IsVisible;
    }

    private void OnBackButtonClick(object? sender, RoutedEventArgs e)
    {
        _navigation.NavigateBack();
        UpdateBackButtonState();
    }

    private void OnPaneButtonClick(object? sender, RoutedEventArgs e) =>
        PaneButtonClickRequested?.Invoke(this, EventArgs.Empty);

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

    private void OnSearchKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || string.IsNullOrWhiteSpace(SearchAutoSuggestBox.Text))
            return;

        SearchSubmitted?.Invoke(this, SearchAutoSuggestBox.Text);
        e.Handled = true;
    }

    private void OnSearchSelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (SearchAutoSuggestBox.SelectedItem is string selectedItem)
            SearchAutoSuggestBox.Text = selectedItem;
    }

    private void OnSearchLostFocus(object? sender, RoutedEventArgs e) =>
        SearchAutoSuggestBox.ItemsSource = null;

    private async void OnSearchTextChanged(object? sender, TextChangedEventArgs e)
    {
        var searchText = SearchAutoSuggestBox.Text;
        if (string.IsNullOrWhiteSpace(searchText))
        {
            SearchAutoSuggestBox.ItemsSource = null;
            return;
        }

        var result = await _api.RequestAsync(
            NeteaseApis.SearchSuggestionApi,
            new SearchSuggestionRequest { Keyword = searchText });
        if (result.IsError)
        {
            _notification.ShowMessage("获取推荐词失败", result.Error?.Message);
            return;
        }

        if (!string.Equals(SearchAutoSuggestBox.Text, searchText, StringComparison.Ordinal))
            return;

        SearchAutoSuggestBox.ItemsSource = result.Value.Result?.AllMatch?
            .Select(item => item.Keyword)
            .ToList();
    }
}
