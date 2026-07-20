using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;
using Windows.Media.Core;
using Windows.Storage;
using Windows.Storage.Streams;

namespace HyPlayer.UWP.Chopin.Abstractions.Models;

public sealed class AudioGraphPlaybackSource : IPlaybackSource
{
    private InMemoryRandomAccessStream memoryStream;
    private bool disposed;

    public AudioGraphPlaybackSource(PlaybackMediaSource mediaSource)
    {
        MediaSource = mediaSource ?? throw new ArgumentNullException(nameof(mediaSource));
    }

    public string Name { get; set; } = string.Empty;

    public PlaybackMediaSource MediaSource { get; }

    public MediaSource PlatformMediaSource { get; private set; }

    public PlaybackSourceType PlaybackSourceType { get; private set; }

    public PlaybackStatus PlaybackStatus { get; internal set; } = PlaybackStatus.Closed;

    public TimeSpan Duration => PlatformMediaSource?.Duration ?? TimeSpan.Zero;

    public async Task CreatePlaybackSource()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (PlatformMediaSource is not null)
            return;

        switch (MediaSource.Kind)
        {
            case PlaybackMediaSourceKind.File:
            {
                var file = await StorageFile.GetFileFromPathAsync(MediaSource.FilePath);
                PlatformMediaSource = Windows.Media.Core.MediaSource.CreateFromStorageFile(file);
                PlaybackSourceType = PlaybackSourceType.Local;
                break;
            }
            case PlaybackMediaSourceKind.Uri:
                PlatformMediaSource = Windows.Media.Core.MediaSource.CreateFromUri(MediaSource.Uri);
                PlaybackSourceType = PlaybackSourceType.Online;
                break;
            case PlaybackMediaSourceKind.Memory:
            {
                var data = MediaSource.Data
                    ?? throw new InvalidOperationException("The in-memory media source has no data.");
                var stream = new InMemoryRandomAccessStream();
                await stream.WriteAsync(data.AsBuffer());
                stream.Seek(0);
                memoryStream = stream;
                PlatformMediaSource = Windows.Media.Core.MediaSource.CreateFromStream(
                    stream,
                    MediaSource.ContentType ?? "application/octet-stream");
                PlaybackSourceType = PlaybackSourceType.MediaSource;
                break;
            }
            default:
                throw new NotSupportedException($"Unsupported media source kind: {MediaSource.Kind}.");
        }
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        PlatformMediaSource?.Dispose();
        PlatformMediaSource = null;
        memoryStream?.Dispose();
        memoryStream = null;
    }
}
