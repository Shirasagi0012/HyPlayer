namespace HyPlayer.Playback.Abstractions.Models;

public sealed class PlaybackOptions
{
    public bool AutoPlay { get; set; } = true;
    public bool SetAsPrimarySource { get; set; }
    public double Volume { get; set; } = 1d;
    public double AudioGain { get; set; } = 1d;
    public double Speed { get; set; } = 1d;
    public bool PreservePitch { get; set; } = true;
}
