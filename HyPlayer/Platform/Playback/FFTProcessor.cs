#nullable enable
using System;
using System.Diagnostics;
using System.Numerics;
using System.Threading;
using HyPlayer.Playback.Abstractions.Interfaces;

namespace HyPlayer.Platform.Playback;

public sealed class FFTProcessor
{
    public const int FftSize = 1024;
    public int CurrentFftSize;
    public const int DisplayBandCount = 80;
    public const int SpectrumBinCount = FftSize / 2;
    public const float SmoothingFactor = 0.85f;
    public const int DisplayUpperFrequency = 16000;
    public const int MaxBlocksPerFeed = 16;

    private readonly Complex[] _fftBuffer = new Complex[FftSize];
    private readonly float[] _sampleBuffer = new float[FftSize];
    private readonly float[] _linearMagnitudes = new float[SpectrumBinCount];
    private readonly float[] _fftMagnitudes = new float[SpectrumBinCount];
    public readonly float[] DisplayData = new float[DisplayBandCount];
    private readonly float[] _previousDisplayData = new float[DisplayBandCount];

    private readonly Lock _bufferLock = new();
    private readonly Lock _processLock = new();
    private readonly float[] _playerPcmScratch = new float[FftSize];
    private long _lastPlayerFeedTimestamp;
    private int _sampleRate = 48000;
    private long _version;
    private volatile IAudioSpectrumSource? _externalSource;

    public int ProcessBlocks(ReadOnlySpan<float> samples, int blockSamples, int sampleRate)
    {
        if (blockSamples <= 0) blockSamples = samples.Length;
        if (blockSamples <= 0) return 0;
        var blocks = (samples.Length + blockSamples - 1) / blockSamples;
        var first = Math.Max(0, blocks - MaxBlocksPerFeed);
        var processed = 0;
        for (var block = first; block < blocks; block++)
        {
            var start = block * blockSamples;
            if (ProcessFFT(samples.Slice(start, Math.Min(blockSamples, samples.Length - start)), sampleRate))
                processed++;
        }
        return processed;
    }

    public bool TryUpdateFromPlayer(IPlayer player, int minIntervalMs = 8)
    {
        if (player is IAudioSpectrumSource external)
        {
            _externalSource = external;
            return player.EnableFFTProcessing;
        }

        _externalSource = null;
        if (!player.EnableFFTProcessing)
            return false;

        var now = Stopwatch.GetTimestamp();
        var minTicks = minIntervalMs * TimeSpan.TicksPerMillisecond;
        lock (_processLock)
        {
            if (_lastPlayerFeedTimestamp != 0 &&
                Stopwatch.GetElapsedTime(_lastPlayerFeedTimestamp, now).Ticks < minTicks)
            {
                return false;
            }

            if (!player.TryReadPrimaryPcm(_playerPcmScratch, out var sampleRate))
                return false;

            _lastPlayerFeedTimestamp = now;
            return ProcessFFTCore(_playerPcmScratch, sampleRate);
        }
    }

    public bool ProcessFFT(ReadOnlySpan<float> samples, int sampleRate = 48000)
    {
        lock (_processLock)
        {
            return ProcessFFTCore(samples, sampleRate);
        }
    }

    private bool ProcessFFTCore(ReadOnlySpan<float> samples, int sampleRate)
    {
        var safeProcessingLimit = Math.Min(FftSize, samples.Length);
        CurrentFftSize = safeProcessingLimit;
        if (CurrentFftSize < 128) return false;

        samples.Slice(0, safeProcessingLimit).CopyTo(_sampleBuffer);

        for (var i = 0; i < CurrentFftSize; i++)
        {
            var sample = _sampleBuffer[i];
            if (!float.IsFinite(sample)) sample = 0f;

            var window = 0.5f * (1f - MathF.Cos(2f * MathF.PI * i / (CurrentFftSize - 1)));
            _fftBuffer[i] = new Complex(sample * window, 0d);
        }

        for (var i = CurrentFftSize; i < FftSize; i++)
            _fftBuffer[i] = Complex.Zero;

        InPlaceFFT.Transform(_fftBuffer);

        lock (_bufferLock)
        {
            _sampleRate = Math.Max(1, sampleRate);
            for (var i = 0; i < SpectrumBinCount; i++)
            {
                var magnitude = (float)_fftBuffer[i].Magnitude;
                _fftMagnitudes[i] = magnitude / CurrentFftSize;

                var db = 20f * MathF.Log10(magnitude + 1e-9f) + 20f;
                _linearMagnitudes[i] = float.IsFinite(db) ? MathF.Max(0f, db) : 0f;
            }

            ProcessBandsLogarithmically();
            _version++;
        }

        return true;
    }

    public void Reset()
    {
        lock (_processLock)
        {
            _lastPlayerFeedTimestamp = 0;
            lock (_bufferLock)
            {
                Array.Clear(_fftMagnitudes);
                Array.Clear(_linearMagnitudes);
                Array.Clear(DisplayData);
                Array.Clear(_previousDisplayData);
                _version = 0;
            }
        }
    }

    public bool TryCopyFftMagnitudes(float[] destination, out int sampleRate, out long version)
    {
        if (_externalSource is { } external)
            return external.TryCopyFftMagnitudes(destination, out sampleRate, out version);

        ArgumentNullException.ThrowIfNull(destination);
        if (destination.Length < SpectrumBinCount)
            throw new ArgumentException($"FFT output needs at least {SpectrumBinCount} elements.", nameof(destination));

        lock (_bufferLock)
        {
            sampleRate = _sampleRate;
            version = _version;
            if (_version == 0) return false;
            Array.Copy(_fftMagnitudes, destination, SpectrumBinCount);
            return true;
        }
    }

    public bool TryCopyDisplayData(float[] destination)
    {
        if (_externalSource is { } external)
            return external.TryCopyDisplayData(destination);

        ArgumentNullException.ThrowIfNull(destination);
        if (destination.Length < DisplayBandCount)
            throw new ArgumentException($"Spectrum output needs at least {DisplayBandCount} elements.", nameof(destination));

        lock (_bufferLock)
        {
            if (_version == 0) return false;
            Array.Copy(DisplayData, destination, DisplayBandCount);
            return true;
        }
    }

    private void ProcessBandsLogarithmically()
    {
        var binLimit = Math.Clamp((int)((long)DisplayUpperFrequency * FftSize / _sampleRate), DisplayBandCount + 1, SpectrumBinCount);
        var logBase = Math.Pow(binLimit, 1.0 / DisplayBandCount);
        var fftIndex = 1;

        for (var i = 0; i < DisplayBandCount; i++)
        {
            var nextFftIndex = (int)Math.Pow(logBase, i + 1);
            nextFftIndex = Math.Clamp(nextFftIndex, fftIndex + 1, binLimit);

            var maxMagnitudeInBand = 0f;
            for (var j = fftIndex; j < nextFftIndex; j++)
            {
                if (_linearMagnitudes[j] > maxMagnitudeInBand)
                    maxMagnitudeInBand = _linearMagnitudes[j];
            }
            fftIndex = nextFftIndex;

            DisplayData[i] = _previousDisplayData[i] * SmoothingFactor +
                             maxMagnitudeInBand * (1.0f - SmoothingFactor);
            _previousDisplayData[i] = DisplayData[i];
        }
    }
}

public static class InPlaceFFT
{
    public static void Transform(Complex[] data)
    {
        var n = data.Length;
        var j = 0;
        for (var i = 0; i < n - 1; i++)
        {
            if (i < j)
                (data[i], data[j]) = (data[j], data[i]);
            var m = n / 2;
            while (m >= 1 && j >= m) { j -= m; m /= 2; }
            j += m;
        }

        for (var m = 2; m <= n; m <<= 1)
        {
            var wM = Complex.FromPolarCoordinates(1, -2.0 * Math.PI / m);
            for (var k = 0; k < n; k += m)
            {
                var w = Complex.One;
                for (var x = 0; x < m / 2; x++)
                {
                    var t = w * data[k + x + m / 2];
                    var u = data[k + x];
                    data[k + x] = u + t;
                    data[k + x + m / 2] = u - t;
                    w *= wM;
                }
            }
        }
    }
}
