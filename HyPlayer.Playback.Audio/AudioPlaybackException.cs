using System;

namespace HyPlayer.Playback.Audio;

public sealed class AudioPlaybackException : InvalidOperationException
{
    public AudioPlaybackException(string message) : base(message)
    {
    }

    public AudioPlaybackException(string message, Exception innerException) : base(message, innerException)
    {
    }
}
