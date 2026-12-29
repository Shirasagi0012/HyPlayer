#nullable enable
using System;
using System.Threading.Tasks;
using HyPlayer.Playback.Abstractions.Interfaces;

namespace HyPlayer.Platform.Playback.AudioServices;

/// <summary>
/// Controls HyPlayer-specific audio service features (speed, loudness gain, fade-in, volume ramp, prepared source handoff)
/// independently from the concrete audio engine implementation.
/// </summary>
public interface IPlaybackAudioController
{
    double PlaybackSpeed { get; set; }
    void SetAudioGainEnabled(bool enabled);
    void ApplyPlaybackSpeed(IPlaybackSource source, double playbackSpeed);
    void ApplyPlaybackSpeedToAll(double playbackSpeed);
    IPlaybackSource? TakeLastPreparedSource();
    void FadeInNextPlay(TimeSpan duration);
    Task<bool> RampVolumeAsync(IPlaybackSource source, double volume, TimeSpan duration);
    double GetVolume(IPlaybackSource source);
}
