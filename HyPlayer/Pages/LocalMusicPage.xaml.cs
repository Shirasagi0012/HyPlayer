#region

using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Classes;
using HyPlayer.Services.Abstractions;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

#endregion

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace HyPlayer.Pages;

/// <summary>
///     可用于自身或导航至 Frame 内部的空白页。
/// </summary>
public sealed partial class LocalMusicPage : UserControl
{
    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();
    private readonly IPlaylistService _playlist = Ioc.Default.GetRequiredService<IPlaylistService>();
    private readonly IBackgroundTaskRunner _taskRunner = Ioc.Default.GetRequiredService<IBackgroundTaskRunner>();

    private static readonly string[] supportedFormats = { ".flac", ".mp3", ".ncm", ".ape", ".m4a", ".wav" };
    public static readonly StyledProperty<string> NotificationTextProperty =
        AvaloniaProperty.Register<LocalMusicPage, string>(nameof(NotificationText), "");

    public ObservableCollection<HyPlayItem> LocalHyItems { get; } = [];
    private Task? CurrentFileScanTask;
    private readonly CancellationTokenSource cancellationTokenSource = new();
    private readonly CancellationToken _cancellationToken;

    public LocalMusicPage()
    {
        InitializeComponent();
        _cancellationToken = cancellationTokenSource.Token;
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }
    public string NotificationText
    {
        get => GetValue(NotificationTextProperty);
        set => SetValue(NotificationTextProperty, value);
    }

    private async void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        if (CurrentFileScanTask is { IsCompleted: false })
        {
            try
            {
                NotificationText = "正在等待本地扫描进程结束...";
                cancellationTokenSource.Cancel();
                await CurrentFileScanTask;
            }
            catch
            {
                CurrentFileScanTask = null;
            }
        }
        ListBoxLocalMusicContainer.SelectionChanged -= ListBoxLocalMusicContainer_SelectionChanged;
        cancellationTokenSource.Dispose();
    }

    private async void Playall_Click(object? sender, RoutedEventArgs e)
    {
        _playlist.Clear();
        _playlist.AppendItems(LocalHyItems);
        var firstItem = LocalHyItems.FirstOrDefault();
        if (firstItem is not null)
            await _playlist.MoveToAsync(firstItem);
    }

    private void Refresh_Click(object? sender, RoutedEventArgs e)
    {
        if (CurrentFileScanTask == null || CurrentFileScanTask.IsCompleted == true) CurrentFileScanTask = LoadLocalMusic();
    }

    private async Task LoadLocalMusic()
    {
        ListBoxLocalMusicContainer.SelectionChanged -= ListBoxLocalMusicContainer_SelectionChanged;
        NotificationText = "正在扫描...";
        LocalHyItems.Clear();
        FileLoadingIndicateRing.IsVisible = true;
        FileLoadingIndicateRing.IsActive = true;
        try
        {
            var rootPath = string.IsNullOrWhiteSpace(_setting.searchingDir)
                ? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)
                : Path.GetFullPath(_setting.searchingDir);
            if (string.IsNullOrWhiteSpace(rootPath) || !Directory.Exists(rootPath))
            {
                NotificationText = "本地音乐目录不存在，请在设置中重新选择";
                return;
            }

            var enumerationOptions = new EnumerationOptions
            {
                RecurseSubdirectories = true,
                IgnoreInaccessible = true,
                ReturnSpecialDirectories = false,
                AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
            };
            var files = await Task.Run(() => Directory
                .EnumerateFiles(rootPath, "*", enumerationOptions)
                .Where(path =>
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    return supportedFormats.Contains(
                        Path.GetExtension(path),
                        StringComparer.OrdinalIgnoreCase);
                })
                .ToList(), _cancellationToken);

            var skippedFiles = 0;
            if (!_setting.localProgressiveLoad)
            {
                foreach (var filePath in files)
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    try
                    {
                        var item = await _playlist.LoadLocalFileAsync(filePath);
                        LocalHyItems.Add(item);
                    }
                    catch (Exception ex)
                    {
                        skippedFiles++;
                        System.Diagnostics.Debug.WriteLine($"Local music scan skipped '{filePath}': {ex.Message}");
                    }
                }
            }
            else
            {
                var undeterminedAlbum = new NCAlbum
                {
                    AlbumType = HyPlayItemType.LocalProgressive,
                    Name = "未知专辑 - 播放后加载"
                };
                var undeterminedArtistList = new List<NCArtist>
                {
                    new()
                    {
                        Name = "未知歌手 - 播放后加载",
                        Type = HyPlayItemType.LocalProgressive
                    }
                };
                foreach (var filePath in files)
                {
                    _cancellationToken.ThrowIfCancellationRequested();
                    var fileInfo = new FileInfo(filePath);
                    LocalHyItems.Add(new HyPlayItem
                    {
                        ItemType = HyPlayItemType.LocalProgressive,
                        Album = undeterminedAlbum,
                        Artist = undeterminedArtistList,
                        Bitrate = 0,
                        IsLocalFile = true,
                        LengthInMilliseconds = 0,
                        Name = fileInfo.Name,
                        CDName = "01",
                        Size = fileInfo.Length,
                        SubExt = fileInfo.Extension.ToLowerInvariant(),
                        TrackId = 0,
                        InfoTag = "本地歌曲",
                        Url = fileInfo.FullName
                    });
                }
            }

            NotificationText = skippedFiles == 0
                ? $"扫描完成, 共 {files.Count} 首音乐"
                : $"扫描完成, 已加载 {files.Count - skippedFiles} 首音乐，跳过 {skippedFiles} 个无法读取的文件";
        }
        catch (OperationCanceledException)
        {
            NotificationText = "本地音乐扫描已取消";
            throw;
        }
        catch (Exception ex)
        {
            NotificationText = "本地音乐扫描失败: " + ex.Message;
        }
        finally
        {
            FileLoadingIndicateRing.IsActive = false;
            FileLoadingIndicateRing.IsVisible = false;
            if (!_cancellationToken.IsCancellationRequested)
                ListBoxLocalMusicContainer.SelectionChanged += ListBoxLocalMusicContainer_SelectionChanged;
        }
    }


    private async void ListBoxLocalMusicContainer_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (ListBoxLocalMusicContainer.SelectedItem == null) return;
        _playlist.Clear();
        _playlist.AppendItems(LocalHyItems);
        if (ListBoxLocalMusicContainer.SelectedItem is HyPlayItem selectedItem)
            await _playlist.MoveToAsync(selectedItem);
    }

    private void Add_Local(object? sender, RoutedEventArgs e)
    {
        _taskRunner.Forget(_playlist.PickLocalFileAsync, "pick local music from local music page");
    }

}
