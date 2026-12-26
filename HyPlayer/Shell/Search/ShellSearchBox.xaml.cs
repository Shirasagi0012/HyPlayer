using System;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;

namespace HyPlayer.Shell.Search;

public sealed partial class ShellSearchBox : UserControl
{
    private readonly ShellSearchViewModel _viewModel = Ioc.Default.GetRequiredService<ShellSearchViewModel>();
    private CancellationTokenSource? _suggestionCts;

    public ShellSearchBox()
    {
        InitializeComponent();
    }

    internal bool FocusSearch() => SearchAutoSuggestBox.Focus();

    private async void SearchBox_TextChanged(object? sender, TextChangedEventArgs args)
    {
        _suggestionCts?.Cancel();
        _suggestionCts?.Dispose();
        _suggestionCts = new CancellationTokenSource();
        var token = _suggestionCts.Token;
        var keyword = SearchAutoSuggestBox.Text;
        if (string.IsNullOrWhiteSpace(keyword))
        {
            SearchAutoSuggestBox.ItemsSource = null;
            return;
        }

        try
        {
            await Task.Delay(250, token);
            var suggestions = await _viewModel.GetSuggestionsAsync(keyword, token);
            if (!token.IsCancellationRequested && SearchAutoSuggestBox.Text == keyword)
                SearchAutoSuggestBox.ItemsSource = suggestions;
        }
        catch (OperationCanceledException)
        {
        }
    }

    private void SearchBox_LostFocus(object? sender, RoutedEventArgs e)
    {
        _suggestionCts?.Cancel();
        SearchAutoSuggestBox.ItemsSource = null;
    }

    private void SearchBox_Unloaded(object? sender, RoutedEventArgs e)
    {
        _suggestionCts?.Cancel();
        _suggestionCts?.Dispose();
        _suggestionCts = null;
    }

    private void SearchBox_KeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        var text = SearchAutoSuggestBox.Text;
        if (!string.IsNullOrWhiteSpace(text))
        {
            _viewModel.NavigateToSearch(text);
            e.Handled = true;
        }
    }

    private void SearchBox_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (SearchAutoSuggestBox.SelectedItem is string selected)
            SearchAutoSuggestBox.Text = selected;
    }
}
