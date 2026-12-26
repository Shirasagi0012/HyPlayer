using System.IO;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UWP.Chopin.Abstractions.Models;

namespace HyPlayer.Platform.Playback.MediaSources;

public interface IMediaSourceProvider
{
    string Id { get; }

    Task<PlaybackMediaSource?> CreateAsync(SingleSongBase song, MusicResourceBase resource, CancellationToken ct);
}

public interface IMediaPrefetchProvider
{
    Task PrefetchAsync(SingleSongBase song, MusicResourceBase resource, CancellationToken ct);
}

public interface IMediaTransferProvider
{
    bool IsTransferring(SingleSongBase song);

    void CancelTransfersExcept(SingleSongBase keep);

    Task<bool> IsCachedAsync(SingleSongBase song, MusicResourceBase resource, CancellationToken ct);

    Task<string?> FindCachedFilePathAsync(SingleSongBase song, MusicResourceBase resource, CancellationToken ct);
}

public interface IMediaOfflineProvider
{
    Task<string?> FindOfflineFilePathAsync(SingleSongBase song);
}

public static class MediaSourceTraits
{
    public const string Progressive = "progressive";

    public static bool IsProgressive(PlaybackMediaSource? source)
    {
        return source?.Tag is string tag && tag == Progressive;
    }
}

public interface IMediaSourceService
{
    Task PrefetchAsync(SingleSongBase song, CancellationToken ct);

    bool IsTransferring(SingleSongBase song);

    void CancelTransfersExcept(SingleSongBase keep);

    Task<bool> CanSeekBeforePlaybackAsync(SingleSongBase song, CancellationToken ct);

    Task<Stream?> OpenLocalAudioAsync(SingleSongBase song, CancellationToken ct);

    Task<PlaybackMediaSource?> CreateMediaSourceAsync(SingleSongBase song, MusicResourceBase resource, CancellationToken ct);
}
