using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Playback.Abstractions.Interfaces;
using HyPlayer.Playback.Abstractions.Models;
using HyPlayer.UWP.Chopin.Dsp;

namespace HyPlayer.Playback.Audio;

/// <summary>
/// Cross-platform playback engine backed by FFmpeg (libav*) decoding,
/// Chopin C# DSP (PeakLimiter / SignalsmithStretch / SpeedResampler), and miniaudio output.
/// </summary>
public sealed class MiniaudioPlayer : IPlayer, IDisposable
{
    private const int DefaultSampleRate = 48000;
    private const int Channels = 2;
    private const int FftRingCapacity = 4096;

    private readonly object _syncRoot = new();
    private readonly HashSet<AudioPlaybackSource> _sources = [];
    private readonly Timer _positionTimer;
    private readonly float[] _fftRing = new float[FftRingCapacity];

    private AudioPlaybackSource[] _activeSourcesSnapshot = [];
    private AudioPlaybackSource? _primaryPlaybackSource;
    private PlaybackStatus _globalPlaybackStatus = PlaybackStatus.Closed;

    private nint _output;
    private GCHandle _selfHandle;
    private int _sampleRate = DefaultSampleRate;
    private string _currentDeviceId = string.Empty;
    private PeakLimiter _limiter = new(DefaultSampleRate);
    private float[] _mixScratch = new float[4096 * Channels];

    private bool _initialized;
    private bool _disposed;
    private volatile bool _muted;
    private long _volumeBits = BitConverter.DoubleToInt64Bits(1d);
    private volatile bool _enableFftProcessing;
    private long _fftWritePos;

    // Master fade state (for PlayAll(fadeIn) / PauseAllAsync(fadeOut))
    private readonly object _masterRampLock = new();
    private TaskCompletionSource<bool>? _masterRampCompletion;
    private int _masterRampVersion;
    private int _appliedMasterRampVersion;
    private long _masterTargetBits = BitConverter.DoubleToInt64Bits(1d);
    private int _masterRampRequestFrames;
    private double _masterFade = 1d;
    private double _masterRampStart = 1d;
    private double _masterRampEnd = 1d;
    private int _masterRampTotal;
    private int _masterRampElapsed;

    // Primary audio clock updated on every audio callback
    private long _clockTimestamp;
    private long _clockPositionBits;
    private long _clockSpeedBits = BitConverter.DoubleToInt64Bits(1d);
    private volatile bool _clockValid;

    public MiniaudioPlayer()
    {
        _positionTimer = new Timer(OnPositionTimerTick, null, Timeout.Infinite, Timeout.Infinite);
    }

    public event Action<TimeSpan>? OnPositionChanged;
    public event Action<IPlaybackSource>? OnTrackReachesEnd;
    public event Action<IPlaybackSource, PlaybackStatus>? OnPlaybackSourceStatusChanged;
    public event Action<PlaybackStatus>? OnGlobalPlaybackStatusChanged;
    public event Action<IPlaybackSource?>? OnPrimaryPlaybackSourceChanged;
    public event Action<IPlaybackSource, Exception>? OnPlaybackSourceFailed { add { } remove { } }

    public bool IsInitialized => _initialized;

    public bool IsMuted
    {
        get => _muted;
        set
        {
            ThrowIfDisposed();
            _muted = value;
        }
    }

    public double Volume => BitConverter.Int64BitsToDouble(Volatile.Read(ref _volumeBits));

    public int ConnectedPlaybackSourceCount
    {
        get
        {
            lock (_syncRoot)
                return _sources.Count;
        }
    }

    public PlaybackStatus GlobalPlaybackStatus => _globalPlaybackStatus;

    public IPlaybackSource? PrimaryPlaybackSource => Volatile.Read(ref _primaryPlaybackSource);

    public TimeSpan PrimaryDuration
    {
        get
        {
            var primary = Volatile.Read(ref _primaryPlaybackSource);
            return primary?.Duration ?? TimeSpan.Zero;
        }
    }

    public bool EnableFFTProcessing
    {
        get => _enableFftProcessing;
        set => _enableFftProcessing = value;
    }

    public Task InitializePlayer(IAudioSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ThrowIfDisposed();

        lock (_syncRoot)
        {
            if (_initialized)
                return Task.CompletedTask;

            _enableFftProcessing = settings.EnableFFTProcessing;
            _selfHandle = GCHandle.Alloc(this, GCHandleType.Normal);
            OpenOutputLocked(settings.DefaultDeviceId ?? string.Empty, DefaultSampleRate);

            _initialized = true;
            Volatile.Write(ref _volumeBits, BitConverter.DoubleToInt64Bits(Math.Clamp(settings.OutputVolume, 0d, 1d)));
            _positionTimer.Change(100, 100);
        }

        return Task.CompletedTask;
    }

    public IPlaybackSource CreatePlaybackSource(PlaybackMediaSource mediaSource)
    {
        var rate = _sampleRate > 0 ? _sampleRate : DefaultSampleRate;
        return new AudioPlaybackSource(mediaSource, rate);
    }

    public async Task ConnectPlaybackSourceAsync(
        IPlaybackSource playbackSource,
        PlaybackOptions? options,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        EnsureInitialized();
        cancellationToken.ThrowIfCancellationRequested();
        var source = GetSource(playbackSource);

        options ??= new PlaybackOptions();
        int requestedDecodeRate;
        lock (_syncRoot)
        {
            if (_sources.Contains(source))
                throw new ArgumentException("Playback source is already connected.", nameof(playbackSource));

            var canFollowSourceRate =
                (_primaryPlaybackSource is null || options.SetAsPrimarySource) &&
                !HasOtherPlayingSourcesLocked(source);
            requestedDecodeRate = canFollowSourceRate ? 0 : _sampleRate;
        }

        await source.OpenAsync(requestedDecodeRate, cancellationToken).ConfigureAwait(false);
        source.SetVolumeImmediate(Math.Clamp(options.Volume, 0d, 1d));
        source.SetAudioGain(options.AudioGain);
        if (Math.Abs(options.Speed - 1d) > 0.001d)
            source.SetSpeed(options.Speed, options.PreservePitch);

        var primaryChanged = false;
        lock (_syncRoot)
        {
            if (_disposed)
            {
                source.ReleaseResources();
                throw new ObjectDisposedException(nameof(MiniaudioPlayer));
            }

            if (cancellationToken.IsCancellationRequested)
            {
                source.ReleaseResources();
                cancellationToken.ThrowIfCancellationRequested();
            }

            if ((_primaryPlaybackSource is null || options.SetAsPrimarySource) &&
                !HasOtherPlayingSourcesLocked(source))
            {
                var desiredRate = ClampSupportedRate(source.SourceSampleRate);
                var actualRate = EnsureOutputSampleRateLocked(desiredRate);
                if (source.OutputSampleRate != actualRate)
                    source.ReconfigureOutputRate(actualRate);
            }
            else if (source.OutputSampleRate != _sampleRate)
            {
                source.ReconfigureOutputRate(_sampleRate);
            }

            _sources.Add(source);
            PublishSourcesSnapshotLocked();
            if (_primaryPlaybackSource is null || options.SetAsPrimarySource)
            {
                Volatile.Write(ref _primaryPlaybackSource, source);
                primaryChanged = true;
                ResetClockFromPrimary(source);
            }
        }

        if (primaryChanged)
            OnPrimaryPlaybackSourceChanged?.Invoke(source);

        if (options.AutoPlay)
        {
            PlayPlaybackSource(source);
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

        lock (_syncRoot)
        {
            if (!_sources.Remove(source))
                return;
            if (ReferenceEquals(_primaryPlaybackSource, source))
            {
                Volatile.Write(ref _primaryPlaybackSource, null);
                _clockValid = false;
                primaryChanged = true;
            }
            PublishSourcesSnapshotLocked();
        }

        source.ReleaseResources();

        if (primaryChanged)
            OnPrimaryPlaybackSourceChanged?.Invoke(null);
    }

    public void RemoveAllPlaybackSource()
    {
        ThrowIfDisposed();
        AudioPlaybackSource[] snapshot;
        var primaryChanged = false;

        lock (_syncRoot)
        {
            snapshot = _sources.ToArray();
            _sources.Clear();
            primaryChanged = _primaryPlaybackSource is not null;
            Volatile.Write(ref _primaryPlaybackSource, null);
            _clockValid = false;
            PublishSourcesSnapshotLocked();
        }

        foreach (var source in snapshot)
            source.ReleaseResources();

        if (primaryChanged)
            OnPrimaryPlaybackSourceChanged?.Invoke(null);
        SetGlobalPlaybackStatus(PlaybackStatus.Closed);
    }

    public void PlayAll() => PlayAll(TimeSpan.Zero);

    public void PlayAll(TimeSpan fadeIn)
    {
        ThrowIfDisposed();
        EnsureInitialized();
        var snapshot = Volatile.Read(ref _activeSourcesSnapshot);
        if (snapshot.Length == 0)
            return;

        if (fadeIn > TimeSpan.Zero)
        {
            SetMasterFadeImmediate(0d);
            _ = RampMasterFadeAsync(1d, fadeIn);
        }
        else
        {
            SetMasterFadeImmediate(1d);
        }

        foreach (var source in snapshot)
            PlayPlaybackSource(source);
        SetGlobalPlaybackStatus(PlaybackStatus.Playing);
    }

    public void PauseAll()
    {
        ThrowIfDisposed();
        SetMasterFadeImmediate(1d);
        var snapshot = Volatile.Read(ref _activeSourcesSnapshot);
        foreach (var source in snapshot)
            PausePlaybackSource(source);
        SetGlobalPlaybackStatus(PlaybackStatus.Paused);
    }

    public async Task PauseAllAsync(TimeSpan fadeOut)
    {
        ThrowIfDisposed();
        if (fadeOut > TimeSpan.Zero && _globalPlaybackStatus == PlaybackStatus.Playing)
        {
            await RampMasterFadeAsync(0d, fadeOut).ConfigureAwait(false);
        }

        PauseAll();
    }

    public void SeekPlaybackSource(TimeSpan target, IPlaybackSource playbackSource)
    {
        ThrowIfDisposed();
        var source = GetConnectedSource(playbackSource);
        source.Seek(target);
        if (ReferenceEquals(source, Volatile.Read(ref _primaryPlaybackSource)))
            ResetClockFromPrimary(source);
    }

    public void PausePlaybackSource(IPlaybackSource playbackSource)
    {
        ThrowIfDisposed();
        var source = GetConnectedSource(playbackSource);
        source.IsPlaying = false;
        source.PlaybackStatus = PlaybackStatus.Paused;
        OnPlaybackSourceStatusChanged?.Invoke(source, PlaybackStatus.Paused);
        if (ReferenceEquals(source, Volatile.Read(ref _primaryPlaybackSource)))
        {
            ResetClockFromPrimary(source);
            SetGlobalPlaybackStatus(PlaybackStatus.Paused);
        }
    }

    public void PlayPlaybackSource(IPlaybackSource playbackSource)
    {
        ThrowIfDisposed();
        EnsureInitialized();
        var source = GetConnectedSource(playbackSource);

        lock (_syncRoot)
        {
            if (!HasOtherPlayingSourcesLocked(source) && source.PositionSeconds < 0.05d)
            {
                var desiredRate = ClampSupportedRate(source.SourceSampleRate);
                var actualRate = EnsureOutputSampleRateLocked(desiredRate);
                if (source.OutputSampleRate != actualRate)
                    source.ReconfigureOutputRate(actualRate);
            }
            else if (source.OutputSampleRate != _sampleRate)
            {
                source.ReconfigureOutputRate(_sampleRate);
            }
        }

        source.IsPlaying = true;
        source.PlaybackStatus = PlaybackStatus.Playing;
        OnPlaybackSourceStatusChanged?.Invoke(source, PlaybackStatus.Playing);
        if (ReferenceEquals(source, Volatile.Read(ref _primaryPlaybackSource)))
        {
            ResetClockFromPrimary(source);
            SetGlobalPlaybackStatus(PlaybackStatus.Playing);
        }
    }

    public void SetPlaybackSourceSpeed(double speed, IPlaybackSource playbackSource, bool preservePitch = true)
    {
        ThrowIfDisposed();
        var source = GetConnectedSource(playbackSource);
        source.SetSpeed(speed, preservePitch);
        if (ReferenceEquals(source, Volatile.Read(ref _primaryPlaybackSource)))
            ResetClockFromPrimary(source);
    }

    public double GetPlaybackSourceSpeed(IPlaybackSource playbackSource)
    {
        ThrowIfDisposed();
        return GetConnectedSource(playbackSource).Speed;
    }

    public void SetOutputVolume(double newVolume)
    {
        ThrowIfDisposed();
        var clamped = Math.Clamp(double.IsFinite(newVolume) ? newVolume : 1d, 0d, 1d);
        Volatile.Write(ref _volumeBits, BitConverter.DoubleToInt64Bits(clamped));
    }

    public void SetPlaybackSourceOutputVolume(double newVolume, IPlaybackSource playbackSource)
    {
        ThrowIfDisposed();
        GetConnectedSource(playbackSource).SetVolumeImmediate(newVolume);
    }

    public void SetPlaybackSourceAudioGain(double audioGain, IPlaybackSource playbackSource)
    {
        ThrowIfDisposed();
        GetConnectedSource(playbackSource).SetAudioGain(audioGain);
    }

    public Task<bool> RampPlaybackSourceVolumeAsync(
        IPlaybackSource playbackSource,
        double target,
        TimeSpan duration,
        FadeCurve curve = FadeCurve.EqualPower)
    {
        ThrowIfDisposed();
        return GetConnectedSource(playbackSource).RampVolumeAsync(target, duration, curve);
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
        lock (_syncRoot)
        {
            if (!ReferenceEquals(_primaryPlaybackSource, source))
            {
                Volatile.Write(ref _primaryPlaybackSource, source);
                changed = true;
                ResetClockFromPrimary(source);
            }
        }

        if (changed)
            OnPrimaryPlaybackSourceChanged?.Invoke(source);
    }

    public bool TryGetPrimaryClock(out object? clock, out TimeSpan position, out double speed)
    {
        var primary = Volatile.Read(ref _primaryPlaybackSource);
        if (!_initialized || _disposed || primary is null || !primary.IsOpen)
        {
            clock = null;
            position = TimeSpan.Zero;
            speed = 1d;
            return false;
        }

        var now = Stopwatch.GetTimestamp();
        if (_clockValid)
        {
            var baseTs = Volatile.Read(ref _clockTimestamp);
            var basePosSec = BitConverter.Int64BitsToDouble(Volatile.Read(ref _clockPositionBits));
            var baseSpeed = BitConverter.Int64BitsToDouble(Volatile.Read(ref _clockSpeedBits));

            var posSec = basePosSec;
            if (primary.IsPlaying && baseTs > 0)
            {
                var elapsed = Stopwatch.GetElapsedTime(baseTs, now).TotalSeconds;
                if (elapsed > 0 && elapsed < 0.08)
                    posSec += elapsed * baseSpeed;
            }

            if (primary.Duration > TimeSpan.Zero && posSec > primary.Duration.TotalSeconds)
                posSec = primary.Duration.TotalSeconds;
            if (posSec < 0 || !double.IsFinite(posSec))
                posSec = 0;

            clock = primary;
            position = TimeSpan.FromSeconds(posSec);
            speed = baseSpeed;
            return true;
        }

        clock = primary;
        position = TimeSpan.FromSeconds(Math.Max(0d, primary.PositionSeconds));
        speed = primary.Speed;
        return true;
    }

    public bool TryReadPrimaryPcm(float[] monoSamples, out int sampleRate)
    {
        sampleRate = _sampleRate;
        if (monoSamples is null || monoSamples.Length == 0)
            return false;

        if (!_initialized || _disposed || !_enableFftProcessing || _globalPlaybackStatus != PlaybackStatus.Playing)
            return false;

        var count = Math.Min(monoSamples.Length, FftRingCapacity);
        var writePos = Volatile.Read(ref _fftWritePos);
        if (writePos < count)
            return false;

        var start = (int)((writePos - count) % FftRingCapacity);
        var first = Math.Min(count, FftRingCapacity - start);
        Array.Copy(_fftRing, start, monoSamples, 0, first);
        var second = count - first;
        if (second > 0)
            Array.Copy(_fftRing, 0, monoSamples, first, second);

        sampleRate = _sampleRate;
        return true;
    }

    public Task ChangePlayerServiceImplementation(IAudioSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ThrowIfDisposed();

        var requestedDevice = settings.DefaultDeviceId ?? string.Empty;
        lock (_syncRoot)
        {
            Volatile.Write(ref _volumeBits, BitConverter.DoubleToInt64Bits(Math.Clamp(settings.OutputVolume, 0d, 1d)));
            _enableFftProcessing = settings.EnableFFTProcessing;
            if (!_initialized)
                return InitializePlayer(settings);

            if (string.Equals(requestedDevice, _currentDeviceId, StringComparison.Ordinal))
                return Task.CompletedTask;

            if (_output != 0)
            {
                NativeAudioBindings.OutputDestroy(_output);
                _output = 0;
            }

            OpenOutputLocked(requestedDevice, _sampleRate);
        }

        return Task.CompletedTask;
    }

    public int CurrentOutputSampleRate => Volatile.Read(ref _sampleRate);

    private void SetMasterFadeImmediate(double target)
    {
        TaskCompletionSource<bool>? previous;
        lock (_masterRampLock)
        {
            previous = _masterRampCompletion;
            _masterRampCompletion = null;
        }
        previous?.TrySetResult(false);

        Volatile.Write(ref _masterTargetBits, BitConverter.DoubleToInt64Bits(Math.Clamp(target, 0d, 1d)));
        Volatile.Write(ref _masterRampRequestFrames, 0);
        Interlocked.Increment(ref _masterRampVersion);
    }

    private Task<bool> RampMasterFadeAsync(double target, TimeSpan duration)
    {
        var frames = duration > TimeSpan.Zero
            ? (int)Math.Clamp(Math.Round(duration.TotalSeconds * _sampleRate), 0, _sampleRate * 10)
            : 0;
        if (frames <= 1)
        {
            SetMasterFadeImmediate(target);
            return Task.FromResult(true);
        }

        TaskCompletionSource<bool> tcs;
        lock (_masterRampLock)
        {
            _masterRampCompletion?.TrySetResult(false);
            tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            _masterRampCompletion = tcs;
        }

        Volatile.Write(ref _masterTargetBits, BitConverter.DoubleToInt64Bits(Math.Clamp(target, 0d, 1d)));
        Volatile.Write(ref _masterRampRequestFrames, frames);
        Interlocked.Increment(ref _masterRampVersion);
        return tcs.Task;
    }

    private void CompleteMasterRamp()
    {
        TaskCompletionSource<bool>? current;
        lock (_masterRampLock)
        {
            current = _masterRampCompletion;
            _masterRampCompletion = null;
        }
        current?.TrySetResult(true);
    }

    private void SyncMasterFade()
    {
        var ver = Volatile.Read(ref _masterRampVersion);
        if (ver == _appliedMasterRampVersion)
            return;

        _appliedMasterRampVersion = ver;
        var target = BitConverter.Int64BitsToDouble(Volatile.Read(ref _masterTargetBits));
        var frames = Volatile.Read(ref _masterRampRequestFrames);
        if (frames <= 1)
        {
            _masterFade = target;
            _masterRampStart = target;
            _masterRampEnd = target;
            _masterRampTotal = 0;
            _masterRampElapsed = 0;
        }
        else
        {
            _masterRampStart = _masterFade;
            _masterRampEnd = target;
            _masterRampTotal = frames;
            _masterRampElapsed = 0;
        }
    }

    private bool HasOtherPlayingSourcesLocked(AudioPlaybackSource? exclude)
    {
        foreach (var s in _sources)
        {
            if (!ReferenceEquals(s, exclude) && s.IsPlaying)
                return true;
        }
        return false;
    }

    private static int ClampSupportedRate(int rate) =>
        rate is >= 8000 and <= 384000 ? rate : DefaultSampleRate;

    private int EnsureOutputSampleRateLocked(int requestedRate)
    {
        var target = ClampSupportedRate(requestedRate);
        if (_output != 0 && _sampleRate == target)
            return _sampleRate;

        if (_output != 0)
        {
            NativeAudioBindings.OutputDestroy(_output);
            _output = 0;
        }

        OpenOutputLocked(_currentDeviceId, target);
        return _sampleRate;
    }

    private unsafe void OpenOutputLocked(string deviceId, int requestedSampleRate)
    {
        var errBuf = stackalloc byte[512];
        delegate* unmanaged[Cdecl]<nint, float*, uint, void> cb = &NativeAudioCallback;
        var targetRate = ClampSupportedRate(requestedSampleRate);
        var outHandle = NativeAudioBindings.OutputCreate(
            targetRate,
            Channels,
            string.IsNullOrWhiteSpace(deviceId) ? null : deviceId,
            cb,
            GCHandle.ToIntPtr(_selfHandle),
            errBuf,
            512);

        if (outHandle == 0)
        {
            var err = NativeAudioBindings.ReadUtf8Error(errBuf, 512);
            throw new AudioPlaybackException($"Failed to initialize audio output: {err}");
        }

        if (NativeAudioBindings.OutputStart(outHandle) != 0)
        {
            NativeAudioBindings.OutputDestroy(outHandle);
            throw new AudioPlaybackException("Failed to start miniaudio output device.");
        }

        _output = outHandle;
        _currentDeviceId = deviceId;
        var actualRate = NativeAudioBindings.OutputGetSampleRate(outHandle);
        if (actualRate > 0)
            Volatile.Write(ref _sampleRate, actualRate);
        _limiter = new PeakLimiter(_sampleRate);
        Volatile.Write(ref _fftWritePos, 0);
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe void NativeAudioCallback(nint userData, float* output, uint frameCount)
    {
        if (output == null || frameCount == 0)
            return;

        var totalSamples = (int)frameCount * Channels;
        var outSpan = new Span<float>(output, totalSamples);
        outSpan.Clear();

        if (userData == 0)
            return;

        try
        {
            var handle = GCHandle.FromIntPtr(userData);
            if (handle.Target is MiniaudioPlayer player)
                player.RenderAudio(outSpan, (int)frameCount);
        }
        catch
        {
            outSpan.Clear();
        }
    }

    private void RenderAudio(Span<float> output, int frameCount)
    {
        if (_disposed)
            return;

        var sampleCount = frameCount * Channels;
        if (_mixScratch.Length < sampleCount)
            _mixScratch = new float[sampleCount];

        var scratch = _mixScratch.AsSpan(0, sampleCount);
        var sources = Volatile.Read(ref _activeSourcesSnapshot);
        var anyMixed = false;

        for (var i = 0; i < sources.Length; i++)
        {
            var source = sources[i];
            if (source.MixInto(output, scratch, out var reachedEnd))
                anyMixed = true;

            if (reachedEnd)
            {
                ThreadPool.QueueUserWorkItem(static state =>
                {
                    var (p, s) = ((MiniaudioPlayer, AudioPlaybackSource))state!;
                    p.HandleTrackEnded(s);
                }, (this, source));
            }
        }

        var primary = Volatile.Read(ref _primaryPlaybackSource);
        if (primary is not null && primary.IsOpen)
        {
            Volatile.Write(ref _clockPositionBits, BitConverter.DoubleToInt64Bits(primary.PositionSeconds));
            Volatile.Write(ref _clockSpeedBits, BitConverter.DoubleToInt64Bits(primary.Speed));
            Volatile.Write(ref _clockTimestamp, Stopwatch.GetTimestamp());
            _clockValid = true;
        }

        if (!anyMixed)
            return;

        if (_enableFftProcessing && !_muted)
        {
            var writePos = Volatile.Read(ref _fftWritePos);
            for (var i = 0; i < frameCount; i++)
            {
                var mono = (output[i * Channels] + output[i * Channels + 1]) * 0.5f;
                _fftRing[(int)(writePos % FftRingCapacity)] = mono;
                writePos++;
            }
            Volatile.Write(ref _fftWritePos, writePos);
        }

        SyncMasterFade();

        var baseMasterGain = _muted ? 0d : Volume;
        if (baseMasterGain <= 0d && _masterRampTotal == 0)
        {
            output.Clear();
            return;
        }

        if (_masterRampTotal > 0)
        {
            var fade = _masterFade;
            var total = _masterRampTotal;
            var elapsed = _masterRampElapsed;
            var start = _masterRampStart;
            var end = _masterRampEnd;
            var finished = false;

            for (var i = 0; i < frameCount; i++)
            {
                if (total > 0)
                {
                    elapsed++;
                    if (elapsed >= total)
                    {
                        fade = end;
                        total = 0;
                        elapsed = 0;
                        finished = true;
                    }
                    else
                    {
                        var t = elapsed / (double)total;
                        fade = start + (end - start) * t;
                    }
                }

                var g = (float)(baseMasterGain * fade);
                var idx = i * Channels;
                output[idx] *= g;
                output[idx + 1] *= g;
            }

            _masterFade = fade;
            _masterRampTotal = total;
            _masterRampElapsed = elapsed;
            if (finished)
                ThreadPool.QueueUserWorkItem(static state => ((MiniaudioPlayer)state!).CompleteMasterRamp(), this);
        }
        else
        {
            var gain = (float)(baseMasterGain * _masterFade);
            if (gain <= 0f)
            {
                output.Clear();
                return;
            }

            if (MathF.Abs(gain - 1f) > 1e-6f)
            {
                for (var i = 0; i < sampleCount; i++)
                    output[i] *= gain;
            }
        }

        _limiter.Process(output);
    }

    private void HandleTrackEnded(AudioPlaybackSource source)
    {
        lock (_syncRoot)
        {
            if (!_sources.Contains(source))
                return;
            source.PlaybackStatus = PlaybackStatus.Closed;
        }

        OnPlaybackSourceStatusChanged?.Invoke(source, PlaybackStatus.Closed);
        OnTrackReachesEnd?.Invoke(source);
    }

    private void OnPositionTimerTick(object? state)
    {
        if (!_initialized || _disposed || _globalPlaybackStatus != PlaybackStatus.Playing)
            return;

        var primary = Volatile.Read(ref _primaryPlaybackSource);
        if (primary is null || !primary.IsOpen)
            return;

        var sec = primary.PositionSeconds;
        if (sec >= 0d && double.IsFinite(sec))
            OnPositionChanged?.Invoke(TimeSpan.FromSeconds(sec));
    }

    private void ResetClockFromPrimary(AudioPlaybackSource source)
    {
        Volatile.Write(ref _clockPositionBits, BitConverter.DoubleToInt64Bits(source.PositionSeconds));
        Volatile.Write(ref _clockSpeedBits, BitConverter.DoubleToInt64Bits(source.Speed));
        Volatile.Write(ref _clockTimestamp, Stopwatch.GetTimestamp());
        _clockValid = source.IsOpen;
    }

    private void PublishSourcesSnapshotLocked()
    {
        Volatile.Write(ref _activeSourcesSnapshot, _sources.ToArray());
    }

    private AudioPlaybackSource GetConnectedSource(IPlaybackSource playbackSource)
    {
        var source = GetSource(playbackSource);
        lock (_syncRoot)
        {
            if (!_sources.Contains(source) || !source.IsOpen)
                throw new ArgumentException("Playback source is not connected.", nameof(playbackSource));
        }
        return source;
    }

    private static AudioPlaybackSource GetSource(IPlaybackSource playbackSource) =>
        playbackSource as AudioPlaybackSource
        ?? throw new ArgumentException("Playback source was not created by MiniaudioPlayer.", nameof(playbackSource));

    private void SetGlobalPlaybackStatus(PlaybackStatus status)
    {
        if (_globalPlaybackStatus == status)
            return;
        _globalPlaybackStatus = status;
        OnGlobalPlaybackStatusChanged?.Invoke(status);
    }

    private void EnsureInitialized()
    {
        if (!_initialized)
            throw new InvalidOperationException("MiniaudioPlayer has not been initialized.");
    }

    private void ThrowIfDisposed() => ObjectDisposedException.ThrowIf(_disposed, this);

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        _positionTimer.Dispose();
        SetMasterFadeImmediate(1d);

        AudioPlaybackSource[] snapshot;
        nint outputToDestroy;
        GCHandle handleToFree = default;

        lock (_syncRoot)
        {
            snapshot = _sources.ToArray();
            _sources.Clear();
            Volatile.Write(ref _activeSourcesSnapshot, []);
            Volatile.Write(ref _primaryPlaybackSource, null);
            _clockValid = false;
            outputToDestroy = _output;
            _output = 0;
            _initialized = false;
            if (_selfHandle.IsAllocated)
            {
                handleToFree = _selfHandle;
                _selfHandle = default;
            }
        }

        if (outputToDestroy != 0)
            NativeAudioBindings.OutputDestroy(outputToDestroy);

        if (handleToFree.IsAllocated)
            handleToFree.Free();

        foreach (var source in snapshot)
            source.Dispose();
    }
}
