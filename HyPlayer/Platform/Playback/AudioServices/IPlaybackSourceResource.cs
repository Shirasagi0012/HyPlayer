using System;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.Playback.Abstractions.Models;

namespace HyPlayer.Platform.Playback.AudioServices;

public interface IPlaybackSourceResource
{
    double? SuggestedVolume { get; }

    Func<CancellationToken, Task<MusicResourceBase?>>? ResolveFallbackAsync => null;

    Task<PlaybackMediaSource?> CreateMediaSourceAsync(CancellationToken ctk = default);
}
