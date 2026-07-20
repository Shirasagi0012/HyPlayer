#nullable enable
using HyPlayer.Classes;
using HyPlayer.Services.Abstractions;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using TagLib.Ape;
using TagLib.Matroska;

namespace HyPlayer.Services.Playback.MediaProviders;

/// <summary>
/// <c>lcl</c> — 普通本地音频文件提供者。
/// <para>
/// 从本地路径读取元数据并返回文件媒体描述。
/// </para>
/// </summary>
public sealed class LocalFileProvider : IMediaSourceProvider
{
    /// <inheritdoc />
    public string Id => "lcl";

    /// <inheritdoc />
    public Task<PlaybackMediaSource?> CreateAsync(HyPlayItem item, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(item.Url) || !System.IO.File.Exists(item.Url))
            return Task.FromResult<PlaybackMediaSource?>(null);

        var filePath = System.IO.Path.GetFullPath(item.Url);
        using var tagFile = TagLibHelper.Create(filePath);
        if(item.ItemType == HyPlayItemType.LocalProgressive)
        {
            var songPerformersList = tagFile.Tag.Performers
                .Select(t => new NCArtist { Name = t, Type = HyPlayItemType.Local }).ToList();
            if (songPerformersList.Count == 0)
                songPerformersList.Add(new NCArtist { Name = "未知歌手", Type = HyPlayItemType.Local });

            item.IsLocalFile = true;
            item.LocalFileTag = tagFile.Tag;
            item.Bitrate = tagFile.Properties.AudioBitrate;
            item.Name = tagFile.Tag.Title;
            item.Artist = songPerformersList;
            item.Album = new NCAlbum { Name = tagFile.Tag.Album };
            item.TrackId = (int)tagFile.Tag.Track;
            item.CDName = "01";
            item.Size = 0;
            item.LengthInMilliseconds = tagFile.Properties.Duration.TotalMilliseconds;
            item.ItemType = HyPlayItemType.Local;
        }
        item.PlayItem ??= new PlayItem();
        item.PlayItem.CoverBytes = tagFile.Tag.Pictures.FirstOrDefault()?.Data?.Data;
        return Task.FromResult<PlaybackMediaSource?>(PlaybackMediaSource.FromFile(filePath));
    }
}
