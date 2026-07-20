namespace HyPlayer.Services.Abstractions;

/// <summary>
/// Controls the optional operating-system request that prevents display sleep.
/// </summary>
public interface IDisplayKeepAwakeService
{
    bool IsSupported { get; }

    bool IsActive { get; }

    /// <summary>
    /// Changes the request state. Returns false when the platform cannot provide it.
    /// </summary>
    bool TrySetActive(bool active);
}
