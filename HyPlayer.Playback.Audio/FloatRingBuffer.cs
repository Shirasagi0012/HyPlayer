using System;
using System.Threading;

namespace HyPlayer.Playback.Audio;

/// <summary>
/// Lock-free single-producer / single-consumer ring buffer for interleaved PCM frames.
/// </summary>
internal sealed class FloatRingBuffer
{
    private readonly float[] _buffer;
    private readonly int _capacityFrames;
    private readonly int _channels;
    private long _writeFrames;
    private long _readFrames;

    public FloatRingBuffer(int capacityFrames, int channels)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(capacityFrames);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(channels);
        _capacityFrames = capacityFrames;
        _channels = channels;
        _buffer = new float[capacityFrames * channels];
    }

    public int CapacityFrames => _capacityFrames;

    public int AvailableFrames
    {
        get
        {
            var write = Volatile.Read(ref _writeFrames);
            var read = Volatile.Read(ref _readFrames);
            return (int)Math.Clamp(write - read, 0, _capacityFrames);
        }
    }

    public int FreeFrames => _capacityFrames - AvailableFrames;

    public void Clear()
    {
        Volatile.Write(ref _readFrames, 0);
        Volatile.Write(ref _writeFrames, 0);
    }

    public int Write(ReadOnlySpan<float> interleavedFrames)
    {
        var frames = interleavedFrames.Length / _channels;
        if (frames <= 0)
            return 0;

        var write = Volatile.Read(ref _writeFrames);
        var read = Volatile.Read(ref _readFrames);
        var free = (int)(_capacityFrames - (write - read));
        if (free <= 0)
            return 0;

        var toWrite = Math.Min(frames, free);
        var writeIndex = (int)(write % _capacityFrames);
        var first = Math.Min(toWrite, _capacityFrames - writeIndex);

        interleavedFrames.Slice(0, first * _channels)
            .CopyTo(_buffer.AsSpan(writeIndex * _channels, first * _channels));

        var second = toWrite - first;
        if (second > 0)
        {
            interleavedFrames.Slice(first * _channels, second * _channels)
                .CopyTo(_buffer.AsSpan(0, second * _channels));
        }

        Volatile.Write(ref _writeFrames, write + toWrite);
        return toWrite;
    }

    public int Read(Span<float> destinationFrames)
    {
        var frames = destinationFrames.Length / _channels;
        if (frames <= 0)
            return 0;

        var write = Volatile.Read(ref _writeFrames);
        var read = Volatile.Read(ref _readFrames);
        var available = (int)(write - read);
        if (available <= 0)
            return 0;

        var toRead = Math.Min(frames, available);
        var readIndex = (int)(read % _capacityFrames);
        var first = Math.Min(toRead, _capacityFrames - readIndex);

        _buffer.AsSpan(readIndex * _channels, first * _channels)
            .CopyTo(destinationFrames.Slice(0, first * _channels));

        var second = toRead - first;
        if (second > 0)
        {
            _buffer.AsSpan(0, second * _channels)
                .CopyTo(destinationFrames.Slice(first * _channels, second * _channels));
        }

        Volatile.Write(ref _readFrames, read + toRead);
        return toRead;
    }
}
