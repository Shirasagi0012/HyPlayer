using System;
using System.Threading.Tasks;

namespace HyPlayer.Platform.SystemServices;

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
/// Exposes optional operating-system media controls (e.g. Linux MPRIS, Windows SMTC) without leaking platform types.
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

public enum SystemNotificationUrgency : byte
{
    Low = 0,
    Normal = 1,
    Critical = 2
}

/// <summary>
/// Shows operating-system desktop notifications independently from in-app TeachingTips.
/// </summary>
public interface ISystemNotificationService
{
    bool IsSupported { get; }

    Task ShowAsync(
        string title,
        string? message = null,
        SystemNotificationUrgency urgency = SystemNotificationUrgency.Normal);
}

public sealed class UnsupportedSystemMediaSessionService : ISystemMediaSessionService
{
    public bool IsSupported => false;

    public event Action<SystemMediaCommand>? CommandRequested { add { } remove { } }

    public event Action<TimeSpan>? PlaybackPositionChangeRequested { add { } remove { } }

    public void Initialize() { }
    public void UpdatePlaybackState(SystemMediaPlaybackState state) { }
    public void UpdateTimeline(TimeSpan position, TimeSpan duration) { }
    public void UpdateMetadata(string title, string artist, string albumTitle) { }
    public Task UpdateThumbnailAsync(byte[] imageBytes) => Task.CompletedTask;
    public void Dispose() { }
}

public sealed class UnsupportedSystemNotificationService : ISystemNotificationService
{
    public bool IsSupported => false;

    public Task ShowAsync(
        string title,
        string? message = null,
        SystemNotificationUrgency urgency = SystemNotificationUrgency.Normal) =>
        Task.CompletedTask;
}
