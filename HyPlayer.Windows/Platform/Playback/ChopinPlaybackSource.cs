#nullable enable
using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Platform.Playback.MediaSources;
using HyPlayer.Playback.Abstractions.Interfaces;
using HyPlayer.Playback.Abstractions.Models;
using Windows.Media.Core;
using Windows.Storage;
using Windows.Storage.Streams;
using ChopinAudioGraphPlaybackSource = HyPlayer.UWP.Chopin.Abstractions.Models.AudioGraphPlaybackSource;
using ChopinPlaybackStatus = HyPlayer.UWP.Chopin.Abstractions.Models.PlaybackStatus;

namespace HyPlayer.WinDesktop.Playback;

/// <summary>
/// Wraps a Chopin <see cref="ChopinAudioGraphPlaybackSource" /> behind the platform-neutral
/// <see cref="IPlaybackSource" /> contract without modifying HyPlayer.UWP.Chopin.
/// </summary>
public sealed class ChopinPlaybackSource : IPlaybackSource
{
    private readonly object _gate = new();
    private ChopinAudioGraphPlaybackSource? _inner;
    private IRandomAccessStream? _ownedStream;
    private bool _disposed;

    public ChopinPlaybackSource(PlaybackMediaSource mediaSource)
    {
        MediaSource = mediaSource ?? throw new ArgumentNullException(nameof(mediaSource));
    }

    public string Name
    {
        get => _inner?.Name ?? _name;
        set
        {
            _name = value ?? string.Empty;
            if (_inner is { } inner)
                inner.Name = _name;
        }
    }

    private string _name = string.Empty;

    public PlaybackMediaSource MediaSource { get; }

    public PlaybackStatus PlaybackStatus => _inner is { } inner
        ? MapStatus(inner.PlaybackStatus)
        : PlaybackStatus.Closed;

    public TimeSpan Duration => _inner?.PlaybackSource?.Duration ?? TimeSpan.Zero;

    internal ChopinAudioGraphPlaybackSource? Inner => _inner;

    public Task CreatePlaybackSource() => EnsureInnerAsync(CancellationToken.None);

    internal async Task<ChopinAudioGraphPlaybackSource> EnsureInnerAsync(CancellationToken ct)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_inner is { } existing)
            return existing;

        ct.ThrowIfCancellationRequested();
        MediaSource? mediaSource = null;
        IRandomAccessStream? ownedStream = null;
        try
        {
            switch (MediaSource.Kind)
            {
                case PlaybackMediaSourceKind.File:
                    if (string.IsNullOrWhiteSpace(MediaSource.FilePath) || !File.Exists(MediaSource.FilePath))
                        throw new FileNotFoundException("Audio file not found.", MediaSource.FilePath);

                    var storageFile = await StorageFile.GetFileFromPathAsync(MediaSource.FilePath).AsTask(ct).ConfigureAwait(false);
                    mediaSource = MediaSource.UseNativeMediaPlayer
                        ? Windows.Media.Core.MediaSource.CreateFromStorageFile(storageFile)
                        : await RechunkedAudioSource.FromFileAsync(storageFile).ConfigureAwait(false);
                    break;

                case PlaybackMediaSourceKind.Uri:
                    mediaSource = Windows.Media.Core.MediaSource.CreateFromUri(MediaSource.Uri!);
                    break;

                case PlaybackMediaSourceKind.Memory:
                    var memoryStream = new InMemoryRandomAccessStream();
                    ownedStream = memoryStream;
                    await memoryStream.WriteAsync(MediaSource.Data!.AsBuffer()).AsTask(ct).ConfigureAwait(false);
                    await memoryStream.FlushAsync().AsTask(ct).ConfigureAwait(false);
                    memoryStream.Seek(0);
                    var contentType = string.IsNullOrWhiteSpace(MediaSource.ContentType)
                        ? "audio/mpeg"
                        : MediaSource.ContentType;
                    mediaSource = MediaSource.UseNativeMediaPlayer
                        ? Windows.Media.Core.MediaSource.CreateFromStream(memoryStream, contentType)
                        : await RechunkedAudioSource.FromStreamAsync(
                            memoryStream,
                            () => Windows.Media.Core.MediaSource.CreateFromStream(memoryStream, contentType)).ConfigureAwait(false);
                    break;

                default:
                    throw new NotSupportedException($"Unsupported playback media source kind: {MediaSource.Kind}.");
            }

            ct.ThrowIfCancellationRequested();

            var created = new ChopinAudioGraphPlaybackSource(mediaSource)
            {
                Name = _name,
                UseNativeMediaPlayer = MediaSource.UseNativeMediaPlayer
            };

            lock (_gate)
            {
                if (_disposed)
                {
                    created.Dispose();
                    ownedStream?.Dispose();
                    throw new ObjectDisposedException(nameof(ChopinPlaybackSource));
                }

                _inner = created;
                _ownedStream = ownedStream;
            }

            return created;
        }
        catch
        {
            mediaSource?.Dispose();
            ownedStream?.Dispose();
            throw;
        }
    }

    internal static PlaybackStatus MapStatus(ChopinPlaybackStatus status) => status switch
    {
        ChopinPlaybackStatus.Playing => PlaybackStatus.Playing,
        ChopinPlaybackStatus.Paused => PlaybackStatus.Paused,
        _ => PlaybackStatus.Closed
    };

    public void Dispose()
    {
        ChopinAudioGraphPlaybackSource? inner;
        IRandomAccessStream? stream;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            inner = _inner;
            stream = _ownedStream;
            _inner = null;
            _ownedStream = null;
        }

        try { inner?.Dispose(); } catch { }
        try { stream?.Dispose(); } catch { }
    }
}
