#nullable enable
using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Platform.SystemServices;
using Windows.Media;
using Windows.Media.Playback;
using Windows.Storage.Streams;

namespace HyPlayer.WinDesktop.SystemServices;

/// <summary>
/// Windows System Media Transport Controls (SMTC) integration for desktop Win32 / MSIX hosts.
/// Acquires SMTC through a headless <see cref="MediaPlayer" /> instance so no UWP CoreWindow is required.
/// </summary>
public sealed class WindowsSmtcMediaSessionService : ISystemMediaSessionService
{
    private readonly object _gate = new();
    private MediaPlayer? _anchorPlayer;
    private SystemMediaTransportControls? _smtc;
    private InMemoryRandomAccessStream? _thumbnailStream;
    private int _timelineUpdating;
    private bool _disposed;

    public bool IsSupported => OperatingSystem.IsWindows();

    public event Action<SystemMediaCommand>? CommandRequested;
    public event Action<TimeSpan>? PlaybackPositionChangeRequested;

    public void Initialize()
    {
        lock (_gate)
        {
            if (_disposed || _smtc is not null)
                return;

            try
            {
                var player = new MediaPlayer
                {
                    AutoPlay = false
                };
                player.CommandManager.IsEnabled = false;

                var smtc = player.SystemMediaTransportControls;
                smtc.IsEnabled = true;
                smtc.IsPlayEnabled = true;
                smtc.IsPauseEnabled = true;
                smtc.IsNextEnabled = true;
                smtc.IsPreviousEnabled = true;
                smtc.IsStopEnabled = false;
                smtc.ButtonPressed += OnButtonPressed;
                smtc.PlaybackPositionChangeRequested += OnPlaybackPositionChangeRequested;

                _anchorPlayer = player;
                _smtc = smtc;
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Windows SMTC initialization failed: {ex}");
            }
        }
    }

    public void UpdatePlaybackState(SystemMediaPlaybackState state)
    {
        var smtc = GetSmtc();
        if (smtc is null) return;

        try
        {
            smtc.PlaybackStatus = state switch
            {
                SystemMediaPlaybackState.Playing => MediaPlaybackStatus.Playing,
                SystemMediaPlaybackState.Paused => MediaPlaybackStatus.Paused,
                _ => MediaPlaybackStatus.Closed
            };
        }
        catch (Exception ex) when (ex is COMException or ObjectDisposedException)
        {
            Debug.WriteLine($"Windows SMTC status update failed: {ex.Message}");
        }
    }

    public void UpdateTimeline(TimeSpan position, TimeSpan duration)
    {
        var smtc = GetSmtc();
        if (smtc is null || Interlocked.CompareExchange(ref _timelineUpdating, 1, 0) != 0)
            return;

        try
        {
            var safeDuration = duration < TimeSpan.Zero ? TimeSpan.Zero : duration;
            var safePosition = position < TimeSpan.Zero
                ? TimeSpan.Zero
                : safeDuration > TimeSpan.Zero && position > safeDuration
                    ? safeDuration
                    : position;

            smtc.UpdateTimelineProperties(new SystemMediaTransportControlsTimelineProperties
            {
                StartTime = TimeSpan.Zero,
                MinSeekTime = TimeSpan.Zero,
                Position = safePosition,
                EndTime = safeDuration,
                MaxSeekTime = safeDuration
            });
        }
        catch (Exception ex) when (ex is COMException or ObjectDisposedException)
        {
            Debug.WriteLine($"Windows SMTC timeline update failed: {ex.Message}");
        }
        finally
        {
            Volatile.Write(ref _timelineUpdating, 0);
        }
    }

    public void UpdateMetadata(string title, string artist, string albumTitle)
    {
        var smtc = GetSmtc();
        if (smtc is null) return;

        try
        {
            var updater = smtc.DisplayUpdater;
            updater.Type = MediaPlaybackType.Music;
            updater.MusicProperties.Title = title ?? string.Empty;
            updater.MusicProperties.Artist = artist ?? string.Empty;
            updater.MusicProperties.AlbumTitle = albumTitle ?? string.Empty;
            updater.Update();
        }
        catch (Exception ex) when (ex is COMException or ObjectDisposedException)
        {
            Debug.WriteLine($"Windows SMTC metadata update failed: {ex.Message}");
        }
    }

    public async Task UpdateThumbnailAsync(byte[] imageBytes)
    {
        if (imageBytes.Length == 0 || _disposed)
            return;

        var smtc = GetSmtc();
        if (smtc is null) return;

        InMemoryRandomAccessStream? stream = null;
        try
        {
            stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(imageBytes.AsBuffer()).AsTask().ConfigureAwait(false);
            await stream.FlushAsync().AsTask().ConfigureAwait(false);
            stream.Seek(0);

            InMemoryRandomAccessStream? previous;
            lock (_gate)
            {
                if (_disposed || _smtc is null)
                {
                    stream.Dispose();
                    return;
                }

                previous = _thumbnailStream;
                _thumbnailStream = stream;
                smtc = _smtc;
            }

            var updater = smtc.DisplayUpdater;
            updater.Type = MediaPlaybackType.Music;
            updater.Thumbnail = RandomAccessStreamReference.CreateFromStream(stream);
            updater.Update();
            previous?.Dispose();
        }
        catch (Exception ex) when (ex is COMException or ObjectDisposedException)
        {
            Debug.WriteLine($"Windows SMTC thumbnail update failed: {ex.Message}");
            stream?.Dispose();
        }
    }

    private SystemMediaTransportControls? GetSmtc()
    {
        lock (_gate)
            return _disposed ? null : _smtc;
    }

    private void OnButtonPressed(SystemMediaTransportControls sender, SystemMediaTransportControlsButtonPressedEventArgs args)
    {
        var command = args.Button switch
        {
            SystemMediaTransportControlsButton.Play => (SystemMediaCommand?)SystemMediaCommand.Play,
            SystemMediaTransportControlsButton.Pause => SystemMediaCommand.Pause,
            SystemMediaTransportControlsButton.Next => SystemMediaCommand.Next,
            SystemMediaTransportControlsButton.Previous => SystemMediaCommand.Previous,
            _ => null
        };

        if (command is { } cmd)
            CommandRequested?.Invoke(cmd);
    }

    private void OnPlaybackPositionChangeRequested(
        SystemMediaTransportControls sender,
        PlaybackPositionChangeRequestedEventArgs args)
    {
        PlaybackPositionChangeRequested?.Invoke(args.RequestedPlaybackPosition);
    }

    public void Dispose()
    {
        MediaPlayer? player;
        SystemMediaTransportControls? smtc;
        InMemoryRandomAccessStream? thumbnail;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            player = _anchorPlayer;
            smtc = _smtc;
            thumbnail = _thumbnailStream;
            _anchorPlayer = null;
            _smtc = null;
            _thumbnailStream = null;
        }

        if (smtc is not null)
        {
            try
            {
                smtc.ButtonPressed -= OnButtonPressed;
                smtc.PlaybackPositionChangeRequested -= OnPlaybackPositionChangeRequested;
                smtc.IsEnabled = false;
            }
            catch
            {
            }
        }

        try { thumbnail?.Dispose(); } catch { }
        try { player?.Dispose(); } catch { }
    }
}
