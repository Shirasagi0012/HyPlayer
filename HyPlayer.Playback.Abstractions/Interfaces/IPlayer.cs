using System;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Playback.Abstractions.Models;

namespace HyPlayer.Playback.Abstractions.Interfaces;

public interface IPlayer : IDisposable
{
    event Action<TimeSpan>? OnPositionChanged;
    event Action<IPlaybackSource>? OnTrackReachesEnd;
    event Action<IPlaybackSource, PlaybackStatus>? OnPlaybackSourceStatusChanged;
    event Action<PlaybackStatus>? OnGlobalPlaybackStatusChanged;
    event Action<IPlaybackSource?>? OnPrimaryPlaybackSourceChanged;
    event Action<IPlaybackSource, Exception>? OnPlaybackSourceFailed;

    bool IsInitialized { get; }
    bool IsMuted { get; set; }
    double Volume { get; }
    int ConnectedPlaybackSourceCount { get; }
    PlaybackStatus GlobalPlaybackStatus { get; }
    IPlaybackSource? PrimaryPlaybackSource { get; }
    TimeSpan PrimaryDuration { get; }
    bool EnableFFTProcessing { get; set; }
    bool SupportsDolbyNativePlayback => false;

    Task InitializePlayer(IAudioSettings settings);
    IPlaybackSource CreatePlaybackSource(PlaybackMediaSource mediaSource);
    Task ConnectPlaybackSourceAsync(
        IPlaybackSource playbackSource,
        PlaybackOptions? options,
        CancellationToken cancellationToken = default);
    void DisconnectPlaybackSource(IPlaybackSource playbackSource);
    void RemoveAllPlaybackSource();
    void PlayAll();
    void PlayAll(TimeSpan fadeIn);
    void PauseAll();
    Task PauseAllAsync(TimeSpan fadeOut);
    void SeekPlaybackSource(TimeSpan target, IPlaybackSource playbackSource);
    void PausePlaybackSource(IPlaybackSource playbackSource);
    void PlayPlaybackSource(IPlaybackSource playbackSource);
    void SetPlaybackSourceSpeed(double speed, IPlaybackSource playbackSource, bool preservePitch = true);
    double GetPlaybackSourceSpeed(IPlaybackSource playbackSource);
    void SetOutputVolume(double volume);
    void SetPlaybackSourceOutputVolume(double volume, IPlaybackSource playbackSource);
    void SetPlaybackSourceAudioGain(double audioGain, IPlaybackSource playbackSource);
    Task<bool> RampPlaybackSourceVolumeAsync(
        IPlaybackSource playbackSource,
        double target,
        TimeSpan duration,
        FadeCurve curve = FadeCurve.EqualPower);
    double GetPlaybackSourceOutputVolume(IPlaybackSource playbackSource);
    void SetPrimaryPlaybackSource(IPlaybackSource playbackSource);
    bool TryGetPrimaryClock(out object? clock, out TimeSpan position, out double speed);
    bool TryReadPrimaryPcm(float[] monoSamples, out int sampleRate);
    Task ChangePlayerServiceImplementation(IAudioSettings settings);
}
