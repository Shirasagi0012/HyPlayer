#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using HyPlayer.Application.Notifications;
using HyPlayer.Domain.Lyrics;
using HyPlayer.Platform.SystemServices;
using ObservableCollections;

namespace HyPlayer.UI.Dialogs;

public sealed partial class LyricShareDialog : FAContentDialog
{
    protected override Type StyleKeyOverride => typeof(FAContentDialog);

    private readonly Dictionary<SongLyric, string> _outputLines = new();
    private List<SongLyric> _lyrics = [];

    public LyricShareDialog()
    {
        ShareLyricItemView = ShareLyricItem.ToNotifyCollectionChanged();
        InitializeComponent();
        MainListView.ItemsSource = ShareLyricItemView;
        Closed += LyricShareDialog_Closed;
    }

    public List<SongLyric> Lyrics
    {
        get => _lyrics;
        set
        {
            _lyrics = value ?? [];
            LoadLyricsList();
        }
    }

    public ObservableList<LyricShareItem> ShareLyricItem { get; } = [];
    public NotifyCollectionChangedSynchronizedViewList<LyricShareItem> ShareLyricItemView { get; }

    private void LoadLyricsList()
    {
        ShareLyricItem.Clear();
        var items = new List<LyricShareItem>(Lyrics.Count * 2);
        foreach (var songLyric in Lyrics)
        {
            items.Add(new LyricShareItem
            {
                Type = LyricShareItemType.Original,
                Text = songLyric.LyricLine.CurrentLyric,
                Time = songLyric.LyricLine.StartTime,
                OriginalLyric = songLyric
            });
            if (songLyric.HaveTranslation)
            {
                items.Add(new LyricShareItem
                {
                    Type = LyricShareItemType.Translation,
                    Text = songLyric.Translation,
                    Time = songLyric.LyricLine.StartTime,
                    OriginalLyric = songLyric
                });
            }
        }
        ShareLyricItem.AddRange(items);
    }

    private void ContentDialog_PrimaryButtonClick(FAContentDialog sender, FAContentDialogButtonClickEventArgs args)
    {
        _outputLines.Clear();
        var output = LoadSelectedText();
        _ = AvaloniaPlatformBridge.TryCopyTextAsync(output);
        Ioc.Default.GetRequiredService<INotificationService>().ShowMessage("成功复制");
    }

    private string LoadSelectedText()
    {
        var items = MainListView.SelectedItems?.OfType<LyricShareItem>().ToList() ?? [];
        var format = TextBoxOutputFormat.Text ?? "{$ORIGINAL}{$NEWLINE}";
        foreach (var item in items)
        {
            if (!_outputLines.ContainsKey(item.OriginalLyric))
                _outputLines[item.OriginalLyric] = format
                    .Replace("{$NEWLINE}", Environment.NewLine)
                    .Replace("{$TIME}", item.OriginalLyric.LyricLine.StartTime.ToString(@"mm\:ss\.ff"));
            _outputLines[item.OriginalLyric] = item.Type switch
            {
                LyricShareItemType.Original => _outputLines[item.OriginalLyric].Replace("{$ORIGINAL}", item.Text),
                LyricShareItemType.Translation => _outputLines[item.OriginalLyric].Replace("{$TRANSLATION}", item.Text),
                LyricShareItemType.Romaji => _outputLines[item.OriginalLyric].Replace("{$ROMAJI}", item.Text),
                _ => _outputLines[item.OriginalLyric]
            };
        }

        var cleaned = _outputLines
            .OrderBy(t => t.Key.LyricLine.StartTime)
            .Select(t => t.Value
                .Replace("{$ORIGINAL}", string.Empty)
                .Replace("{$TRANSLATION}", string.Empty)
                .Replace("{$ROMAJI}", string.Empty));
        return string.Concat(cleaned);
    }

    private void ContentDialog_SecondaryButtonClick(FAContentDialog sender, FAContentDialogButtonClickEventArgs args) => Hide();

    private void LyricShareDialog_Closed(FAContentDialog sender, FAContentDialogClosedEventArgs args)
    {
        Closed -= LyricShareDialog_Closed;
        ShareLyricItem.Clear();
        _outputLines.Clear();
    }

    private void SelectOriginal(object? sender, RoutedEventArgs e)
    {
        if (MainListView.SelectedItems is null) return;
        foreach (var item in ShareLyricItem.Where(t => t.Type == LyricShareItemType.Original))
            if (!MainListView.SelectedItems.Contains(item)) MainListView.SelectedItems.Add(item);
    }

    private void SelectTranslation(object? sender, RoutedEventArgs e)
    {
        if (MainListView.SelectedItems is null) return;
        foreach (var item in ShareLyricItem.Where(t => t.Type == LyricShareItemType.Translation))
            if (!MainListView.SelectedItems.Contains(item)) MainListView.SelectedItems.Add(item);
    }

    private void CleanSelection(object? sender, RoutedEventArgs e) => MainListView.SelectedItems?.Clear();

    private void ReverseSelection(object? sender, RoutedEventArgs e)
    {
        if (MainListView.SelectedItems is null) return;
        foreach (var item in ShareLyricItem)
        {
            if (!MainListView.SelectedItems.Contains(item)) MainListView.SelectedItems.Add(item);
            else MainListView.SelectedItems.Remove(item);
        }
    }

    private void SelectRomaji(object? sender, RoutedEventArgs e)
    {
        if (MainListView.SelectedItems is null) return;
        foreach (var item in ShareLyricItem.Where(t => t.Type == LyricShareItemType.Romaji))
            if (!MainListView.SelectedItems.Contains(item)) MainListView.SelectedItems.Add(item);
    }

    private void LoadRomaji(object? sender, RoutedEventArgs e)
    {
        CheckBoxLoadRomaji.IsEnabled = false;
        var items = new List<LyricShareItem>(ShareLyricItem.Count * 2);
        foreach (var item in ShareLyricItem)
        {
            items.Add(item);
            if (item.Type == LyricShareItemType.Original && item.OriginalLyric.HaveRomaji)
            {
                items.Add(new LyricShareItem
                {
                    Type = LyricShareItemType.Romaji,
                    Text = item.OriginalLyric.Romaji ?? string.Empty,
                    Time = item.Time,
                    OriginalLyric = item.OriginalLyric
                });
            }
        }
        ShareLyricItem.Clear();
        ShareLyricItem.AddRange(items);
    }

    private void NoSelectEmpty(object? sender, RoutedEventArgs e)
    {
        if (MainListView.SelectedItems is null) return;
        var toRemove = MainListView.SelectedItems.OfType<LyricShareItem>()
            .Where(t => string.IsNullOrWhiteSpace(t.Text))
            .ToList();
        foreach (var item in toRemove) MainListView.SelectedItems.Remove(item);
    }
}
