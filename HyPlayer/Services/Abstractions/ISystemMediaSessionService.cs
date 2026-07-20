using System;
using System.Threading.Tasks;

namespace HyPlayer.Services.Abstractions;

public enum SystemMediaCommand
{
    Play,
    Pause,
    Next,
    Previous
}

public enum SystemMediaPlaybackState
{
    Closed,
    Playing,
    Paused
}

/// <summary>
/// Exposes optional operating-system media controls without leaking platform types.
/// </summary>
public interface ISystemMediaSessionService : IDisposable
{
    bool IsSupported { get; }

    event Action<SystemMediaCommand>? CommandRequested;

    event Action<TimeSpan>? PlaybackPositionChangeRequested;

    void Initialize();

    void UpdatePlaybackState(SystemMediaPlaybackState state);

    void UpdateTimeline(TimeSpan position, TimeSpan duration);

    void UpdateMetadata(string title, string artist, string albumTitle);

    Task UpdateThumbnailAsync(byte[] imageBytes);
}
