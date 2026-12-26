using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.NeteaseProvider.LocalMusic;
using HyPlayer.Platform.Network;
using HyPlayer.Platform.Playback.AudioServices;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UWP.Chopin.Abstractions.Models;

namespace HyPlayer.Platform.Playback.LocalProvider;

public sealed class LocalProvider : ProviderBase, IMusicResourceProvidable
{
    public const string ProviderIdValue = "lcl";
    public const string LocalSongTypeId = "sg";
    public const string LocalNcmSongTypeId = "ncm";

    private static readonly SemaphoreSlim _ncmDecryptGate = new(1, 1);

    private static readonly ConcurrentDictionary<string, WeakReference<byte[]>> _ncmBuffers =
        new(StringComparer.OrdinalIgnoreCase);

    internal static Stream? TryOpenDecryptedNcm(string path)
    {
        if (!_ncmBuffers.TryGetValue(path, out var reference))
            return null;

        if (reference.TryGetTarget(out var bytes))
            return new MemoryStream(bytes, writable: false);

        _ncmBuffers.TryRemove(new KeyValuePair<string, WeakReference<byte[]>>(path, reference));
        return null;
    }

    public override string Name => "本地音乐";
    public override string Id => ProviderIdValue;

    public override List<ProvidableTypeId> ProvidableTypeIds =>
        new()
        {
            new ProvidableTypeId(LocalSongTypeId, "本地歌曲", true),
            new ProvidableTypeId(LocalNcmSongTypeId, "NCM 歌曲", true)
        };

    public Task<MusicResourceBase?> GetMusicResourceAsync(
        SingleSongBase song,
        ResourceQualityTag? qualityTag = null,
        CancellationToken ctk = default)
    {
        if (string.IsNullOrWhiteSpace(song.ActualId))
            return Task.FromResult<MusicResourceBase?>(null);

        try
        {
            var path = song.ActualId;
            if (!Path.IsPathFullyQualified(path))
                return Task.FromResult<MusicResourceBase?>(null);

            MusicResourceBase resource = new LocalMusicResource
            {
                SourcePath = path,
                Uri = new Uri(path),
                ResourceName = song.Name,
                HasContent = true,
                ExtensionName = Path.GetExtension(path),
                TypeId = song.TypeId
            };

            return Task.FromResult<MusicResourceBase?>(resource);
        }
        catch (Exception)
        {
            return Task.FromResult<MusicResourceBase?>(null);
        }
    }

    private sealed class LocalMusicResource : MusicResourceBase, IPlaybackSourceResource
    {
        public required string TypeId { get; init; }

        public required string SourcePath { get; init; }

        public double? SuggestedVolume => 1d;

        public async Task<PlaybackMediaSource?> CreateMediaSourceAsync(CancellationToken ctk = default)
        {
            ctk.ThrowIfCancellationRequested();
            if (!File.Exists(SourcePath))
                return null;

            if (TypeId == LocalNcmSongTypeId)
            {
                await using var stream = File.OpenRead(SourcePath);
                if (!NCMFile.IsCorrectNCMFile(stream))
                    return null;

                byte[] decryptedBytes;
                string mimeType;
                await _ncmDecryptGate.WaitAsync(ctk).ConfigureAwait(false);
                try
                {
                    var info = NCMFile.GetNCMMusicInfo(stream);
                    NCMFile.GetCoverByteArray(stream);
                    using var memory = new MemoryStream();
                    await NCMFile.CopyDecryptedContentToAsync(stream, memory, ctk).ConfigureAwait(false);
                    decryptedBytes = memory.ToArray();
                    mimeType = MIMEHelper.GetNCMFileMimeType(info.Format);
                }
                finally
                {
                    _ncmDecryptGate.Release();
                }

                _ncmBuffers[SourcePath] = new WeakReference<byte[]>(decryptedBytes);
                return PlaybackMediaSource.FromMemory(decryptedBytes, mimeType);
            }

            return PlaybackMediaSource.FromFile(SourcePath);
        }

        public override Task<ResourceResultBase> GetResourceAsync(
            ResourceQualityTag? qualityTag = null,
            CancellationToken ctk = default)
        {
            ctk.ThrowIfCancellationRequested();

            var exists = File.Exists(SourcePath);
            return Task.FromResult<ResourceResultBase>(new LocalMusicResourceResult
            {
                ExternalException =
                    exists ? null : new FileNotFoundException("Local music file was not found.", SourcePath),
                ResourceStatus = exists ? ResourceStatus.Success : ResourceStatus.Fail
            });
        }
    }

    private sealed class LocalMusicResourceResult : ResourceResultBase
    {
        public override required Exception? ExternalException { get; init; }
        public override required ResourceStatus ResourceStatus { get; init; }
    }
}
