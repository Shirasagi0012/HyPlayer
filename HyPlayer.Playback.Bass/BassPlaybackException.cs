using System;
using ManagedBass;

namespace HyPlayer.Playback.BassEngine;

public sealed class BassPlaybackException : InvalidOperationException
{
    public BassPlaybackException(string operation, Errors error)
        : base($"BASS operation '{operation}' failed with error {error}.")
    {
        Operation = operation;
        Error = error;
    }

    public string Operation { get; }

    public Errors Error { get; }
}
