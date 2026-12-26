using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.Platform.Playback.AudioServices;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UWP.Chopin.Abstractions.Models;

namespace HyPlayer.Platform.Playback.MediaSources;

public sealed class LocalFileMediaResource : MusicResourceBase, IPlaybackSourceResource
{
    public LocalFileMediaResource(SingleSongBase song, string filePath)
    {
        Song = song ?? throw new ArgumentNullException(nameof(song));
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = Path.GetFullPath(filePath);
        Uri = new Uri(FilePath);
        ResourceName = song.Name;
        HasContent = true;
        ExtensionName = Path.GetExtension(FilePath).TrimStart('.').ToLowerInvariant();
    }

    public SingleSongBase Song { get; }

    public string FilePath { get; }

    public Func<CancellationToken, Task<MusicResourceBase?>>? ResolveFallbackAsync { get; init; }

    public double? SuggestedVolume => null;

    public bool IsDolbyAtmos { get; init; }

    public Task<PlaybackMediaSource?> CreateMediaSourceAsync(CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        return Task.FromResult<PlaybackMediaSource?>(
            File.Exists(FilePath) ? PlaybackMediaSource.FromFile(FilePath) : null);
    }

    public override Task<ResourceResultBase> GetResourceAsync(
        ResourceQualityTag? qualityTag = null,
        CancellationToken ctk = default)
    {
        var exists = File.Exists(FilePath);
        return Task.FromResult<ResourceResultBase>(new NeteaseMusicResourceResult
        {
            ExternalException = exists ? null : new FileNotFoundException("Local audio file was not found.", FilePath),
            ResourceStatus = exists ? ResourceStatus.Success : ResourceStatus.Fail
        });
    }
}
