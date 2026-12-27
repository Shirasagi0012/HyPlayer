#nullable enable
using System.Collections.Generic;

namespace HyPlayer.Features.Playback.Models;

public sealed record GpuAdapter(int Index, string Name, ulong DedicatedMemory);

public static class GpuAdapters
{
    public static IReadOnlyList<GpuAdapter> Enumerate()
    {
        // DirectML DXGI GPU enumeration is Windows-only and deferred.
        return [];
    }
}
