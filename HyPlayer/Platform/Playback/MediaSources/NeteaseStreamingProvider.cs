using System.Threading;
using System.Net.Http;
using System.Threading.Tasks;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UWP.Chopin.Abstractions.Models;

namespace HyPlayer.Platform.Playback.MediaSources;

public sealed class NeteaseStreamingProvider(HttpClient client) : IMediaSourceProvider
{
    public const string ProviderId = "nst";

    public string Id => ProviderId;

    public async Task<PlaybackMediaSource?> CreateAsync(SingleSongBase song, MusicResourceBase resource, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (resource.Uri is not { } uri)
            return null;

        // Android's minimal FFmpeg build has no TLS backend.
        if (System.OperatingSystem.IsAndroid())
            return PlaybackMediaSource.FromMemory(await client.GetByteArrayAsync(uri, ct).ConfigureAwait(false));

        return PlaybackMediaSource.FromUri(uri);
    }
}
