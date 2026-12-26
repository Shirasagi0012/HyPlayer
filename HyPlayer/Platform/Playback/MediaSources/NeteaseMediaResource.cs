using System;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.Platform.Playback.AudioServices;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UWP.Chopin.Abstractions.Models;

namespace HyPlayer.Platform.Playback.MediaSources;

public sealed class NeteaseMediaResource : NeteaseMusicResource, IPlaybackSourceResource
{
    private readonly IMediaSourceService _service;

    public NeteaseMediaResource(SingleSongBase song, IMediaSourceService service)
    {
        Song = song ?? throw new ArgumentNullException(nameof(song));
        _service = service ?? throw new ArgumentNullException(nameof(service));
    }

    public SingleSongBase Song { get; }

    public string RequestedLevel { get; init; } = string.Empty;

    public Func<CancellationToken, Task<MusicResourceBase?>>? ResolveFallbackAsync { get; init; }

    public double? SuggestedVolume => null;

    public Task<PlaybackMediaSource?> CreateMediaSourceAsync(CancellationToken ctk = default)
    {
        return _service.CreateMediaSourceAsync(Song, this, ctk);
    }
}
