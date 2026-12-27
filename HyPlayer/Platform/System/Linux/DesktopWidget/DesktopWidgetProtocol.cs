#if HYPLAYER_LINUX
#nullable enable
using System;
using System.IO;
using System.Runtime.InteropServices;

namespace HyPlayer.Platform.SystemServices.Linux.DesktopWidget;

internal static class DesktopWidgetProtocol
{
    public const uint Magic = 0x57594831u; // "1HYW"
    public const uint Version = 1u;

    public const uint MessageBufferAllocated = 1u;
    public const uint MessageFrameReady = 2u;

    public const uint ConfigFlagVisible = 1u << 0;
    public const uint ConfigFlagBoundless = 1u << 1;
    public const uint ConfigFlagShowLyrics = 1u << 2;

    public const uint FrameFlagBrightTheme = 1u << 0;
    public const uint FrameFlagPlaying = 1u << 1;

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
internal struct WidgetConfigPacket
{
    public uint Magic;
    public uint Version;
    public uint PixelWidth;
    public uint PixelHeight;
    public float Dpi;
    public float LyricOffsetX;
    public float LyricWidth;
    public uint Flags;

    public readonly bool IsValid => Magic == DesktopWidgetProtocol.Magic && Version == DesktopWidgetProtocol.Version;
    public readonly bool IsVisible => (Flags & DesktopWidgetProtocol.ConfigFlagVisible) != 0;
    public readonly bool BoundlessMode => (Flags & DesktopWidgetProtocol.ConfigFlagBoundless) != 0;
    public readonly bool ShowLyrics => (Flags & DesktopWidgetProtocol.ConfigFlagShowLyrics) != 0;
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
    public uint SlotIndex;
    public uint Flags;
    public uint Reserved;
}
#endif
