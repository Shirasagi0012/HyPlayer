using HyPlayer.Services.Abstractions;

namespace HyPlayer.Services.Platforms;

/// <summary>
/// Explicit unsupported-platform implementation used until a native integration exists.
/// </summary>
public sealed class UnsupportedDisplayKeepAwakeService : IDisplayKeepAwakeService
{
    public bool IsSupported => false;

    public bool IsActive => false;

    public bool TrySetActive(bool active) => false;
}
