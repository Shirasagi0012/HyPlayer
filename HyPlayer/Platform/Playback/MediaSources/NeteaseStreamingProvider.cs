using System.Threading;
using System.Threading.Tasks;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UWP.Chopin.Abstractions.Models;

namespace HyPlayer.Platform.Playback.MediaSources;

public sealed class NeteaseStreamingProvider : IMediaSourceProvider
{
    public const string ProviderId = "nst";

    public string Id => ProviderId;

    public Task<PlaybackMediaSource?> CreateAsync(SingleSongBase song, MusicResourceBase resource, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult(resource.Uri is null ? null : PlaybackMediaSource.FromUri(resource.Uri));
    }
}
