#nullable enable
using HyPlayer.Classes;
using HyPlayer.Services.Abstractions;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace HyPlayer.Services.Playback.MediaProviders;

/// <summary>
/// <c>ncm</c> — NCM 加密文件提供者。
/// <para>
/// 使用 <see cref="NCMFile"/> 解密 NCM 文件，并返回内存媒体描述。
/// </para>
/// </summary>
public sealed class NcmFileProvider : IMediaSourceProvider
{
    /// <inheritdoc />
    public string Id => "ncm";

    /// <inheritdoc />
    public async Task<PlaybackMediaSource?> CreateAsync(HyPlayItem item, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();

        if (string.IsNullOrWhiteSpace(item.Url) || !File.Exists(item.Url))
            return null;

        var filePath = Path.GetFullPath(item.Url);
        byte[]? audioData = null;
        string? contentType = null;

        // 使用 Polly 重试策略解析 NCM 文件
        await RetryPolicies.NcmFileLoadPolicy.ExecuteAsync(async () =>
        {
            ct.ThrowIfCancellationRequested();

            using var stream = File.OpenRead(filePath);
            if (!NCMFile.IsCorrectNCMFile(stream))
            {
                throw new InvalidOperationException("NCM 文件格式不正确");
            }

            item.PlayItem ??= new PlayItem();
            var info = NCMFile.GetNCMMusicInfo(stream);
            item.PlayItem.CoverBytes = NCMFile.GetCoverByteArray(stream);
            using var encStream = NCMFile.GetEncryptedStream(stream);
            encStream.Seek(0, SeekOrigin.Begin);

            using var songDataStream = new MemoryStream();
            encStream.CopyTo(songDataStream);
            audioData = songDataStream.ToArray();
            contentType = info.format switch
            {
                "mp3" => "audio/mpeg",
                "flac" => "audio/x-flac",
                _ => throw new NotSupportedException($"不支持的 NCM 音频格式：{info.format}")
            };
            if(item.ItemType == HyPlayItemType.LocalProgressive)
            {
                item.Album = new NCAlbum
                {
                    Name = info.album,
                    Id = info.albumId.ToString(),
                    Cover = info.albumPic
                };
                item.Bitrate = info.bitrate;
                item.LengthInMilliseconds = info.duration;
                item.Id = info.musicId.ToString();
                item.TrackId = -1;
                item.CDName = "01";
                item.Name = info.musicName;
                item.Artist = [.. info.artist.Select(t => new NCArtist{ Name = t[0].ToString()!, Id = t[1].ToString()!})];
                item.InfoTag = "本地文件 NCM";
            }

        });

        if (audioData is not { Length: > 0 })
            return null;

        return PlaybackMediaSource.FromMemory(audioData, contentType);
    }
}
