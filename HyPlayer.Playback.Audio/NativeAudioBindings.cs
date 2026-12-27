using System;
using System.Runtime.InteropServices;

namespace HyPlayer.Playback.Audio;

[StructLayout(LayoutKind.Sequential)]
internal struct NativeDecoderInfo
{
    public double DurationSeconds;
    public int SourceSampleRate;
    public int SourceChannels;
    public int OutputSampleRate;
    public int OutputChannels;
}

internal static unsafe partial class NativeAudioBindings
{
    private const string LibraryName = "hyplayer_audio";

    [LibraryImport(LibraryName, EntryPoint = "hy_out_create", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint OutputCreate(
        int sampleRate,
        int channels,
        string? deviceId,
        delegate* unmanaged[Cdecl]<nint, float*, uint, void> callback,
        nint userData,
        byte* errBuf,
        int errLen);

    [LibraryImport(LibraryName, EntryPoint = "hy_out_start")]
    internal static partial int OutputStart(nint output);

    [LibraryImport(LibraryName, EntryPoint = "hy_out_stop")]
    internal static partial int OutputStop(nint output);

    [LibraryImport(LibraryName, EntryPoint = "hy_out_get_sample_rate")]
    internal static partial int OutputGetSampleRate(nint output);

    [LibraryImport(LibraryName, EntryPoint = "hy_out_get_channels")]
    internal static partial int OutputGetChannels(nint output);

    [LibraryImport(LibraryName, EntryPoint = "hy_out_destroy")]
    internal static partial void OutputDestroy(nint output);

    [LibraryImport(LibraryName, EntryPoint = "hy_dec_open_uri", StringMarshalling = StringMarshalling.Utf8)]
    internal static partial nint DecoderOpenUri(
        string uri,
        int targetSampleRate,
        int targetChannels,
        byte* errBuf,
        int errLen);

    [LibraryImport(LibraryName, EntryPoint = "hy_dec_open_memory")]
    internal static partial nint DecoderOpenMemory(
        byte* data,
        long size,
        int targetSampleRate,
        int targetChannels,
        byte* errBuf,
        int errLen);

    [LibraryImport(LibraryName, EntryPoint = "hy_dec_get_info")]
    internal static partial int DecoderGetInfo(nint decoder, out NativeDecoderInfo info);

    [LibraryImport(LibraryName, EntryPoint = "hy_dec_set_output_sample_rate")]
    internal static partial int DecoderSetOutputSampleRate(nint decoder, int newSampleRate);

    [LibraryImport(LibraryName, EntryPoint = "hy_dec_read_frames")]
    internal static partial int DecoderReadFrames(nint decoder, float* outPcm, int maxFrames);

    [LibraryImport(LibraryName, EntryPoint = "hy_dec_seek")]
    internal static partial int DecoderSeek(nint decoder, double seconds);

    [LibraryImport(LibraryName, EntryPoint = "hy_dec_close")]
    internal static partial void DecoderClose(nint decoder);

    internal static string ReadUtf8Error(byte* errBuf, int errLen)
    {
        if (errBuf == null || errLen <= 0)
            return "Unknown native audio error.";
        var len = 0;
        while (len < errLen && errBuf[len] != 0)
            len++;
        return len == 0
            ? "Unknown native audio error."
            : System.Text.Encoding.UTF8.GetString(errBuf, len);
    }
}
