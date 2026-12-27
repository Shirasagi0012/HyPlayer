using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using ManagedBass;
using BassPlaybackState = ManagedBass.PlaybackState;

namespace HyPlayer.Playback.BassEngine;

/// <summary>
/// Cross-platform playback engine backed by the native BASS library.
/// </summary>
public sealed class BassPlayer : IPlayer, IDisposable
{
    private sealed record EndSyncRegistration(int Handle, SyncProcedure Procedure);

    private readonly object syncRoot = new();
    private readonly HashSet<BassPlaybackSource> sources = [];
    private readonly Dictionary<BassPlaybackSource, EndSyncRegistration> endSyncs = [];
    private readonly Timer positionTimer;
    private BassPlaybackSource? primaryPlaybackSource;
    private PlaybackStatus globalPlaybackStatus = PlaybackStatus.Closed;
    private bool initialized;
    private bool disposed;
    private bool muted;
    private double volume = 1d;
    private int currentDevice = Bass.DefaultDevice;

    public BassPlayer()
    {
        positionTimer = new Timer(OnPositionTimerTick, null, Timeout.Infinite, Timeout.Infinite);
    }

    public event Action<TimeSpan>? OnPositionChanged;
    public event Action<IPlaybackSource>? OnTrackReachesEnd;
    public event Action<IPlaybackSource, PlaybackStatus>? OnPlaybackSourceStatusChanged;
    public event Action<PlaybackStatus>? OnGlobalPlaybackStatusChanged;
    public event Action<IPlaybackSource?>? OnPrimaryPlaybackSourceChanged;

    public bool IsInitialized => initialized;

    public bool IsMuted
    {
        get => muted;
        set
        {
            ThrowIfDisposed();
            if (muted == value)
                return;
            muted = value;
            ApplyAllVolumes();
        }
    }

    public double Volume => volume;

    public int ConnectedPlaybackSourceCount
    {
        get
        {
            lock (syncRoot)
                return sources.Count;
        }
    }

    public PlaybackStatus GlobalPlaybackStatus => globalPlaybackStatus;

    public IPlaybackSource? PrimaryPlaybackSource => primaryPlaybackSource;

    public TimeSpan PrimaryDuration
    {
        get
        {
            lock (syncRoot)
                return primaryPlaybackSource?.Duration ?? TimeSpan.Zero;
        }
    }

    public bool EnableFFTProcessing { get; set; }

    public Task InitializePlayer(IAudioSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ThrowIfDisposed();
        if (initialized)
            return Task.CompletedTask;

        var device = ParseDeviceId(settings.DefaultDeviceId);
        try
        {
            if (!Bass.Init(device))
                throw new BassPlaybackException("initialize output device", Bass.LastError);

            // BASS keeps optional decoders out of the core library. Prefer
            // files shipped beside the application so a launch directory or a
            // system package is not required for FLAC/AAC/APE playback.
            LoadOptionalPlugins();
        }
        catch (Exception ex) when (ex is DllNotFoundException or BadImageFormatException or EntryPointNotFoundException)
        {
            var nativeLibraryName = OperatingSystem.IsMacOS()
                ? "libbass.dylib"
                : OperatingSystem.IsWindows()
                    ? "bass.dll"
                    : "libbass.so";
            throw new InvalidOperationException(
                $"The native BASS library could not be loaded. Install the correct {nativeLibraryName} " +
                "for this architecture in the application directory or native library search path.",
                ex);
        }

        currentDevice = device;
        initialized = true;
        volume = Math.Clamp(settings.OutputVolume, 0d, 1d);
        positionTimer.Change(100, 100);
        return Task.CompletedTask;
    }

    public IPlaybackSource CreatePlaybackSource(PlaybackMediaSource mediaSource) =>
        new BassPlaybackSource(mediaSource);

    public async Task ConnectPlaybackSourceAsync(
        IPlaybackSource playbackSource,
        PlaybackOptions? options)
    {
        ThrowIfDisposed();
        EnsureInitialized();
        if (playbackSource is not BassPlaybackSource source)
            throw new ArgumentException("Playback source was not created by BassPlayer.", nameof(playbackSource));

        options ??= new PlaybackOptions();
        lock (syncRoot)
        {
            if (sources.Contains(source))
                throw new ArgumentException("Playback source is already connected.", nameof(playbackSource));
        }

        await source.CreatePlaybackSource();
        source.OutputVolume = Math.Clamp(options.Volume, 0d, 1d);
        ApplyVolume(source);

        // Keep the managed delegate alive for as long as BASS can call it.
        // This is required for AOT and for runtimes where ManagedBass cannot
        // use its dynamic-code callback reference table.
        SyncProcedure endProcedure = (_, _, _, _) => HandleTrackEnded(source);
        var syncHandle = Bass.ChannelSetSync(source.Handle, SyncFlags.End, 0, endProcedure);
        if (syncHandle == 0)
        {
            source.ReleaseHandle();
            throw new BassPlaybackException("register end-of-stream callback", Bass.LastError);
        }

        var primaryChanged = false;
        lock (syncRoot)
        {
            sources.Add(source);
            endSyncs[source] = new EndSyncRegistration(syncHandle, endProcedure);
            if (primaryPlaybackSource is null || options.SetAsPrimarySource)
            {
                primaryPlaybackSource = source;
                primaryChanged = true;
            }
        }

        if (primaryChanged)
            OnPrimaryPlaybackSourceChanged?.Invoke(source);

        if (options.AutoPlay)
        {
            try
            {
                PlayPlaybackSource(source);
            }
            catch
            {
                DisconnectPlaybackSource(source);
                throw;
            }
        }
        else
        {
            source.PlaybackStatus = PlaybackStatus.Paused;
        }
    }

    public void DisconnectPlaybackSource(IPlaybackSource playbackSource)
    {
        ThrowIfDisposed();
        var source = GetSource(playbackSource);
        var primaryChanged = false;

        lock (syncRoot)
        {
            if (!sources.Remove(source))
                return;
            if (ReferenceEquals(primaryPlaybackSource, source))
            {
                primaryPlaybackSource = null;
                primaryChanged = true;
            }
            RemoveEndSync(source);
            source.ReleaseHandle();
        }

        if (primaryChanged)
            OnPrimaryPlaybackSourceChanged?.Invoke(null);
    }

    public void RemoveAllPlaybackSource()
    {
        ThrowIfDisposed();
        BassPlaybackSource[] snapshot;
        var primaryChanged = false;
        lock (syncRoot)
        {
            snapshot = sources.ToArray();
            sources.Clear();
            primaryChanged = primaryPlaybackSource is not null;
            primaryPlaybackSource = null;
            foreach (var source in snapshot)
            {
                RemoveEndSync(source);
                source.ReleaseHandle();
            }
        }

        if (primaryChanged)
            OnPrimaryPlaybackSourceChanged?.Invoke(null);
        SetGlobalPlaybackStatus(PlaybackStatus.Closed);
    }

    public void PlayAll()
    {
        ThrowIfDisposed();
        EnsureInitialized();
        BassPlaybackSource[] snapshot;
        lock (syncRoot)
            snapshot = sources.ToArray();
        if (snapshot.Length == 0)
            return;

        foreach (var source in snapshot)
            PlayPlaybackSource(source);
        SetGlobalPlaybackStatus(PlaybackStatus.Playing);
    }

    public void PauseAll()
    {
        ThrowIfDisposed();
        BassPlaybackSource[] snapshot;
        lock (syncRoot)
            snapshot = sources.ToArray();
        foreach (var source in snapshot)
            PausePlaybackSource(source);
        SetGlobalPlaybackStatus(PlaybackStatus.Paused);
    }

    public void SeekPlaybackSource(TimeSpan target, IPlaybackSource playbackSource)
    {
        ThrowIfDisposed();
        var source = GetConnectedSource(playbackSource);
        var clamped = target < TimeSpan.Zero ? TimeSpan.Zero : target;
        if (source.Duration > TimeSpan.Zero && clamped > source.Duration)
            clamped = source.Duration;

        var bytePosition = Bass.ChannelSeconds2Bytes(source.Handle, clamped.TotalSeconds);
        if (bytePosition < 0 || !Bass.ChannelSetPosition(source.Handle, bytePosition))
            throw new BassPlaybackException("seek", Bass.LastError);
    }

    public void PausePlaybackSource(IPlaybackSource playbackSource)
    {
        ThrowIfDisposed();
        var source = GetConnectedSource(playbackSource);
        var state = Bass.ChannelIsActive(source.Handle);
        if (state is BassPlaybackState.Playing or BassPlaybackState.Stalled &&
            !Bass.ChannelPause(source.Handle) &&
            Bass.LastError != Errors.NotPlaying)
        {
            throw new BassPlaybackException("pause channel", Bass.LastError);
        }

        source.PlaybackStatus = PlaybackStatus.Paused;
        OnPlaybackSourceStatusChanged?.Invoke(source, PlaybackStatus.Paused);
        if (ReferenceEquals(source, primaryPlaybackSource))
            SetGlobalPlaybackStatus(PlaybackStatus.Paused);
    }

    public void PlayPlaybackSource(IPlaybackSource playbackSource)
    {
        ThrowIfDisposed();
        var source = GetConnectedSource(playbackSource);
        if (!Bass.ChannelPlay(source.Handle))
            throw new BassPlaybackException("play channel", Bass.LastError);

        source.PlaybackStatus = PlaybackStatus.Playing;
        OnPlaybackSourceStatusChanged?.Invoke(source, PlaybackStatus.Playing);
        if (ReferenceEquals(source, primaryPlaybackSource))
            SetGlobalPlaybackStatus(PlaybackStatus.Playing);
    }

    public void SetPlaybackSourceSpeed(double speed, IPlaybackSource playbackSource)
    {
        ThrowIfDisposed();
        var source = GetConnectedSource(playbackSource);
        var clamped = Math.Clamp(speed, 0.5d, 2d);
        // PORT-TODO(Stage 3): use BASS_FX tempo processing when pitch-preserving
        // playback speed is restored. Base BASS frequency scaling changes pitch.
        if (!Bass.ChannelSetAttribute(
                source.Handle,
                ChannelAttribute.Frequency,
                source.BaseFrequency * clamped))
        {
            throw new BassPlaybackException("set playback speed", Bass.LastError);
        }

        source.Speed = clamped;
    }

    public double GetPlaybackSourceSpeed(IPlaybackSource playbackSource)
    {
        ThrowIfDisposed();
        return GetConnectedSource(playbackSource).Speed;
    }

    public void SetOutputVolume(double newVolume)
    {
        ThrowIfDisposed();
        volume = Math.Clamp(newVolume, 0d, 1d);
        ApplyAllVolumes();
    }

    public void SetPlaybackSourceOutputVolume(double newVolume, IPlaybackSource playbackSource)
    {
        ThrowIfDisposed();
        var source = GetConnectedSource(playbackSource);
        source.OutputVolume = Math.Clamp(newVolume, 0d, 1d);
        ApplyVolume(source);
    }

    public void SlidePlaybackSourceVolume(double newVolume, TimeSpan duration, IPlaybackSource playbackSource)
    {
        ThrowIfDisposed();
        var source = GetConnectedSource(playbackSource);
        source.OutputVolume = Math.Clamp(newVolume, 0d, 1d);
        var effectiveVolume = muted ? 0f : (float)(volume * source.OutputVolume);
        var durationMs = Math.Max(0, (int)Math.Round(duration.TotalMilliseconds));
        if (durationMs <= 1)
        {
            Bass.ChannelSetAttribute(source.Handle, ChannelAttribute.Volume, effectiveVolume);
            return;
        }

        if (!Bass.ChannelSlideAttribute(source.Handle, ChannelAttribute.Volume, effectiveVolume, durationMs))
            Bass.ChannelSetAttribute(source.Handle, ChannelAttribute.Volume, effectiveVolume);
    }

    public bool TryGetPrimaryClock(out long timestamp, out TimeSpan position, out double speed)
    {
        lock (syncRoot)
        {
            var source = primaryPlaybackSource;
            if (!initialized || disposed || source is null || source.Handle == 0)
            {
                timestamp = 0;
                position = TimeSpan.Zero;
                speed = 1d;
                return false;
            }

            var bytePosition = Bass.ChannelGetPosition(source.Handle);
            if (bytePosition < 0)
            {
                timestamp = 0;
                position = TimeSpan.Zero;
                speed = 1d;
                return false;
            }

            var seconds = Bass.ChannelBytes2Seconds(source.Handle, bytePosition);
            if (seconds < 0 || !double.IsFinite(seconds))
            {
                timestamp = 0;
                position = TimeSpan.Zero;
                speed = 1d;
                return false;
            }

            timestamp = Stopwatch.GetTimestamp();
            position = TimeSpan.FromSeconds(seconds);
            speed = source.Speed;
            return true;
        }
    }

    public bool TryReadPrimaryFft(float[] fft512, out int sampleRate)
    {
        sampleRate = 48000;
        if (fft512 is null || fft512.Length < 512) return false;
        lock (syncRoot)
        {
            var source = primaryPlaybackSource;
            if (!initialized || disposed || globalPlaybackStatus != PlaybackStatus.Playing ||
                source is null || source.Handle == 0)
                return false;

            var read = Bass.ChannelGetData(source.Handle, fft512, (int)DataFlags.FFT1024);
            if (read <= 0) return false;
            sampleRate = source.BaseFrequency > 0 ? source.BaseFrequency : 48000;
            return true;
        }
    }

    public double GetPlaybackSourceOutputVolume(IPlaybackSource playbackSource)
    {
        ThrowIfDisposed();
        return GetConnectedSource(playbackSource).OutputVolume;
    }

    public void SetPrimaryPlaybackSource(IPlaybackSource playbackSource)
    {
        ThrowIfDisposed();
        var source = GetConnectedSource(playbackSource);
        var changed = false;
        lock (syncRoot)
        {
            if (!ReferenceEquals(primaryPlaybackSource, source))
            {
                primaryPlaybackSource = source;
                changed = true;
            }
        }

        if (changed)
            OnPrimaryPlaybackSourceChanged?.Invoke(source);
    }

    public Task ChangePlayerServiceImplementation(IAudioSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ThrowIfDisposed();
        var device = ParseDeviceId(settings.DefaultDeviceId);
        if (device == currentDevice)
        {
            SetOutputVolume(settings.OutputVolume);
            return Task.CompletedTask;
        }

        if (ConnectedPlaybackSourceCount != 0)
        {
            throw new InvalidOperationException(
                "Changing the BASS output device while media sources are connected is not supported.");
        }

        if (initialized)
            Bass.Free();
        initialized = false;
        return InitializePlayer(settings);
    }

    private void HandleTrackEnded(BassPlaybackSource source)
    {
        lock (syncRoot)
        {
            if (!sources.Contains(source))
                return;
            source.PlaybackStatus = PlaybackStatus.Closed;
        }

        OnPlaybackSourceStatusChanged?.Invoke(source, PlaybackStatus.Closed);
        OnTrackReachesEnd?.Invoke(source);
    }

    private void OnPositionTimerTick(object? state)
    {
        BassPlaybackSource? source;
        TimeSpan? position = null;
        lock (syncRoot)
        {
            if (!initialized || disposed || globalPlaybackStatus != PlaybackStatus.Playing)
                return;
            source = primaryPlaybackSource;
            // BASS handles are opaque 32-bit values and may appear negative when
            // represented by a signed int. Only zero denotes an invalid handle.
            if (source is null || source.Handle == 0)
                return;

            source.RefreshDuration();
            var bytePosition = Bass.ChannelGetPosition(source.Handle);
            if (bytePosition < 0)
                return;
            var seconds = Bass.ChannelBytes2Seconds(source.Handle, bytePosition);
            if (seconds < 0 || !double.IsFinite(seconds))
                return;
            position = TimeSpan.FromSeconds(seconds);
        }

        if (position is { } value)
            OnPositionChanged?.Invoke(value);
    }

    private void ApplyAllVolumes()
    {
        BassPlaybackSource[] snapshot;
        lock (syncRoot)
            snapshot = sources.ToArray();
        foreach (var source in snapshot)
            ApplyVolume(source);
    }

    private void ApplyVolume(BassPlaybackSource source)
    {
        if (source.Handle == 0)
            return;
        var effectiveVolume = muted ? 0d : volume * source.OutputVolume;
        if (!Bass.ChannelSetAttribute(source.Handle, ChannelAttribute.Volume, effectiveVolume))
            throw new BassPlaybackException("set channel volume", Bass.LastError);
    }

    private BassPlaybackSource GetConnectedSource(IPlaybackSource playbackSource)
    {
        var source = GetSource(playbackSource);
        lock (syncRoot)
        {
            if (!sources.Contains(source) || source.Handle == 0)
                throw new ArgumentException("Playback source is not connected.", nameof(playbackSource));
        }
        return source;
    }

    private static BassPlaybackSource GetSource(IPlaybackSource playbackSource) =>
        playbackSource as BassPlaybackSource
        ?? throw new ArgumentException("Playback source was not created by BassPlayer.", nameof(playbackSource));

    private void RemoveEndSync(BassPlaybackSource source)
    {
        if (!endSyncs.Remove(source, out var registration) || source.Handle == 0)
            return;

        Bass.ChannelRemoveSync(source.Handle, registration.Handle);
    }

    private static int ParseDeviceId(string deviceId)
    {
        if (string.IsNullOrWhiteSpace(deviceId))
            return Bass.DefaultDevice;
        if (int.TryParse(deviceId, out var device))
            return device;
        throw new ArgumentException("A BASS device ID must be an integer.", nameof(deviceId));
    }

    private static void LoadOptionalPlugins()
    {
        // bass_fx and bassmix are non-plugin add-ons and must not be passed to
        // BASS_PluginLoad. They are distributed with the app for later use by
        // the playback engine, while these three libraries extend CreateStream.
        var plugins = new[]
        {
            (Name: "bassflac", FileName: "libbassflac.so"),
            (Name: "bass_aac", FileName: "libbass_aac.so"),
            (Name: "bassape", FileName: "libbassape.so")
        };

        foreach (var plugin in plugins)
        {
            var bundledPath = Path.Combine(AppContext.BaseDirectory, GetNativePluginFileName(plugin));
            if (File.Exists(bundledPath))
            {
                if (Bass.PluginLoad(bundledPath) != 0)
                    continue;
            }

            // Preserve the existing system/search-path fallback for Windows
            // and installations that provide their own BASS add-ons.
            Bass.PluginLoad(plugin.Name);
        }
    }

    private static string GetNativePluginFileName((string Name, string FileName) plugin)
    {
        if (OperatingSystem.IsWindows())
            return plugin.Name + ".dll";
        if (OperatingSystem.IsMacOS())
            return plugin.FileName.Replace(".so", ".dylib", StringComparison.Ordinal);
        return plugin.FileName;
    }

    private void SetGlobalPlaybackStatus(PlaybackStatus status)
    {
        if (globalPlaybackStatus == status)
            return;
        globalPlaybackStatus = status;
        OnGlobalPlaybackStatusChanged?.Invoke(status);
    }

    private void EnsureInitialized()
    {
        if (!initialized)
            throw new InvalidOperationException("BassPlayer has not been initialized.");
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(disposed, this);

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        positionTimer.Dispose();

        lock (syncRoot)
        {
            if (initialized)
            {
                foreach (var source in sources)
                    RemoveEndSync(source);
                endSyncs.Clear();
                Bass.Free();
                foreach (var source in sources)
                    source.InvalidateHandle();
            }
            sources.Clear();
            primaryPlaybackSource = null;
            initialized = false;
        }
    }
}
