using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Platform.Storage;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HyPlayer.Classes;
using HyPlayer.Services.Abstractions;

namespace HyPlayer.Services.Playback;

/// <inheritdoc />
public sealed class LocalFileImportService : ILocalFileImportService
{
    private readonly INotificationService _notification;

    public LocalFileImportService(INotificationService notification)
    {
        _notification = notification;
    }

    /// <inheritdoc />
    public async Task<IList<HyPlayItem>> PickLocalFilesAsync()
    {
        var storageProvider = (Application.Current?.ApplicationLifetime as
            IClassicDesktopStyleApplicationLifetime)?.MainWindow?.StorageProvider;
        if (storageProvider is not { CanOpen: true })
        {
            _notification.ShowMessage("无法选择本地音乐", "当前平台未提供文件选择器");
            return [];
        }

        var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择本地音乐",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("音频文件")
                {
                    Patterns = ["*.flac", "*.mp3", "*.ncm", "*.ape", "*.m4a", "*.wav"],
                    MimeTypes =
                    [
                        "audio/flac", "audio/mpeg", "audio/mp4", "audio/wav", "audio/x-ape",
                        "application/octet-stream"
                    ],
                    AppleUniformTypeIdentifiers = ["public.audio", "public.data"]
                }
            ]
        });
        if (files.Count == 0)
            return [];

        var items = new List<HyPlayItem>();
        foreach (var file in files)
        {
            try
            {
                var path = file.TryGetLocalPath();
                if (string.IsNullOrWhiteSpace(path))
                    throw new NotSupportedException("所选文件没有可访问的本地文件系统路径。");

                items.Add(await LoadLocalFileAsync(path));
            }
            catch (Exception ex)
            {
                _notification.ShowMessage($"加载文件 {file.Name} 失败", ex.Message);
            }
        }

        return items;
    }

    /// <inheritdoc />
    public Task<HyPlayItem> LoadLocalFileAsync(string filePath, bool nocheck163 = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
            throw new FileNotFoundException("找不到本地音乐文件。", fullPath);

        return Task.Run(() => LoadLocalFile(fullPath, nocheck163));
    }

    private static HyPlayItem LoadLocalFile(string filePath, bool nocheck163)
    {
        var extension = Path.GetExtension(filePath).ToLowerInvariant();
        if (extension == ".ncm")
            return LoadNcmFile(filePath);

        using var tagFile = TagLibHelper.Create(filePath);
        var fileInfo = new FileInfo(filePath);
        if (nocheck163 || !The163KeyHelper.TryGetMusicInfo(tagFile.Tag, out var mi))
        {
            var songPerformersList = tagFile.Tag.Performers
                .Select(t => new NCArtist { Name = t, Type = HyPlayItemType.Local }).ToList();
            if (songPerformersList.Count == 0)
                songPerformersList.Add(new NCArtist { Name = "未知歌手", Type = HyPlayItemType.Local });

            var hyPlayItem = new HyPlayItem
            {
                IsLocalFile = true,
                LocalFileTag = tagFile.Tag,
                Bitrate = tagFile.Properties.AudioBitrate,
                InfoTag = "本地文件",
                Id = null,
                Name = tagFile.Tag.Title,
                Artist = songPerformersList,
                Album = new NCAlbum { Name = tagFile.Tag.Album },
                TrackId = (int)tagFile.Tag.Track,
                CDName = "01",
                Url = filePath,
                SubExt = extension,
                Size = fileInfo.Length,
                LengthInMilliseconds = tagFile.Properties.Duration.TotalMilliseconds,
                ItemType = HyPlayItemType.Local
            };
            return hyPlayItem;
        }

        if (string.IsNullOrEmpty(mi.musicName))
            return LoadLocalFile(filePath, true);

        return new HyPlayItem
        {
            ItemType = HyPlayItemType.Local,
            Album = new NCAlbum { Name = mi.album, Id = mi.albumId.ToString(), Cover = mi.albumPic },
            Url = filePath,
            SubExt = extension,
            LocalFileTag = tagFile.Tag,
            Bitrate = mi.bitrate,
            IsLocalFile = true,
            LengthInMilliseconds = tagFile.Properties.Duration.TotalMilliseconds,
            Id = mi.musicId.ToString(),
            Artist = [.. mi.artist.Select(t => new NCArtist { Name = t[0].ToString(), Id = t[1].ToString() })],
            Name = mi.musicName,
            Size = fileInfo.Length,
            TrackId = (int)tagFile.Tag.Track,
            CDName = "01",
            InfoTag = "本地文件"
        };
    }

    private static HyPlayItem LoadNcmFile(string filePath)
    {
        using var stream = File.OpenRead(filePath);
        if (!NCMFile.IsCorrectNCMFile(stream))
            throw new InvalidDataException("不是有效的 NCM 文件");

        var info = NCMFile.GetNCMMusicInfo(stream);
        var fileInfo = new FileInfo(filePath);
        var hyitem = new HyPlayItem
        {
            ItemType = HyPlayItemType.Netease,
            Album = new NCAlbum
            {
                Name = info.album,
                Id = info.albumId.ToString(),
                Cover = info.albumPic
            },
            Url = filePath,
            SubExt = info.format,
            Bitrate = info.bitrate,
            IsLocalFile = true,
            LengthInMilliseconds = info.duration,
            Id = info.musicId.ToString(),
            TrackId = -1,
            CDName = "01",
            Artist = null,
            Name = info.musicName,
            Size = fileInfo.Length,
            InfoTag = "本地文件 NCM"
        };
        hyitem.Artist = [.. info.artist.Select(t => new NCArtist
        { Name = t[0].ToString(), Id = t[1].ToString() })];
        return hyitem;
    }
}
