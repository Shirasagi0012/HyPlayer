#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Platform.SystemServices;

namespace HyPlayer.Features.Playback.Analysis;

public sealed class PcmBuffer
{
    public required float[] Samples { get; set; }
    public required int Channels { get; init; }
    public required int SampleRate { get; init; }
    public TimeSpan Start { get; init; }
    public int Frames => Samples.Length / Channels;
    public double Seconds => Frames / (double)SampleRate;
}

public static class AudioDecoder
{
    private const uint DefaultSampleRate = 44100;

    public static async Task<uint> GetNativeSampleRateAsync(Stream source, CancellationToken ct = default)
    {
        if (Ioc.Default.GetService<IPlatformAudioDecoder>() is { IsSupported: true } platformDecoder)
        {
            var nativeRate = await platformDecoder.GetNativeSampleRateAsync(source, ct).ConfigureAwait(false);
            if (nativeRate > 0) return nativeRate;
        }

        if (source is FileStream fs && !string.IsNullOrEmpty(fs.Name) && File.Exists(fs.Name))
        {
            var rate = await ProbeSampleRateFromFileAsync(fs.Name, ct).ConfigureAwait(false);
            if (rate > 0) return rate;
        }

        return DefaultSampleRate;
    }

    public static async Task<PcmBuffer> DecodeAsync(
        Stream source,
        uint sampleRate,
        uint channels,
        TimeSpan start,
        TimeSpan length,
        CancellationToken ct)
    {
        if (channels == 0) channels = 1;
        if (Ioc.Default.GetService<IPlatformAudioDecoder>() is { IsSupported: true } platformDecoder)
        {
            var decoded = await platformDecoder.DecodeAsync(source, sampleRate, channels, start, length, ct)
                .ConfigureAwait(false);
            if (decoded is { } result)
            {
                return new PcmBuffer
                {
                    Samples = result.Samples,
                    Channels = result.Channels,
                    SampleRate = result.SampleRate,
                    Start = start
                };
            }
        }

        if (sampleRate == 0)
            sampleRate = await GetNativeSampleRateAsync(source, ct).ConfigureAwait(false);

        string? inputFile = null;
        string? tempFile = null;
        try
        {
            if (source is FileStream fs && !string.IsNullOrEmpty(fs.Name) && File.Exists(fs.Name))
            {
                inputFile = fs.Name;
            }
            else
            {
                // Materialize non-file streams (e.g., decrypted NCM MemoryStream) to a temporary file
                // so ffmpeg can seek accurately with -ss without pipe stalls.
                tempFile = Path.Combine(Path.GetTempPath(), $"hyplayer_decode_{Guid.NewGuid():N}.bin");
                if (source.CanSeek) source.Position = 0;
                await using (var tmp = File.Create(tempFile))
                    await source.CopyToAsync(tmp, ct).ConfigureAwait(false);
                inputFile = tempFile;
            }

            var samples = await DecodeFileWithFfmpegAsync(inputFile, sampleRate, channels, start, length, ct)
                .ConfigureAwait(false);

            if (length > TimeSpan.Zero)
            {
                var maxSamples = (int)Math.Min(samples.Length, (long)(length.TotalSeconds * sampleRate) * channels);
                if (maxSamples < samples.Length)
                    Array.Resize(ref samples, maxSamples);
            }

            return new PcmBuffer
            {
                Samples = samples,
                Channels = (int)channels,
                SampleRate = (int)sampleRate,
                Start = start
            };
        }
        finally
        {
            if (tempFile is not null)
            {
                try { File.Delete(tempFile); }
                catch { }
            }
        }
    }

    private static async Task<uint> ProbeSampleRateFromFileAsync(string path, CancellationToken ct)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "ffprobe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            psi.ArgumentList.Add("-v");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-select_streams");
            psi.ArgumentList.Add("a:0");
            psi.ArgumentList.Add("-show_entries");
            psi.ArgumentList.Add("stream=sample_rate");
            psi.ArgumentList.Add("-of");
            psi.ArgumentList.Add("default=noprint_wrappers=1:nokey=1");
            psi.ArgumentList.Add(path);

            using var process = Process.Start(psi);
            if (process is null) return 0;

            var output = await process.StandardOutput.ReadToEndAsync(ct).ConfigureAwait(false);
            await process.WaitForExitAsync(ct).ConfigureAwait(false);
            if (process.ExitCode == 0 && uint.TryParse(output.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var rate) && rate > 0)
                return rate;
        }
        catch
        {
        }

        return 0;
    }

    private static async Task<float[]> DecodeFileWithFfmpegAsync(
        string inputFile,
        uint sampleRate,
        uint channels,
        TimeSpan start,
        TimeSpan length,
        CancellationToken ct)
    {
        var psi = new ProcessStartInfo
        {
            FileName = "ffmpeg",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-nostdin");
        if (start > TimeSpan.Zero)
        {
            psi.ArgumentList.Add("-ss");
            psi.ArgumentList.Add(start.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture));
        }

        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(inputFile);

        if (length > TimeSpan.Zero)
        {
            psi.ArgumentList.Add("-t");
            psi.ArgumentList.Add((length.TotalSeconds + 0.5).ToString("0.###", CultureInfo.InvariantCulture));
        }

        psi.ArgumentList.Add("-vn");
        psi.ArgumentList.Add("-ac");
        psi.ArgumentList.Add(channels.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-ar");
        psi.ArgumentList.Add(sampleRate.ToString(CultureInfo.InvariantCulture));
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("f32le");
        psi.ArgumentList.Add("pipe:1");

        using var process = Process.Start(psi)
            ?? throw new InvalidOperationException("Failed to start ffmpeg for audio decoding.");

        using var cancelReg = ct.Register(() =>
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch
            {
            }
        });

        var stderrTask = process.StandardError.ReadToEndAsync(CancellationToken.None);
        using var ms = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(ms, 65536, ct).ConfigureAwait(false);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);

        if (process.ExitCode != 0 && ms.Length == 0)
            throw new InvalidOperationException($"ffmpeg decode failed (exit {process.ExitCode}): {stderr.Trim()}");

        var byteCount = (int)(ms.Length - (ms.Length % sizeof(float)));
        if (byteCount <= 0)
            return [];

        var floatCount = byteCount / sizeof(float);
        var samples = new float[floatCount];
        ms.GetBuffer().AsSpan(0, byteCount).CopyTo(MemoryMarshal.AsBytes(samples.AsSpan()));
        return samples;
    }
}
