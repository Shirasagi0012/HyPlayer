using System;
using System.Threading.Tasks;
using HyPlayer.Services.Abstractions;

namespace HyPlayer.Services.Platforms;

public sealed class UnsupportedSystemMediaSessionService : ISystemMediaSessionService
{
    public bool IsSupported => false;

    public event Action<SystemMediaCommand>? CommandRequested
    {
        add => ThrowNotSupported();
        remove => ThrowNotSupported();
    }

    public event Action<TimeSpan>? PlaybackPositionChangeRequested
    {
        add => ThrowNotSupported();
        remove => ThrowNotSupported();
    }

    public void Initialize() => ThrowNotSupported();

    public void UpdatePlaybackState(SystemMediaPlaybackState state) => ThrowNotSupported();

    public void UpdateTimeline(TimeSpan position, TimeSpan duration) => ThrowNotSupported();

    public void UpdateMetadata(string title, string artist, string albumTitle) => ThrowNotSupported();

    public Task UpdateThumbnailAsync(byte[] imageBytes) =>
        Task.FromException(new PlatformNotSupportedException(
            "System media controls are not available on this platform."));

    public void Dispose()
    {
    }

    private static void ThrowNotSupported() =>
        throw new PlatformNotSupportedException(
            "System media controls are not available on this platform.");
}
