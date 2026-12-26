#if HYPLAYER_LINUX
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Platform.SystemServices.Linux.DBus;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using Tmds.DBus.Protocol;

namespace HyPlayer.Platform.SystemServices.Linux;

/// <summary>
/// Publishes playback state and controls through the MPRIS2 session-bus API.
/// </summary>
public sealed class LinuxMprisMediaSessionService : ISystemMediaSessionService
{
    private const string ObjectPathValue = "/org/mpris/MediaPlayer2";
    private const string NoTrackPath = "/org/mpris/MediaPlayer2/TrackList/NoTrack";
    private static readonly ObjectPath ObjectPath = new(ObjectPathValue);

    private readonly object _syncRoot = new();
    private readonly IPlayer _player;
    private readonly PlaybackStateService _playbackState;
    private readonly PlaybackSettings _playbackSettings;
    private readonly CancellationTokenSource _disposeCts = new();

    private DBusConnection? _connection;
    private MprisHandler? _handler;
    private Task? _serviceTask;
    private bool _disposed;
    private string _playbackStatus = "Stopped";
    private TimeSpan _position;
    private TimeSpan _duration;
    private long _lastTimelineTimestamp;
    private string _title = string.Empty;
    private string _artist = string.Empty;
    private string _albumTitle = string.Empty;
    private string? _artUrl;
    private string? _thumbnailPath;
    private long _trackSequence;
    private long _thumbnailSequence;
    private ObjectPath _trackId = new(NoTrackPath);

    public LinuxMprisMediaSessionService(
        IPlayer player,
        PlaybackStateService playbackState,
        PlaybackSettings playbackSettings)
    {
        _player = player;
        _playbackState = playbackState;
        _playbackSettings = playbackSettings;
    }

    public bool IsSupported => OperatingSystem.IsLinux() && DBusAddress.Session is not null;

    public event Action<SystemMediaCommand>? CommandRequested;

    public event Action<TimeSpan>? PlaybackPositionChangeRequested;

    public void Initialize()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!IsSupported)
            return;

        lock (_syncRoot)
        {
            _serviceTask ??= RunServiceAsync(_disposeCts.Token);
        }
    }

    public void UpdatePlaybackState(SystemMediaPlaybackState state)
    {
        MprisHandler? handler;
        lock (_syncRoot)
        {
            _playbackStatus = state switch
            {
                SystemMediaPlaybackState.Playing => "Playing",
                SystemMediaPlaybackState.Paused => "Paused",
                _ => "Stopped"
            };
            _lastTimelineTimestamp = Stopwatch.GetTimestamp();
            handler = _handler;
        }

        handler?.EmitPlaybackStatusChanged();
    }

    public void UpdateTimeline(TimeSpan position, TimeSpan duration)
    {
        MprisHandler? handler;
        bool emitSeeked;
        bool metadataChanged;
        Dictionary<string, VariantValue>? metadata = null;
        lock (_syncRoot)
        {
            var now = Stopwatch.GetTimestamp();
            var expected = _position;
            if (_lastTimelineTimestamp != 0 && _playbackStatus == "Playing")
                expected += Stopwatch.GetElapsedTime(_lastTimelineTimestamp, now);

            emitSeeked = _lastTimelineTimestamp != 0 &&
                         Math.Abs((position - expected).TotalMilliseconds) >= 750;
            metadataChanged = duration != _duration;
            _position = ClampPosition(position, duration);
            _duration = duration < TimeSpan.Zero ? TimeSpan.Zero : duration;
            _lastTimelineTimestamp = now;
            handler = _handler;
            if (metadataChanged && _trackId.ToString() != NoTrackPath)
                metadata = BuildMetadataLocked();
        }

        if (metadata is not null)
            handler?.EmitMetadataChanged(metadata);
        if (emitSeeked)
            handler?.EmitSeeked(ToMicroseconds(position));
    }

    public void UpdateMetadata(string title, string artist, string albumTitle)
    {
        MprisHandler? handler;
        Dictionary<string, VariantValue> metadata;
        string? oldThumbnailPath;
        lock (_syncRoot)
        {
            Interlocked.Increment(ref _thumbnailSequence);
            _title = title ?? string.Empty;
            _artist = artist ?? string.Empty;
            _albumTitle = albumTitle ?? string.Empty;
            _artUrl = null;
            oldThumbnailPath = _thumbnailPath;
            _thumbnailPath = null;
            _trackId = new ObjectPath($"/org/hyplayer/Track/{++_trackSequence}");
            metadata = BuildMetadataLocked();
            handler = _handler;
        }

        TryDeleteFile(oldThumbnailPath);
        handler?.EmitMetadataChanged(metadata);
    }

    public async Task UpdateThumbnailAsync(byte[] imageBytes)
    {
        if (imageBytes.Length == 0 || _disposed)
            return;

        var sequence = Interlocked.Increment(ref _thumbnailSequence);
        var path = Path.Combine(
            Path.GetTempPath(),
            $"hyplayer-mpris-{Environment.ProcessId}-{sequence}{GetImageExtension(imageBytes)}");
        await File.WriteAllBytesAsync(path, imageBytes, _disposeCts.Token).ConfigureAwait(false);

        string? oldPath;
        MprisHandler? handler;
        Dictionary<string, VariantValue>? metadata = null;
        lock (_syncRoot)
        {
            if (_disposed || sequence != _thumbnailSequence)
            {
                oldPath = path;
                handler = null;
            }
            else
            {
                oldPath = _thumbnailPath;
                _thumbnailPath = path;
                _artUrl = new Uri(path).AbsoluteUri;
                metadata = BuildMetadataLocked();
                handler = _handler;
            }
        }

        TryDeleteFile(oldPath);
        if (metadata is not null)
            handler?.EmitMetadataChanged(metadata);
    }

    private async Task RunServiceAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            DBusConnection? connection = null;
            try
            {
                var address = DBusAddress.Session;
                if (address is null)
                    return;

                connection = new DBusConnection(address);
                await connection.ConnectAsync().ConfigureAwait(false);
                var handler = new MprisHandler(this, connection);
                connection.AddMethodHandler(handler);
                await connection.RequestNameAsync(
                    $"org.mpris.MediaPlayer2.HyPlayer.instance{Environment.ProcessId}",
                    RequestNameOptions.ReplaceExisting).ConfigureAwait(false);

                lock (_syncRoot)
                {
                    if (_disposed)
                        return;
                    _connection = connection;
                    _handler = handler;
                }

                handler.EmitCurrentState();
                var disconnectReason = await connection.DisconnectedAsync().ConfigureAwait(false);
                if (disconnectReason is not null && !cancellationToken.IsCancellationRequested)
                    Debug.WriteLine($"MPRIS session bus disconnected: {disconnectReason.Message}");
            }
            catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
            {
                Debug.WriteLine($"MPRIS initialization failed: {ex.Message}");
            }
            finally
            {
                lock (_syncRoot)
                {
                    if (ReferenceEquals(_connection, connection))
                    {
                        _handler = null;
                        _connection = null;
                    }
                }
                connection?.Dispose();
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private void RequestCommand(SystemMediaCommand command) => CommandRequested?.Invoke(command);

    private void RequestPosition(long microseconds)
    {
        TimeSpan target;
        MprisHandler? handler;
        lock (_syncRoot)
        {
            var maximum = _duration > TimeSpan.Zero
                ? ToMicroseconds(_duration)
                : TimeSpan.MaxValue.Ticks / 10;
            var clamped = Math.Clamp(microseconds, 0, maximum);
            target = TimeSpan.FromTicks(clamped * 10);
            _position = target;
            _lastTimelineTimestamp = Stopwatch.GetTimestamp();
            handler = _handler;
        }

        handler?.EmitSeeked(ToMicroseconds(target));
        PlaybackPositionChangeRequested?.Invoke(target);
    }

    private void RequestRelativePosition(long offset)
    {
        long current;
        lock (_syncRoot)
            current = ToMicroseconds(_position);

        var target = offset > 0 && current > long.MaxValue - offset
            ? long.MaxValue
            : offset < 0 && current < long.MinValue - offset
                ? long.MinValue
                : current + offset;
        RequestPosition(target);
    }

    private void SetVolume(double volume)
    {
        var clamped = Math.Clamp(volume, 0d, 1d);
        if (_player.IsInitialized)
            _player.SetOutputVolume(clamped);
        _playbackSettings.Volume = (int)Math.Round(clamped * 100);
        _playbackState.Volume = clamped;
        GetHandler()?.EmitVolumeChanged();
    }

    private MprisHandler? GetHandler()
    {
        lock (_syncRoot)
            return _handler;
    }

    private Dictionary<string, VariantValue> GetMetadataSnapshot()
    {
        lock (_syncRoot)
            return BuildMetadataLocked();
    }

    private Dictionary<string, VariantValue> BuildMetadataLocked()
    {
        var metadata = new Dictionary<string, VariantValue>
        {
            ["mpris:trackid"] = VariantValue.ObjectPath(_trackId),
            ["xesam:title"] = VariantValue.String(_title),
            ["xesam:artist"] = VariantValue.Array(new[] { _artist }),
            ["xesam:album"] = VariantValue.String(_albumTitle)
        };
        if (_duration > TimeSpan.Zero)
            metadata["mpris:length"] = VariantValue.Int64(ToMicroseconds(_duration));
        if (_artUrl is not null)
            metadata["mpris:artUrl"] = VariantValue.String(_artUrl);
        return metadata;
    }

    private static TimeSpan ClampPosition(TimeSpan position, TimeSpan duration)
    {
        if (position < TimeSpan.Zero)
            return TimeSpan.Zero;
        if (duration > TimeSpan.Zero && position > duration)
            return duration;
        return position;
    }

    private static long ToMicroseconds(TimeSpan value) => value.Ticks / 10;

    private static string GetImageExtension(ReadOnlySpan<byte> imageBytes)
    {
        if (imageBytes.StartsWith(new byte[] { 0x89, 0x50, 0x4e, 0x47 }))
            return ".png";
        if (imageBytes.StartsWith(new byte[] { 0xff, 0xd8, 0xff }))
            return ".jpg";
        if (imageBytes.StartsWith("GIF8"u8))
            return ".gif";
        if (imageBytes.Length >= 12 && imageBytes[..4].SequenceEqual("RIFF"u8) &&
            imageBytes.Slice(8, 4).SequenceEqual("WEBP"u8))
            return ".webp";
        return ".img";
    }

    private static void TryDeleteFile(string? path)
    {
        if (path is null)
            return;
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _disposeCts.Cancel();

        DBusConnection? connection;
        string? thumbnailPath;
        lock (_syncRoot)
        {
            connection = _connection;
            _handler = null;
            _connection = null;
            thumbnailPath = _thumbnailPath;
            _thumbnailPath = null;
        }

        connection?.Dispose();
        TryDeleteFile(thumbnailPath);
        _disposeCts.Dispose();
    }

    private sealed class MprisHandler : DBusHandler,
        IMediaPlayer2Handler,
        IMediaPlayer2Properties,
        IPlayerHandler,
        IPlayerProperties
    {
        private readonly LinuxMprisMediaSessionService _owner;

        public MprisHandler(LinuxMprisMediaSessionService owner, DBusConnection connection)
            : base(connection, ObjectPathValue, handlesChildPaths: false, handleOnCapturedContext: false)
        {
            _owner = owner;
        }

        public bool CanQuit => false;
        public bool CanRaise => false;
        public bool HasTrackList => false;
        public string Identity => "HyPlayer";
        public string DesktopEntry => string.Empty;
        public string[] SupportedUriSchemes => [];
        public string[] SupportedMimeTypes => [];

        public string PlaybackStatus
        {
            get
            {
                lock (_owner._syncRoot)
                    return _owner._playbackStatus;
            }
        }

        public double Rate
        {
            get => _owner._playbackState.PlaybackSpeed;
            set
            {
                if (Math.Abs(value - 1d) > 0.001)
                    throw new ArgumentOutOfRangeException(nameof(value), "Use HyPlayer UI to change playback speed.");
            }
        }

        public Dictionary<string, VariantValue> Metadata => _owner.GetMetadataSnapshot();

        public double Volume
        {
            get => _owner._playbackSettings.Volume / 100d;
            set => _owner.SetVolume(value);
        }

        public long Position
        {
            get
            {
                lock (_owner._syncRoot)
                    return ToMicroseconds(_owner._position);
            }
        }

        public double MinimumRate => 0.5d;
        public double MaximumRate => 2d;
        public bool CanGoNext => true;
        public bool CanGoPrevious => true;
        public bool CanPlay => true;
        public bool CanPause => true;
        public bool CanSeek => true;
        public bool CanControl => true;

        public ValueTask RaiseAsync() => default;
        public ValueTask QuitAsync() => default;

        public ValueTask NextAsync()
        {
            _owner.RequestCommand(SystemMediaCommand.Next);
            return default;
        }

        public ValueTask PreviousAsync()
        {
            _owner.RequestCommand(SystemMediaCommand.Previous);
            return default;
        }

        public ValueTask PauseAsync()
        {
            _owner.RequestCommand(SystemMediaCommand.Pause);
            return default;
        }

        public ValueTask PlayPauseAsync()
        {
            _owner.RequestCommand(
                PlaybackStatus == "Playing" ? SystemMediaCommand.Pause : SystemMediaCommand.Play);
            return default;
        }

        public ValueTask StopAsync()
        {
            _owner.RequestCommand(SystemMediaCommand.Pause);
            _owner.RequestPosition(0);
            return default;
        }

        public ValueTask PlayAsync()
        {
            _owner.RequestCommand(SystemMediaCommand.Play);
            return default;
        }

        public ValueTask SeekAsync(long offset)
        {
            _owner.RequestRelativePosition(offset);
            return default;
        }

        public ValueTask SetPositionAsync(ObjectPath trackId, long position)
        {
            lock (_owner._syncRoot)
            {
                if (trackId.ToString() != _owner._trackId.ToString() || position < 0 ||
                    (_owner._duration > TimeSpan.Zero && position > ToMicroseconds(_owner._duration)))
                    return default;
            }

            _owner.RequestPosition(position);
            return default;
        }

        public ValueTask OpenUriAsync(string uri) => default;

        public ValueTask HandleGetPropertyAsync(IMediaPlayer2Handler.GetPropertyContext context) =>
            context.Handle(this);

        public ValueTask HandleGetAllPropertiesAsync(IMediaPlayer2Handler.GetAllPropertiesContext context) =>
            context.Handle(this);

        public ValueTask HandleGetPropertyAsync(IPlayerHandler.GetPropertyContext context) =>
            context.Handle(this);

        public ValueTask HandleGetAllPropertiesAsync(IPlayerHandler.GetAllPropertiesContext context) =>
            context.Handle(this);

        public ValueTask HandleSetPropertyAsync(IPlayerHandler.SetPropertyContext context) =>
            context.Handle(this);

        public void EmitCurrentState()
        {
            Connection.EmitPlayerPropertiesChanged(
                ObjectPath,
                playbackStatus: PlaybackStatus,
                metadata: Metadata,
                volume: Volume);
        }

        public void EmitPlaybackStatusChanged() => TryEmit(() =>
            Connection.EmitPropertyChanged(ObjectPath, this, PlayerProperty.PlaybackStatus));

        public void EmitMetadataChanged(Dictionary<string, VariantValue> metadata) => TryEmit(() =>
            Connection.EmitPlayerPropertiesChanged(ObjectPath, metadata: metadata));

        public void EmitVolumeChanged() => TryEmit(() =>
            Connection.EmitPropertyChanged(ObjectPath, this, PlayerProperty.Volume));

        public void EmitSeeked(long position) => TryEmit(() =>
            Connection.EmitSeeked(ObjectPath, position));

        private static void TryEmit(Action emit)
        {
            try
            {
                emit();
            }
            catch (ObjectDisposedException)
            {
            }
            catch (DBusConnectionClosedException)
            {
            }
        }
    }
}
#endif
