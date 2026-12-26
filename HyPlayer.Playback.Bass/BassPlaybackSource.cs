using System;
using System.IO;
using System.Threading.Tasks;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using ManagedBass;

namespace HyPlayer.Playback.BassEngine;

public sealed class BassPlaybackSource : IPlaybackSource
{
    private bool disposed;

    public BassPlaybackSource(PlaybackMediaSource mediaSource)
    {
        MediaSource = mediaSource ?? throw new ArgumentNullException(nameof(mediaSource));
    }

    public string Name { get; set; } = string.Empty;

    public PlaybackMediaSource MediaSource { get; }

    public PlaybackStatus PlaybackStatus { get; internal set; } = PlaybackStatus.Closed;

    public TimeSpan Duration { get; private set; }

    internal int Handle { get; private set; }

    internal int BaseFrequency { get; private set; } = 44100;

    internal double OutputVolume { get; set; } = 1d;

    internal double Speed { get; set; } = 1d;

    public Task CreatePlaybackSource()
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (Handle != 0)
            return Task.CompletedTask;

        Handle = MediaSource.Kind switch
        {
            PlaybackMediaSourceKind.File => Bass.CreateStream(
                MediaSource.FilePath!,
                Flags: BassFlags.Prescan),
            PlaybackMediaSourceKind.Uri => Bass.CreateStream(
                MediaSource.Uri!.AbsoluteUri,
                0,
                BassFlags.Default,
                null),
            PlaybackMediaSourceKind.Memory => Bass.CreateStream(
                MediaSource.Data!,
                0,
                MediaSource.Data!.LongLength,
                BassFlags.Prescan),
            _ => throw new NotSupportedException(
                $"Unsupported media source kind: {MediaSource.Kind}.")
        };

        if (Handle == 0)
        {
            if (Bass.LastError == Errors.FileFormat && IsFlacSource())
            {
                throw new InvalidOperationException(
                    "BASS 无法解码 FLAC 音频。请安装与当前架构匹配的 bassflac 插件 " +
                    "（Linux 通常为 libbassflac.so），或将其放入应用程序目录。");
            }

            throw new BassPlaybackException("create stream", Bass.LastError);
        }

        if (Bass.ChannelGetInfo(Handle, out var info))
            BaseFrequency = info.Frequency;

        RefreshDuration();

        return Task.CompletedTask;
    }

    private bool IsFlacSource()
    {
        var path = MediaSource.Kind switch
        {
            PlaybackMediaSourceKind.File => MediaSource.FilePath,
            PlaybackMediaSourceKind.Uri => MediaSource.Uri?.AbsolutePath,
            _ => null
        };

        return string.Equals(Path.GetExtension(path), ".flac", StringComparison.OrdinalIgnoreCase);
    }

    internal void RefreshDuration()
    {
        if (Handle == 0)
            return;

        var length = Bass.ChannelGetLength(Handle);
        if (length >= 0)
        {
            var seconds = Bass.ChannelBytes2Seconds(Handle, length);
            if (seconds >= 0 && double.IsFinite(seconds))
                Duration = TimeSpan.FromSeconds(seconds);
        }
    }

    internal void ReleaseHandle()
    {
        if (Handle == 0)
            return;

        Bass.StreamFree(Handle);
        Handle = 0;
        PlaybackStatus = PlaybackStatus.Closed;
        Duration = TimeSpan.Zero;
    }

    internal void InvalidateHandle()
    {
        Handle = 0;
        PlaybackStatus = PlaybackStatus.Closed;
        Duration = TimeSpan.Zero;
    }

    public void Dispose()
    {
        if (disposed)
            return;

        disposed = true;
        ReleaseHandle();
    }
}
