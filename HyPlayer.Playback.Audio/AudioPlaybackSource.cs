using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using HyPlayer.UWP.Chopin.Dsp;

namespace HyPlayer.Playback.Audio;

public sealed class AudioPlaybackSource : IPlaybackSource
{
    private const int Channels = 2;
    private const int DecodeChunkFrames = 1024;
    private const double PreRollSeconds = 0.25;

    private readonly object _decoderLock = new();
    private readonly ManualResetEventSlim _decodeWake = new(false);
    private int _outputSampleRate;
    private FloatRingBuffer? _ring;

    private nint _decoder;
    private Thread? _decodeThread;
    private volatile bool _stopRequested;
    private volatile bool _disposed;
    private volatile bool _isPlaying;
    private volatile bool _decodedEndOfStream;
    private int _seeking;
    private int _eofSignaled;

    // Speed & pitch state (read by decode thread and clock)
    private bool _preservePitch = true;
    private int _speedVersion;
    private int _appliedSpeedVersion;
    private double _appliedSpeed = 1d;
    private bool _appliedPreservePitch = true;

    // Position tracked in source-time seconds (updated by audio callback & Seek)
    private long _positionBits;

    // Smooth per-source volume ramp state (mutated by caller, consumed on audio thread)
    private double _outputVolume = 1d;
    private long _targetVolumeBits = BitConverter.DoubleToInt64Bits(1d);
    private int _targetRampFrames;
    private int _volumeVersion;
    private int _appliedVolumeVersion;
    private double _currentGain = 1d;
    private double _rampEndGain = 1d;
    private double _rampStep;
    private int _rampRemaining;

    // Speed DSP instances (owned exclusively by decode thread)
    private SpeedResampler? _speedResampler;
    private TimeStretcher? _timeStretcher;
    private double _stretchInputCarry;

    internal AudioPlaybackSource(PlaybackMediaSource mediaSource, int initialSampleRate)
    {
        MediaSource = mediaSource ?? throw new ArgumentNullException(nameof(mediaSource));
        _outputSampleRate = initialSampleRate > 0 ? initialSampleRate : 48000;
    }

    public string Name { get; set; } = string.Empty;

    public PlaybackMediaSource MediaSource { get; }

    public PlaybackStatus PlaybackStatus { get; internal set; } = PlaybackStatus.Closed;

    public TimeSpan Duration { get; private set; }

    internal int OutputSampleRate => Volatile.Read(ref _outputSampleRate);

    internal int SourceSampleRate { get; private set; } = 44100;

    internal bool IsOpen => Volatile.Read(ref _decoder) != 0;

    internal bool IsPlaying
    {
        get => _isPlaying;
        set
        {
            _isPlaying = value;
            if (value)
                _decodeWake.Set();
        }
    }

    internal double OutputVolume => Volatile.Read(ref _outputVolume);

    internal double Speed => BitConverter.Int64BitsToDouble(Volatile.Read(ref _speedBits));

    private long _speedBits = BitConverter.DoubleToInt64Bits(1d);

    internal double PositionSeconds
    {
        get => BitConverter.Int64BitsToDouble(Volatile.Read(ref _positionBits));
        private set => Volatile.Write(ref _positionBits, BitConverter.DoubleToInt64Bits(value));
    }

    public Task CreatePlaybackSource() => OpenAsync(0);

    internal Task OpenAsync(int requestedTargetSampleRate)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (IsOpen)
            return Task.CompletedTask;

        return Task.Run(() => OpenAndPrime(requestedTargetSampleRate));
    }

    private unsafe void OpenAndPrime(int requestedTargetSampleRate)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_decoderLock)
        {
            if (_disposed)
                throw new ObjectDisposedException(nameof(AudioPlaybackSource));
            if (_decoder != 0)
                return;

            var errBuf = stackalloc byte[512];
            nint handle;

            switch (MediaSource.Kind)
            {
                case PlaybackMediaSourceKind.File:
                    if (string.IsNullOrWhiteSpace(MediaSource.FilePath) || !File.Exists(MediaSource.FilePath))
                        throw new FileNotFoundException("Audio file not found.", MediaSource.FilePath);
                    handle = NativeAudioBindings.DecoderOpenUri(
                        MediaSource.FilePath,
                        requestedTargetSampleRate,
                        Channels,
                        errBuf,
                        512);
                    break;

                case PlaybackMediaSourceKind.Uri:
                    handle = NativeAudioBindings.DecoderOpenUri(
                        MediaSource.Uri!.AbsoluteUri,
                        requestedTargetSampleRate,
                        Channels,
                        errBuf,
                        512);
                    break;

                case PlaybackMediaSourceKind.Memory:
                    fixed (byte* ptr = MediaSource.Data!)
                    {
                        handle = NativeAudioBindings.DecoderOpenMemory(
                            ptr,
                            MediaSource.Data!.LongLength,
                            requestedTargetSampleRate,
                            Channels,
                            errBuf,
                            512);
                    }
                    break;

                default:
                    throw new NotSupportedException($"Unsupported media source kind: {MediaSource.Kind}.");
            }

            if (handle == 0)
            {
                var err = NativeAudioBindings.ReadUtf8Error(errBuf, 512);
                throw new AudioPlaybackException($"Failed to open audio source: {err}");
            }

            if (NativeAudioBindings.DecoderGetInfo(handle, out var info) == 0)
            {
                SourceSampleRate = info.SourceSampleRate > 0 ? info.SourceSampleRate : 48000;
                var resolvedOutRate = info.OutputSampleRate > 0 ? info.OutputSampleRate : SourceSampleRate;
                Volatile.Write(ref _outputSampleRate, resolvedOutRate);
                if (info.DurationSeconds > 0 && double.IsFinite(info.DurationSeconds))
                    Duration = TimeSpan.FromSeconds(info.DurationSeconds);
            }

            var outRate = Volatile.Read(ref _outputSampleRate);
            Volatile.Write(ref _ring, new FloatRingBuffer(Math.Max(outRate, 16384), Channels));

            _decoder = handle;
            _decodedEndOfStream = false;
            Volatile.Write(ref _eofSignaled, 0);
            PositionSeconds = 0d;

            // Prime initial frames so starting playback has zero startup latency.
            PrimeLocked(Math.Max(4096, (int)(outRate * PreRollSeconds)));

            _stopRequested = false;
            _decodeThread = new Thread(DecodeLoop)
            {
                IsBackground = true,
                Name = "HyPlayer.AudioDecode",
                Priority = ThreadPriority.AboveNormal
            };
            _decodeThread.Start();
        }
    }

    internal void ReconfigureOutputRate(int newOutputSampleRate)
    {
        if (_disposed || newOutputSampleRate <= 0 || newOutputSampleRate == OutputSampleRate)
            return;

        Volatile.Write(ref _seeking, 1);
        try
        {
            lock (_decoderLock)
            {
                if (_decoder == 0 || _disposed || newOutputSampleRate == _outputSampleRate)
                    return;

                if (NativeAudioBindings.DecoderSetOutputSampleRate(_decoder, newOutputSampleRate) != 0)
                    return;

                Volatile.Write(ref _outputSampleRate, newOutputSampleRate);
                Volatile.Write(ref _ring, new FloatRingBuffer(Math.Max(newOutputSampleRate, 16384), Channels));

                _timeStretcher?.Dispose();
                _timeStretcher = null;
                _speedResampler?.Reset();
                _stretchInputCarry = 0d;
                _appliedSpeedVersion = -1;

                var pos = PositionSeconds;
                NativeAudioBindings.DecoderSeek(_decoder, pos);
                _decodedEndOfStream = false;
                Volatile.Write(ref _eofSignaled, 0);

                PrimeLocked(Math.Max(4096, newOutputSampleRate / 6));
            }
        }
        finally
        {
            Volatile.Write(ref _seeking, 0);
            _decodeWake.Set();
        }
    }

    internal void SetVolumeImmediate(double newVolume)
    {
        var clamped = Math.Clamp(double.IsFinite(newVolume) ? newVolume : 1d, 0d, 1d);
        Volatile.Write(ref _outputVolume, clamped);
        Volatile.Write(ref _targetVolumeBits, BitConverter.DoubleToInt64Bits(clamped));
        // If paused, snap immediately so fade-in starts from exact target (e.g. 0);
        // if playing, apply a tiny 5ms anti-click ramp.
        var antiClickFrames = _isPlaying ? Math.Max(1, _outputSampleRate / 200) : 0;
        Volatile.Write(ref _targetRampFrames, antiClickFrames);
        Interlocked.Increment(ref _volumeVersion);
    }

    internal void SlideVolume(double newVolume, TimeSpan duration)
    {
        var clamped = Math.Clamp(double.IsFinite(newVolume) ? newVolume : 1d, 0d, 1d);
        Volatile.Write(ref _outputVolume, clamped);
        Volatile.Write(ref _targetVolumeBits, BitConverter.DoubleToInt64Bits(clamped));
        var frames = duration > TimeSpan.Zero
            ? (int)Math.Clamp(Math.Round(duration.TotalSeconds * _outputSampleRate), 0, _outputSampleRate * 60)
            : 0;
        Volatile.Write(ref _targetRampFrames, frames);
        Interlocked.Increment(ref _volumeVersion);
    }

    internal void SetSpeed(double speed, bool preservePitch)
    {
        var clamped = Math.Clamp(double.IsFinite(speed) ? speed : 1d, 0.5d, 2.0d);
        var currentSpeed = Speed;
        if (Math.Abs(clamped - currentSpeed) < 0.0005d && preservePitch == Volatile.Read(ref _preservePitch))
            return;

        Volatile.Write(ref _speedBits, BitConverter.DoubleToInt64Bits(clamped));
        Volatile.Write(ref _preservePitch, preservePitch);
        Interlocked.Increment(ref _speedVersion);

        // Re-align decoder to current position so speed change takes effect immediately
        // instead of waiting for the buffered audio at the previous speed to drain.
        if (IsOpen && !_disposed)
        {
            var currentPos = TimeSpan.FromSeconds(PositionSeconds);
            SeekInternal(currentPos, ignoreSeekFailure: true);
        }
        else
        {
            _decodeWake.Set();
        }
    }

    internal void Seek(TimeSpan target)
    {
        SeekInternal(target, ignoreSeekFailure: false);
    }

    private void SeekInternal(TimeSpan target, bool ignoreSeekFailure)
    {
        if (_disposed)
            return;

        var clamped = target < TimeSpan.Zero ? TimeSpan.Zero : target;
        if (Duration > TimeSpan.Zero && clamped > Duration)
            clamped = Duration;

        Volatile.Write(ref _seeking, 1);
        try
        {
            lock (_decoderLock)
            {
                if (_decoder == 0 || _disposed)
                    return;

                var ret = NativeAudioBindings.DecoderSeek(_decoder, clamped.TotalSeconds);
                if (ret != 0)
                {
                    if (!ignoreSeekFailure)
                        throw new AudioPlaybackException($"Seek to {clamped} failed (code {ret}).");
                    return;
                }

                _ring?.Clear();
                _speedResampler?.Reset();
                _timeStretcher?.Reset();
                _stretchInputCarry = 0d;
                _decodedEndOfStream = false;
                Volatile.Write(ref _eofSignaled, 0);
                PositionSeconds = clamped.TotalSeconds;

                var outRate = Volatile.Read(ref _outputSampleRate);
                PrimeLocked(Math.Max(4096, outRate / 6));
            }
        }
        finally
        {
            Volatile.Write(ref _seeking, 0);
            _decodeWake.Set();
        }
    }

    /// <summary>
    /// Called ONLY on the real-time audio output thread. Never acquires blocking locks or allocates.
    /// Returns true if this source just hit end-of-stream on this callback.
    /// </summary>
    internal bool MixInto(Span<float> destination, Span<float> scratch, out bool reachedEnd)
    {
        reachedEnd = false;
        if (!_isPlaying || _disposed || Volatile.Read(ref _seeking) != 0)
            return false;

        var ring = Volatile.Read(ref _ring);
        if (ring is null)
            return false;

        var requestedFrames = destination.Length / Channels;
        if (requestedFrames <= 0)
            return false;

        var readFrames = ring.Read(scratch.Slice(0, requestedFrames * Channels));
        if (readFrames > 0)
        {
            SyncVolumeRamp();

            var gain = _currentGain;
            var step = _rampStep;
            var rem = _rampRemaining;
            var endGain = _rampEndGain;

            for (var i = 0; i < readFrames; i++)
            {
                if (rem > 0)
                {
                    gain += step;
                    rem--;
                    if (rem == 0)
                        gain = endGain;
                }

                var g = (float)gain;
                var idx = i * Channels;
                destination[idx] += scratch[idx] * g;
                destination[idx + 1] += scratch[idx + 1] * g;
            }

            _currentGain = gain;
            _rampRemaining = rem;

            var activeSpeed = Speed;
            var outRate = Volatile.Read(ref _outputSampleRate);
            var newPos = PositionSeconds + (readFrames / (double)outRate) * activeSpeed;
            if (Duration > TimeSpan.Zero && newPos > Duration.TotalSeconds)
                newPos = Duration.TotalSeconds;
            PositionSeconds = newPos;

            if (ring.AvailableFrames < (ring.CapacityFrames * 3) / 4)
                _decodeWake.Set();
        }

        if (readFrames < requestedFrames && _decodedEndOfStream && ring.AvailableFrames == 0)
        {
            if (Interlocked.CompareExchange(ref _eofSignaled, 1, 0) == 0)
            {
                _isPlaying = false;
                reachedEnd = true;
            }
        }

        return readFrames > 0;
    }

    private void SyncVolumeRamp()
    {
        var ver = Volatile.Read(ref _volumeVersion);
        if (ver == _appliedVolumeVersion)
            return;

        _appliedVolumeVersion = ver;
        var target = BitConverter.Int64BitsToDouble(Volatile.Read(ref _targetVolumeBits));
        var frames = Volatile.Read(ref _targetRampFrames);
        if (frames <= 1)
        {
            _currentGain = target;
            _rampEndGain = target;
            _rampStep = 0d;
            _rampRemaining = 0;
        }
        else
        {
            _rampEndGain = target;
            _rampStep = (target - _currentGain) / frames;
            _rampRemaining = frames;
        }
    }

    private void PrimeLocked(int targetFrames)
    {
        var ring = _ring;
        if (ring is null)
            return;
        var pcm = new float[DecodeChunkFrames * Channels];
        var filled = 0;
        while (filled < targetFrames && !_decodedEndOfStream && !_stopRequested && _decoder != 0)
        {
            var chunk = DecodeNextProcessedChunkLocked(pcm, out var outBuffer, out var outFrames);
            if (!chunk)
                break;
            if (outFrames > 0)
            {
                var written = ring.Write(outBuffer.AsSpan(0, outFrames * Channels));
                filled += written;
                if (written < outFrames)
                    break;
            }
        }
    }

    private void DecodeLoop()
    {
        var rawBuf = new float[DecodeChunkFrames * Channels];
        float[]? leftover = null;
        var leftoverOffset = 0;
        var leftoverFrames = 0;

        try
        {
            while (!_stopRequested && !_disposed)
            {
                var ring = Volatile.Read(ref _ring);
                if (ring is null)
                {
                    _decodeWake.Wait(20);
                    _decodeWake.Reset();
                    continue;
                }

                // Flush any leftover frames from previous iteration before decoding more.
                if (leftoverFrames > 0 && leftover is not null)
                {
                    if (Volatile.Read(ref _seeking) != 0)
                    {
                        leftoverFrames = 0;
                        leftoverOffset = 0;
                        continue;
                    }

                    var written = ring.Write(leftover.AsSpan(leftoverOffset * Channels, leftoverFrames * Channels));
                    if (written > 0)
                    {
                        leftoverOffset += written;
                        leftoverFrames -= written;
                        continue;
                    }

                    _decodeWake.Wait(15);
                    _decodeWake.Reset();
                    continue;
                }

                if (_decodedEndOfStream || ring.FreeFrames < DecodeChunkFrames * 2)
                {
                    _decodeWake.Wait(20);
                    _decodeWake.Reset();
                    continue;
                }

                lock (_decoderLock)
                {
                    ring = _ring;
                    if (_stopRequested || _disposed || _decoder == 0 || _decodedEndOfStream || ring is null)
                        continue;

                    if (DecodeNextProcessedChunkLocked(rawBuf, out var produced, out var producedFrames))
                    {
                        if (producedFrames > 0)
                        {
                            var written = ring.Write(produced.AsSpan(0, producedFrames * Channels));
                            var remaining = producedFrames - written;
                            if (remaining > 0)
                            {
                                if (leftover is null || leftover.Length < remaining * Channels)
                                    leftover = new float[remaining * Channels];
                                produced.AsSpan(written * Channels, remaining * Channels).CopyTo(leftover);
                                leftoverOffset = 0;
                                leftoverFrames = remaining;
                            }
                        }
                    }
                }
            }
        }
        catch
        {
            // Mark EOF on fatal decode failure so playback doesn't stall indefinitely.
            _decodedEndOfStream = true;
        }
        finally
        {
            _timeStretcher?.Dispose();
            _timeStretcher = null;
            _speedResampler = null;
        }
    }

    private float[]? _dspInBuf;
    private float[]? _dspOutBuf;

    private unsafe bool DecodeNextProcessedChunkLocked(float[] rawBuf, out float[] produced, out int producedFrames)
    {
        produced = rawBuf;
        producedFrames = 0;

        SyncDecodeSpeedLocked();

        if (Math.Abs(_appliedSpeed - 1d) < 0.001d)
        {
            fixed (float* ptr = rawBuf)
            {
                var read = NativeAudioBindings.DecoderReadFrames(_decoder, ptr, DecodeChunkFrames);
                if (read <= 0)
                {
                    _decodedEndOfStream = true;
                    return false;
                }

                produced = rawBuf;
                producedFrames = read;
                return true;
            }
        }

        if (!_appliedPreservePitch)
        {
            // Pitch-changing playback speed via Chopin's band-limited sinc SpeedResampler.
            _speedResampler ??= new SpeedResampler(DecodeChunkFrames);
            var maxOut = _speedResampler.MaxOutputFrames(DecodeChunkFrames);
            if (_dspOutBuf is null || _dspOutBuf.Length < maxOut * Channels)
                _dspOutBuf = new float[maxOut * Channels];

            fixed (float* ptr = rawBuf)
            {
                var read = NativeAudioBindings.DecoderReadFrames(_decoder, ptr, DecodeChunkFrames);
                if (read <= 0)
                {
                    _decodedEndOfStream = true;
                    return false;
                }

                producedFrames = _speedResampler.Process(
                    rawBuf.AsSpan(0, read * Channels),
                    _dspOutBuf.AsSpan());
                produced = _dspOutBuf;
                return true;
            }
        }

        // Pitch-preserving playback speed via Chopin's Signalsmith TimeStretcher.
        _timeStretcher ??= new TimeStretcher(Channels, _outputSampleRate);
        const int targetOutFrames = DecodeChunkFrames;
        var exactIn = targetOutFrames * _appliedSpeed + _stretchInputCarry;
        var needInFrames = Math.Max(1, (int)Math.Floor(exactIn));
        _stretchInputCarry = exactIn - needInFrames;

        if (_dspInBuf is null || _dspInBuf.Length < needInFrames * Channels)
            _dspInBuf = new float[needInFrames * Channels];
        if (_dspOutBuf is null || _dspOutBuf.Length < targetOutFrames * Channels)
            _dspOutBuf = new float[targetOutFrames * Channels];

        int totalRead;
        fixed (float* ptr = _dspInBuf)
        {
            totalRead = NativeAudioBindings.DecoderReadFrames(_decoder, ptr, needInFrames);
        }

        if (totalRead <= 0)
        {
            _decodedEndOfStream = true;
            return false;
        }

        var actualOutFrames = totalRead == needInFrames
            ? targetOutFrames
            : Math.Max(1, (int)Math.Round(totalRead / _appliedSpeed));
        if (_dspOutBuf.Length < actualOutFrames * Channels)
            _dspOutBuf = new float[actualOutFrames * Channels];

        _timeStretcher.Process(
            _dspInBuf.AsSpan(0, totalRead * Channels),
            _dspOutBuf.AsSpan(0, actualOutFrames * Channels));

        produced = _dspOutBuf;
        producedFrames = actualOutFrames;
        return true;
    }

    private void SyncDecodeSpeedLocked()
    {
        var ver = Volatile.Read(ref _speedVersion);
        if (ver == _appliedSpeedVersion)
            return;

        _appliedSpeedVersion = ver;
        _appliedSpeed = Speed;
        _appliedPreservePitch = Volatile.Read(ref _preservePitch);
        _stretchInputCarry = 0d;

        if (!_appliedPreservePitch && Math.Abs(_appliedSpeed - 1d) >= 0.001d)
        {
            _speedResampler ??= new SpeedResampler(DecodeChunkFrames);
            // SpeedResampler uses step = 1 / param, so 1 / playbackSpeed gives playbackSpeed rate.
            _speedResampler.SetSpeed(1d / _appliedSpeed);
            _speedResampler.Reset();
        }
        else if (_appliedPreservePitch && Math.Abs(_appliedSpeed - 1d) >= 0.001d)
        {
            _timeStretcher ??= new TimeStretcher(Channels, _outputSampleRate);
            _timeStretcher.Reset();
        }
    }

    internal void ReleaseResources()
    {
        _isPlaying = false;
        _stopRequested = true;
        _decodeWake.Set();

        var thread = Interlocked.Exchange(ref _decodeThread, null);
        if (thread is not null && thread.IsAlive && !ReferenceEquals(thread, Thread.CurrentThread))
        {
            thread.Join(TimeSpan.FromSeconds(2));
        }

        lock (_decoderLock)
        {
            if (_decoder != 0)
            {
                NativeAudioBindings.DecoderClose(_decoder);
                _decoder = 0;
            }
            _ring?.Clear();
            PlaybackStatus = PlaybackStatus.Closed;
            Duration = TimeSpan.Zero;
        }
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        ReleaseResources();
        _decodeWake.Dispose();
    }
}
