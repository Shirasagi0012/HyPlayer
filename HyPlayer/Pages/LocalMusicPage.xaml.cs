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
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Windows.Storage;
using Windows.Storage.Search;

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
        var folder = !string.IsNullOrEmpty(_setting.searchingDir)
            ? await StorageFolder.GetFolderFromPathAsync(_setting.searchingDir)
            : KnownFolders.MusicLibrary;
        // Use Query to boost? maybe?
        FileLoadingIndicateRing.IsVisible = true;
        FileLoadingIndicateRing.IsActive = true;
        var queryOptions = new QueryOptions(CommonFileQuery.DefaultQuery, supportedFormats);
        queryOptions.FolderDepth = FolderDepth.Deep;
        var files = await folder.CreateFileQueryWithOptions(queryOptions).GetFilesAsync();

        if (!_setting.localProgressiveLoad)
        {
            foreach (var storageFile in files)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    var item = await _playlist.LoadStorageFileAsync(storageFile);
                    LocalHyItems.Add(item);
                }
                catch
                {
                    //ignore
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
            foreach (var storageFile in files)
            {
                _cancellationToken.ThrowIfCancellationRequested();
                var item = new HyPlayItem
                {
                    ItemType = HyPlayItemType.LocalProgressive,
                    Album = undeterminedAlbum,
                    Artist = undeterminedArtistList,
                    Bitrate = 0,
                    LocalStorageFile = storageFile,
                    IsLocalFile = true,
                    LengthInMilliseconds = 0,
                    Name = storageFile.Name,
                    CDName = "01",
                    Size = 0,
                    SubExt = storageFile.FileType,
                    TrackId = 0,
                    InfoTag = "本地歌曲",
                    Url = storageFile.Path
                };
                LocalHyItems.Add(item);
            }
        }
        NotificationText = "扫描完成, 共 " + files.Count + " 首音乐";
        FileLoadingIndicateRing.IsActive = false;
        FileLoadingIndicateRing.IsVisible = false;
        ListBoxLocalMusicContainer.SelectionChanged += ListBoxLocalMusicContainer_SelectionChanged;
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
