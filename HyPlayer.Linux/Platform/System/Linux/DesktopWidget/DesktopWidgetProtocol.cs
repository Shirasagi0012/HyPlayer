#if HYPLAYER_LINUX
#nullable enable
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace HyPlayer.Platform.SystemServices.Linux.DesktopWidget;

internal static class DesktopWidgetProtocol
{
    public const uint Magic = 0x57594831u; // "1HYW"
    public const uint Version = 3u;

    public const uint MessageBufferAllocated = 1u;
    public const uint MessageFrameReady = 2u;
    public const uint MessageInvalidate = 3u;

    public const uint RequestFlagBoundless = 1u << 0;
    public const uint RequestFlagShowLyrics = 1u << 1;
    public const uint RequestFlagShowTranslation = 1u << 2;
    public const uint RequestFlagShowTransliteration = 1u << 3;

    public const uint FrameFlagBrightTheme = 1u << 0;
    public const uint FrameFlagPlaying = 1u << 1;
    public const uint FrameFlagNeedsMoreFrames = 1u << 2;

    public const int MaxDimension = 4096;

    public static string GetSocketPath()
    {
        var runtimeDir = Environment.GetEnvironmentVariable("XDG_RUNTIME_DIR");
        if (!string.IsNullOrWhiteSpace(runtimeDir) && Directory.Exists(runtimeDir))
            return Path.Combine(runtimeDir, "hyplayer-widget.sock");

        return $"/tmp/hyplayer-widget-{LinuxMemfdInterop.GetEffectiveUid()}.sock";
    }
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct WidgetFrameRequestPacket
{
    public uint Magic;
    public uint Version;
    public uint PixelWidth;
    public uint PixelHeight;
    public float Dpi;
    public float LyricOffsetX;
    public float LyricWidth;
    public uint Flags;
    public float LyricFontSize;
    public float TranslationFontSize;
    public float TransliterationFontSize;
    public float LyricFontScale;

    public readonly bool IsValid =>
        Magic == DesktopWidgetProtocol.Magic &&
        Version == DesktopWidgetProtocol.Version;

    public readonly bool BoundlessMode => (Flags & DesktopWidgetProtocol.RequestFlagBoundless) != 0;
    public readonly bool ShowLyrics => (Flags & DesktopWidgetProtocol.RequestFlagShowLyrics) != 0;
    public readonly bool ShowTranslation => (Flags & DesktopWidgetProtocol.RequestFlagShowTranslation) != 0;
    public readonly bool ShowTransliteration => (Flags & DesktopWidgetProtocol.RequestFlagShowTransliteration) != 0;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct WidgetBufferPacket
{
    public uint Magic;
    public uint Type;
    public uint PixelWidth;
    public uint PixelHeight;
    public uint Stride;
    public uint Generation;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct WidgetFrameReadyPacket
{
    public uint Magic;
    public uint Type;
    public uint Generation;
    public uint Flags;
    public uint Reserved1;
    public uint Reserved2;
}

[StructLayout(LayoutKind.Sequential, Pack = 1)]
internal struct WidgetInvalidatePacket
{
    public uint Magic;
    public uint Type;
    public uint Reserved1;
    public uint Reserved2;
    public uint Reserved3;
    public uint Reserved4;
}
#endif
