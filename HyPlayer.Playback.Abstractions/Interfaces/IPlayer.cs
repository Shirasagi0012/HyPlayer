using HyPlayer.UWP.Chopin.Abstractions.Models;
using System;
using System.Threading.Tasks;

namespace HyPlayer.UWP.Chopin.Abstractions.Interfaces;

public interface IPlayer
{
    event Action<TimeSpan>? OnPositionChanged;
    event Action<IPlaybackSource>? OnTrackReachesEnd;
    event Action<IPlaybackSource, PlaybackStatus>? OnPlaybackSourceStatusChanged;
    event Action<PlaybackStatus>? OnGlobalPlaybackStatusChanged;
    event Action<IPlaybackSource?>? OnPrimaryPlaybackSourceChanged;

    bool IsInitialized { get; }
    bool IsMuted { get; set; }
    double Volume { get; }
    int ConnectedPlaybackSourceCount { get; }
    PlaybackStatus GlobalPlaybackStatus { get; }
    IPlaybackSource? PrimaryPlaybackSource { get; }

    Task InitializePlayer(IAudioSettings settings);
    IPlaybackSource CreatePlaybackSource(PlaybackMediaSource mediaSource);
    Task ConnectPlaybackSourceAsync(IPlaybackSource playbackSource, PlaybackOptions? options);
    void DisconnectPlaybackSource(IPlaybackSource playbackSource);
    void RemoveAllPlaybackSource();
    void PlayAll();
    void PauseAll();
    void SeekPlaybackSource(TimeSpan target, IPlaybackSource playbackSource);
    void PausePlaybackSource(IPlaybackSource playbackSource);
    void PlayPlaybackSource(IPlaybackSource playbackSource);
    void SetPlaybackSourceSpeed(double speed, IPlaybackSource playbackSource);
    double GetPlaybackSourceSpeed(IPlaybackSource playbackSource);
    void SetOutputVolume(double volume);
    void SetPlaybackSourceOutputVolume(double volume, IPlaybackSource playbackSource);
    double GetPlaybackSourceOutputVolume(IPlaybackSource playbackSource);
    void SetPrimaryPlaybackSource(IPlaybackSource playbackSource);
    Task ChangePlayerServiceImplementation(IAudioSettings settings);
}
