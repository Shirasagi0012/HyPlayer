namespace HyPlayer.UWP.Chopin.Abstractions.Models;

/// <summary>
/// Platform-neutral settings used to initialize an audio playback engine.
/// </summary>
public sealed class AudioPlayerSettings : Interfaces.IAudioSettings
{
    public string DefaultDeviceId { get; set; } = string.Empty;

    public double OutputVolume { get; set; } = 1d;

    public bool AutoFallback { get; set; }
}
