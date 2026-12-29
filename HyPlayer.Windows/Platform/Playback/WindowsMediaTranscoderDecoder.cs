#nullable enable
using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Platform.SystemServices;
using Windows.Media.MediaProperties;
using Windows.Media.Transcoding;
using Windows.Storage.Streams;

namespace HyPlayer.WinDesktop.Playback;

/// <summary>
/// Windows Media Foundation (<see cref="MediaTranscoder" />) offline audio decoder for AutoMix analysis,
/// eliminating the dependency on external ffmpeg/ffprobe binaries on Windows.
/// </summary>
public sealed class WindowsMediaTranscoderDecoder : IPlatformAudioDecoder
{
    private static readonly TimeSpan StopMargin = TimeSpan.FromSeconds(0.5);

    public bool IsSupported => true;

    public async Task<uint> GetNativeSampleRateAsync(Stream source, CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var (ras, owns) = await ToRandomAccessStreamAsync(source, ct).ConfigureAwait(false);
        try
        {
            return await GetNativeSampleRateCoreAsync(ras, ct).ConfigureAwait(false);
        }
        finally
        {
            if (owns) ras.Dispose();
        }
    }

    public async Task<(float[] Samples, int Channels, int SampleRate)?> DecodeAsync(
        Stream source,
        uint sampleRate,
        uint channels,
        TimeSpan start,
        TimeSpan length,
        CancellationToken ct = default)
    {
        ct.ThrowIfCancellationRequested();
        var (ras, owns) = await ToRandomAccessStreamAsync(source, ct).ConfigureAwait(false);
        try
        {
            var nativeRate = await GetNativeSampleRateCoreAsync(ras, ct).ConfigureAwait(false);
            if (sampleRate == 0) sampleRate = nativeRate;

            using var output = new InMemoryRandomAccessStream();
            if (sampleRate == nativeRate)
            {
                await TranscodeAsync(ras, output, nativeRate, channels, start, length, ct).ConfigureAwait(false);
            }
            else
            {
                using var nativePcm = new InMemoryRandomAccessStream();
                await TranscodeAsync(ras, nativePcm, nativeRate, channels, start, length, ct).ConfigureAwait(false);
                nativePcm.Seek(0);
                await TranscodeAsync(nativePcm, output, sampleRate, channels, TimeSpan.Zero, TimeSpan.Zero, ct)
                    .ConfigureAwait(false);
            }

            output.Seek(0);
            var header = new byte[(int)Math.Min(output.Size, 65536)];
            await ReadExactAsync(output, header, header.Length, ct).ConfigureAwait(false);
            var (decodedChannels, rate, dataOffset, dataSize) = ParseWavHeader(header, output.Size);
            var count = dataSize / 4;
            if (length > TimeSpan.Zero)
                count = Math.Min(count, (long)(length.TotalSeconds * rate) * decodedChannels);

            var samples = new float[count];
            output.Seek((ulong)dataOffset);
            var totalBytes = samples.Length * sizeof(float);
            var chunk = new byte[1 << 20];
            var filled = 0;
            while (filled < totalBytes)
            {
                var read = await ReadExactAsync(output, chunk, Math.Min(chunk.Length, totalBytes - filled), ct)
                    .ConfigureAwait(false);
                if (read == 0) break;
                chunk.AsSpan(0, read).CopyTo(MemoryMarshal.AsBytes(samples.AsSpan())[filled..]);
                filled += read;
            }

            return (samples, decodedChannels, rate);
        }
        finally
        {
            if (owns) ras.Dispose();
        }
    }

    private static async Task<(IRandomAccessStream Stream, bool Owns)> ToRandomAccessStreamAsync(
        Stream source,
        CancellationToken ct)
    {
        if (source is FileStream fs && !string.IsNullOrEmpty(fs.Name) && File.Exists(fs.Name))
        {
            var file = await Windows.Storage.StorageFile.GetFileFromPathAsync(fs.Name).AsTask(ct).ConfigureAwait(false);
            var opened = await file.OpenReadAsync().AsTask(ct).ConfigureAwait(false);
            return (opened, true);
        }

        if (source.CanSeek)
            source.Position = 0;

        var mem = new InMemoryRandomAccessStream();
        try
        {
            using var ms = new MemoryStream();
            await source.CopyToAsync(ms, ct).ConfigureAwait(false);
            await mem.WriteAsync(ms.ToArray().AsBuffer()).AsTask(ct).ConfigureAwait(false);
            await mem.FlushAsync().AsTask(ct).ConfigureAwait(false);
            mem.Seek(0);
            return (mem, true);
        }
        catch
        {
            mem.Dispose();
            throw;
        }
    }

    private static async Task<uint> GetNativeSampleRateCoreAsync(IRandomAccessStream source, CancellationToken ct)
    {
        using var clone = source.CloneStream();
        var profile = await MediaEncodingProfile.CreateFromStreamAsync(clone).AsTask(ct).ConfigureAwait(false);
        return profile.Audio?.SampleRate ?? 44100;
    }

    private static async Task TranscodeAsync(
        IRandomAccessStream source,
        IRandomAccessStream output,
        uint sampleRate,
        uint channels,
        TimeSpan start,
        TimeSpan length,
        CancellationToken ct)
    {
        var transcoder = new MediaTranscoder
        {
            TrimStartTime = start,
            HardwareAccelerationEnabled = false
        };
        if (length > TimeSpan.Zero)
            transcoder.TrimStopTime = start + length + StopMargin;

        var profile = MediaEncodingProfile.CreateWav(AudioEncodingQuality.High);
        profile.Audio = AudioEncodingProperties.CreatePcm(sampleRate, channels, 32);
        profile.Audio.Subtype = MediaEncodingSubtypes.Float;
        profile.Video = null;

        using var input = source.CloneStream();
        var prepared = await transcoder.PrepareStreamTranscodeAsync(input, output, profile).AsTask(ct)
            .ConfigureAwait(false);
        if (!prepared.CanTranscode)
            throw new InvalidOperationException("Cannot decode audio: " + prepared.FailureReason);
        await prepared.TranscodeAsync().AsTask(ct).ConfigureAwait(false);
    }

    private static async Task<int> ReadExactAsync(
        IRandomAccessStream stream,
        byte[] destination,
        int count,
        CancellationToken ct)
    {
        var result = await stream.ReadAsync(destination.AsBuffer(0, count), (uint)count, InputStreamOptions.None)
            .AsTask(ct).ConfigureAwait(false);
        var read = (int)result.Length;
        if (read > 0) result.CopyTo(0, destination, 0, read);
        return read;
    }

    private static (int Channels, int Rate, long DataOffset, long DataSize) ParseWavHeader(byte[] bytes, ulong totalSize)
    {
        int pos = 12, channels = 0, rate = 0, bits = 0;
        while (pos + 8 <= bytes.Length)
        {
            var id = System.Text.Encoding.ASCII.GetString(bytes, pos, 4);
            var size = BitConverter.ToInt32(bytes, pos + 4);
            if (id == "fmt ")
            {
                channels = BitConverter.ToUInt16(bytes, pos + 10);
                rate = BitConverter.ToInt32(bytes, pos + 12);
                bits = BitConverter.ToUInt16(bytes, pos + 22);
            }
            else if (id == "data")
            {
                if (bits != 32) throw new InvalidOperationException("Unexpected decoded sample format");
                var remaining = (long)totalSize - pos - 8;
                var available = size <= 0 || size > remaining ? remaining : size;
                return (channels, rate, pos + 8, available);
            }

            pos += 8 + Math.Max(0, size) + (size & 1);
        }

        throw new InvalidOperationException("Decoded audio has no data chunk");
    }
}
