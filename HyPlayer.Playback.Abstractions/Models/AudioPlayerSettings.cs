using HyPlayer.Playback.Abstractions.Interfaces;

namespace HyPlayer.Playback.Abstractions.Models;

/// <summary>
/// Platform-neutral settings used to initialize or reconfigure an audio playback engine.
/// </summary>
public sealed class AudioPlayerSettings : IAudioSettings
{
    public string DefaultDeviceId { get; set; } = string.Empty;
    public double OutputVolume { get; set; } = 1d;
    public bool AutoFallback { get; set; }
    public bool EnableFFTProcessing { get; set; }
    public bool ExclusiveMode { get; set; }
    public bool FollowSourceRate { get; set; }
    public bool BitPerfect { get; set; }
}
