using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HyPlayer.Application.Notifications;
using HyPlayer.NeteaseProvider.LocalMusic;
using HyPlayer.Platform.Playback.LocalProvider;
using HyPlayer.Platform.Storage;
using HyPlayer.Platform.Storage.Audio;
using HyPlayer.Platform.SystemServices;

namespace HyPlayer.Features.Playback.Services;

/// <inheritdoc />
public sealed class LocalFileImportService : ILocalFileImportService
{
    private readonly INotificationService _notification;

    public LocalFileImportService(INotificationService notification)
    {
        _notification = notification;
    }

    /// <inheritdoc />
    public async Task<IList<LocalSong>> PickLocalFilesAsync()
    {
        var files = await AvaloniaPlatformBridge.PickLocalAudioFilesAsync();
        if (files.Count == 0)
            return [];

        var items = new List<LocalSong>();
        foreach (var filePath in files)
        {
            try
            {
                items.Add(await LoadFileAsync(filePath));
            }
            catch (Exception ex)
            {
                _notification.ShowException($"加载文件 {Path.GetFileName(filePath)} 失败", ex);
            }
        }

        return items;
    }

    /// <inheritdoc />
    public Task<LocalSong> LoadFileAsync(string filePath, bool nocheck163 = false)
    {
        return Task.Run(() => LoadFileCore(filePath, nocheck163));
    }

    private static LocalSong LoadFileCore(string filePath, bool nocheck163)
    {
        var fullPath = Path.GetFullPath(filePath);
        var extension = Path.GetExtension(fullPath);
        if (string.Equals(extension, ".ncm", StringComparison.OrdinalIgnoreCase))
            return LoadNcmFile(fullPath);

        var abstraction = new TagLib.File.LocalFileAbstraction(fullPath);
        using var tagFile = TagLibHelper.Create(abstraction, extension.ToLowerInvariant());
        if (nocheck163 || !The163KeyHelper.TryGetMusicInfo(tagFile.Tag, out var mi) ||
            string.IsNullOrEmpty(mi.MusicName))
        {
            var songPerformersList = tagFile.Tag.Performers
                .Select(t => new LocalArtist { Name = t, ActualId = t }).ToList();
            if (songPerformersList.Count == 0)
                songPerformersList.Add(new LocalArtist { Name = "未知歌手", ActualId = string.Empty });

            return new LocalSong
            {
                FilePath = fullPath,
                FileTag = tagFile.Tag,
                Bitrate = tagFile.Properties.AudioBitrate,
                InfoTag = "本地文件",
                Name = string.IsNullOrWhiteSpace(tagFile.Tag.Title)
                    ? Path.GetFileNameWithoutExtension(fullPath)
                    : tagFile.Tag.Title,
                CreatorList = songPerformersList.Select(t => t.Name ?? string.Empty).ToList(),
                Artists = songPerformersList,
                Album = new LocalAlbum { Name = tagFile.Tag.Album, ActualId = string.Empty },
                TrackNumber = (int)tagFile.Tag.Track,
                CdName = "01",
                ActualId = fullPath,
                ExtensionName = extension,
                Duration = (long)tagFile.Properties.Duration.TotalMilliseconds,
                Available = true
            };
        }

        var artists = mi.Artist
            .Select(t => new LocalArtist { Name = t[0].ToString(), ActualId = t[1].ToString() })
            .ToList();

        return new LocalSong
        {
            Album = new LocalAlbum { Name = mi.Album, ActualId = mi.AlbumId.ToString() },
            ActualId = fullPath,
            FilePath = fullPath,
            ExtensionName = extension,
            FileTag = tagFile.Tag,
            Bitrate = mi.Bitrate,
            Duration = (long)tagFile.Properties.Duration.TotalMilliseconds,
            CreatorList = artists.Select(t => t.Name ?? string.Empty).ToList(),
            Artists = artists,
            Name = mi.MusicName,
            NeteaseId = mi.MusicId > 0 ? mi.MusicId.ToString() : null,
            TrackNumber = (int)tagFile.Tag.Track,
            CdName = "01",
            InfoTag = "本地文件",
            Available = true
        };
    }

    private static LocalSong LoadNcmFile(string fullPath)
    {
        using var stream = File.OpenRead(fullPath);
        if (!NCMFile.IsCorrectNCMFile(stream))
            throw new InvalidDataException("不是有效的 NCM 文件");

        var info = NCMFile.GetNCMMusicInfo(stream);
        var artists = info.Artist
            .Select(t => new LocalArtist { Name = t[0].ToString(), ActualId = t[1].ToString() })
            .ToList();

        return new LocalSong
        {
            IsNcm = true,
            Album = new LocalAlbum { Name = info.Album, ActualId = info.AlbumId.ToString() },
            FilePath = fullPath,
            ActualId = fullPath,
            ExtensionName = info.Format,
            Bitrate = info.Bitrate,
            Duration = (long)info.Duration,
            TrackNumber = -1,
            CdName = "01",
            CreatorList = artists.Select(t => t.Name ?? string.Empty).ToList(),
            Artists = artists,
            Name = info.MusicName,
            NeteaseId = info.MusicId > 0 ? info.MusicId.ToString() : null,
            InfoTag = "本地 NCM",
            Available = true
        };
    }
}
