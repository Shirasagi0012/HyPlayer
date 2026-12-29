using System;

namespace HyPlayer.Playback.Abstractions.Models;

public enum PlaybackMediaSourceKind
{
    File,
    Uri,
    Memory
}

/// <summary>
/// Describes playable media without exposing a platform media-source type.
/// </summary>
public sealed class PlaybackMediaSource
{
    private PlaybackMediaSource(
        PlaybackMediaSourceKind kind,
        string? filePath,
        Uri? uri,
        byte[]? data,
        string? contentType)
    {
        Kind = kind;
        FilePath = filePath;
        Uri = uri;
        Data = data;
        ContentType = contentType;
    }

    public PlaybackMediaSourceKind Kind { get; }

    public string? FilePath { get; }

    public Uri? Uri { get; }

    public byte[]? Data { get; }

    public string? ContentType { get; }

    public bool UseNativeMediaPlayer { get; set; }

    public object? Tag { get; set; }

    public static PlaybackMediaSource FromFile(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        return new PlaybackMediaSource(
            PlaybackMediaSourceKind.File,
            System.IO.Path.GetFullPath(filePath),
            null,
            null,
            null);
    }

    public static PlaybackMediaSource FromUri(Uri uri)
    {
        ArgumentNullException.ThrowIfNull(uri);
        if (!uri.IsAbsoluteUri)
            throw new ArgumentException("The playback URI must be absolute.", nameof(uri));

        return uri.IsFile
            ? FromFile(uri.LocalPath)
            : new PlaybackMediaSource(PlaybackMediaSourceKind.Uri, null, uri, null, null);
    }

    public static PlaybackMediaSource FromMemory(byte[] data, string? contentType = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (data.Length == 0)
            throw new ArgumentException("The playback data cannot be empty.", nameof(data));

        return new PlaybackMediaSource(
            PlaybackMediaSourceKind.Memory,
            null,
            null,
            data,
            contentType);
    }
}
