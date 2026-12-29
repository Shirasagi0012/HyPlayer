#nullable enable
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace HyPlayer.Platform.SystemServices;

/// <summary>
/// Optional platform-specific battery / energy-saver monitor (e.g. Windows.System.Power.PowerManager).
/// </summary>
public interface IPowerMonitorService
{
    bool IsSupported { get; }
    bool IsPowerSaving { get; }
    string PowerSavingReason { get; }
    event Action? PowerStateChanged;
    void Start();
    void Stop();
}

/// <summary>
/// Optional platform-specific desktop/toast lyric overlay service (e.g. Windows ToastLyricService).
/// </summary>
public interface IDesktopLyricService
{
    bool IsSupported { get; }
    bool IsEnabled { get; }
    void Toggle();
}

/// <summary>
/// Optional platform-specific Microsoft Store update query provider.
/// </summary>
public interface IStoreUpdateProvider
{
    bool IsSupported { get; }
    Task<(bool IsMandatory, Version? Version, string? UpdateLog, DateTime? UpdateTime, string DownloadLink)> CheckForUpdateAsync(
        CancellationToken ct = default);
}

/// <summary>
/// Optional platform-specific PCM audio decoder for AutoMix offline track analysis
/// (e.g. Windows MediaTranscoder instead of spawning external ffmpeg/ffprobe processes).
/// </summary>
public interface IPlatformAudioDecoder
{
    bool IsSupported { get; }
    Task<uint> GetNativeSampleRateAsync(Stream source, CancellationToken ct = default);
    Task<(float[] Samples, int Channels, int SampleRate)?> DecodeAsync(
        Stream source,
        uint sampleRate,
        uint channels,
        TimeSpan start,
        TimeSpan length,
        CancellationToken ct = default);
}

public sealed class UnsupportedPowerMonitorService : IPowerMonitorService
{
    public bool IsSupported => false;
    public bool IsPowerSaving => false;
    public string PowerSavingReason => "设备正在使用节能模式";
    public event Action? PowerStateChanged { add { } remove { } }
    public void Start() { }
    public void Stop() { }
}

public sealed class UnsupportedDesktopLyricService : IDesktopLyricService
{
    public bool IsSupported => false;
    public bool IsEnabled => false;
    public void Toggle() { }
}

public sealed class UnsupportedStoreUpdateProvider : IStoreUpdateProvider
{
    public bool IsSupported => false;

    public Task<(bool IsMandatory, Version? Version, string? UpdateLog, DateTime? UpdateTime, string DownloadLink)> CheckForUpdateAsync(
        CancellationToken ct = default) =>
        Task.FromResult<(bool, Version?, string?, DateTime?, string)>((
            false,
            null,
            "当前平台不支持通过 Microsoft Store 检查更新，请切换为 GitHub 或 Release 更新源。",
            null,
            "https://github.com/HyPlayer/HyPlayer/releases"));
}

public sealed class UnsupportedPlatformAudioDecoder : IPlatformAudioDecoder
{
    public bool IsSupported => false;

    public Task<uint> GetNativeSampleRateAsync(Stream source, CancellationToken ct = default) =>
        Task.FromResult(0u);

    public Task<(float[] Samples, int Channels, int SampleRate)?> DecodeAsync(
        Stream source,
        uint sampleRate,
        uint channels,
        TimeSpan start,
        TimeSpan length,
        CancellationToken ct = default) =>
        Task.FromResult<(float[] Samples, int Channels, int SampleRate)?>(null);
}
