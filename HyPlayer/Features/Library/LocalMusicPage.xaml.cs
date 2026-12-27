using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Application.Loading;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Downloads;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Platform.Playback.LocalProvider;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Platform.Storage;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UI.Lists;

namespace HyPlayer.Features.Library;

public sealed partial class LocalMusicPage : UserControl
{
    private static readonly HashSet<string> SupportedFormats = new(StringComparer.OrdinalIgnoreCase)
    {
        ".flac", ".mp3", ".ncm", ".ape", ".m4a", ".wav", ".ogg", ".opus", ".aac"
    };

    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private readonly CancellationToken _cancellationToken;
    private readonly IPlaybackControlService _control = Ioc.Default.GetRequiredService<IPlaybackControlService>();
    private readonly ILocalFileImportService _localFileImport = Ioc.Default.GetRequiredService<ILocalFileImportService>();
    private readonly PlayCoreBase _playCore = Ioc.Default.GetRequiredService<PlayCoreBase>();
    private readonly PlaybackRestriction _restriction = Ioc.Default.GetRequiredService<PlaybackRestriction>();
    private readonly LocalLibrarySettings _setting = Ioc.Default.GetRequiredService<LocalLibrarySettings>();
    private readonly IBackgroundTaskRunner _taskRunner = Ioc.Default.GetRequiredService<IBackgroundTaskRunner>();
    private Task? _currentFileScanTask;
    private bool _isNavigatedAway;
    private bool _isScanning;

    private readonly LoadState _localLoad = new("本地歌曲")
    {
        EmptyText = "还没有本地歌曲，点击「开始扫描」查找音乐库里的歌曲"
    };

    public LocalMusicPageViewModel ViewModel { get; } = new();

    public LocalMusicPage()
    {
        InitializeComponent();
        DataContext = this;
        _cancellationToken = _cancellationTokenSource.Token;
        LocalEmptyState.State = _localLoad;
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    private void RefreshLocalEmptyState()
    {
        if (ViewModel.LocalItems.Count == 0)
            _localLoad.ShowEmpty();
        else
            _localLoad.ShowLoaded();
    }

    private void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        _isNavigatedAway = true;
        _cancellationTokenSource.Cancel();
        _taskRunner.Forget(CompleteScanShutdownAsync(), "stop local music scan");
    }

    private async Task CompleteScanShutdownAsync()
    {
        try
        {
            if (_currentFileScanTask is not null) await _currentFileScanTask;
        }
        finally
        {
            _cancellationTokenSource.Dispose();
        }
    }

    private async void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        DownloadPageFrame.Navigate(typeof(DownloadPage));
        var cached = await LocalMusicCache.LoadAsync();
        if (_isNavigatedAway || _currentFileScanTask is not null) return;
        if (cached is { Count: > 0 } && ViewModel.LocalItems.Count == 0)
        {
            ViewModel.LocalItems.AddRange(cached);
            ViewModel.NotificationText = $"共 {cached.Count} 首音乐（上次扫描的结果，点击“开始扫描”可刷新）";
        }

        RefreshLocalEmptyState();
    }

    private async void Playall_Click(object? sender, RoutedEventArgs e)
    {
        if (!_restriction.Allows(PlaybackRequest.PlayLocal)) return;
        await _control.StopAsync();
        await _control.ClearQueueAsync();
        await _playCore.InsertSongRangeAsync(ViewModel.LocalItems.Cast<SingleSongBase>().ToList());
        if (ViewModel.LocalItems.Count > 0)
        {
            await _playCore.MovePointerToIndexAsync(0);
            if (_playCore.CurrentSong is { } song)
                await _control.LoadAndPlayAsync(song, removeCurrentSongs: false);
        }
    }

    private void Refresh_Click(object? sender, RoutedEventArgs e)
    {
        if (!_isNavigatedAway && (_currentFileScanTask is null || _currentFileScanTask.IsCompleted))
            _currentFileScanTask = LoadLocalMusic();
    }

    private async Task LoadLocalMusic()
    {
        _isScanning = true;
        ViewModel.NotificationText = "正在扫描...";
        ViewModel.LocalItems.Clear();
        _localLoad.ShowLoaded();
        FileLoadingIndicateRing.IsVisible = true;
        FileLoadingIndicateRing.IsActive = true;
        try
        {
            var directory = !string.IsNullOrWhiteSpace(_setting.SearchDirectory)
                ? _setting.SearchDirectory
                : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);

            if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
            {
                ViewModel.NotificationText = "未找到音乐目录，请在设置中指定本地扫描目录";
                return;
            }

            var progressive = _setting.LocalProgressiveLoad;
            var album = new LocalAlbum { Name = "未知专辑 - 播放后加载", ActualId = string.Empty };
            var artists = new List<LocalArtist> { new() { Name = "未知歌手 - 播放后加载", ActualId = string.Empty } };
            var scanned = 0;

            var allFiles = await Task.Run(() =>
            {
                var options = new EnumerationOptions
                {
                    IgnoreInaccessible = true,
                    RecurseSubdirectories = true
                };
                return Directory.EnumerateFiles(directory, "*", options)
                    .Where(path => SupportedFormats.Contains(Path.GetExtension(path)))
                    .ToList();
            }, _cancellationToken);

            const int batchSize = 64;
            for (var start = 0; start < allFiles.Count; start += batchSize)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var files = allFiles.GetRange(start, Math.Min(batchSize, allFiles.Count - start));
                var items = new List<LocalSong>(files.Count);
                if (progressive)
                {
                    items = await Task.Run(() =>
                    {
                        var batch = new List<LocalSong>(files.Count);
                        foreach (var filePath in files)
                        {
                            _cancellationToken.ThrowIfCancellationRequested();
                            batch.Add(new LocalSong
                            {
                                Album = album,
                                Artists = artists,
                                CreatorList = artists.Select(artist => artist.Name ?? string.Empty).ToList(),
                                FilePath = filePath,
                                Name = Path.GetFileName(filePath),
                                CdName = "01",
                                ExtensionName = Path.GetExtension(filePath),
                                InfoTag = "本地歌曲",
                                ActualId = filePath,
                                Available = true
                            });
                        }

                        return batch;
                    }, _cancellationToken);
                }
                else
                {
                    foreach (var filePath in files)
                    {
                        _cancellationToken.ThrowIfCancellationRequested();
                        try
                        {
                            items.Add(await _localFileImport.LoadFileAsync(filePath));
                        }
                        catch (OperationCanceledException)
                        {
                            throw;
                        }
                        catch
                        {
                            // Skip unreadable audio.
                        }
                    }
                }

                _cancellationToken.ThrowIfCancellationRequested();
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    foreach (var item in items)
                        ViewModel.LocalItems.Add(item);
                    scanned += files.Count;
                    ViewModel.NotificationText = $"正在扫描...已检查 {scanned} 个文件";
                });
            }

            _cancellationToken.ThrowIfCancellationRequested();
            ViewModel.NotificationText = $"扫描完成, 共 {ViewModel.LocalItems.Count} 首音乐";
            _taskRunner.Forget(LocalMusicCache.SaveAsync(ViewModel.LocalItems.ToList()), "save local music cache");
        }
        catch (OperationCanceledException) when (_cancellationToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            if (!_isNavigatedAway) ViewModel.NotificationText = "扫描失败: " + ex.Message;
        }
        finally
        {
            _isScanning = false;
            if (!_isNavigatedAway)
            {
                FileLoadingIndicateRing.IsActive = false;
                FileLoadingIndicateRing.IsVisible = false;
                RefreshLocalEmptyState();
            }
        }
    }

    private async void LocalSong_Tapped(object? sender, TappedEventArgs e)
    {
        if (_isScanning || ListBoxLocalMusicContainer.SelectedItem is not LocalSong selectedItem ||
            !_restriction.Allows(PlaybackRequest.PlayLocal))
            return;

        await _control.StopAsync();
        await _control.ClearQueueAsync();
        await _playCore.InsertSongRangeAsync(ViewModel.LocalItems.Cast<SingleSongBase>().ToList());
        await _playCore.MovePointerToAsync(selectedItem);
        if (_playCore.CurrentSong is { } song)
            await _control.LoadAndPlayAsync(song, removeCurrentSongs: false);
    }

    private void LocalSongItem_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsRightButtonPressed) return;
        if (sender is Control control && control.DataContext is LocalSong song)
        {
            SongPlaylistMenu.ForId(song.NeteaseId)?.ShowAt(control);
            e.Handled = true;
        }
    }

    private void Add_Local(object? sender, RoutedEventArgs e)
    {
        _taskRunner.Forget(PickAndAppendLocalFilesAsync, "pick local music from local music page");
    }

    private async Task PickAndAppendLocalFilesAsync()
    {
        if (!_restriction.Allows(PlaybackRequest.PlayLocal)) return;
        var items = await _localFileImport.PickLocalFilesAsync();
        if (items.Count == 0)
            return;

        await _playCore.InsertSongRangeAsync(items.Cast<SingleSongBase>().ToList());
        await _playCore.MovePointerToAsync(items[^1]);
        if (_playCore.CurrentSong is { } song)
            await _control.LoadAndPlayAsync(song, removeCurrentSongs: false);
    }
}
