using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Playback.Abstractions.Models;

namespace HyPlayer.Playback.Abstractions.Interfaces;

/// <summary>
/// Implemented by audio engines that compute spectrum/FFT buffers internally (e.g. Chopin AudioGraphPlayer).
/// </summary>
public interface IAudioSpectrumSource
{
    bool TryCopyFftMagnitudes(float[] destination, out int sampleRate, out long version);
    bool TryCopyDisplayData(float[] destination);
}

/// <summary>
/// Implemented by audio engines supporting WASAPI Exclusive, source-rate matching, and bit-perfect output.
/// </summary>
public interface IExclusiveAudioPlayer
{
    event Action? OutputChanged;
    event Action<string>? DeviceLost;

    bool ExclusiveRequested { get; }
    bool BitPerfectRequested { get; }
    bool IsExclusiveActive { get; }
    bool IsBitPerfectActive { get; }
    bool IsNativePlayback { get; }
    uint SampleRate { get; }
    uint SourceSampleRate { get; }
    int ExclusiveBitDepth { get; }
    bool ExclusiveFloat { get; }
    int? ExclusiveFailure { get; }

    void SetOutputSuspended(bool suspended);
}

/// <summary>
/// Enumerates operating-system audio render endpoints.
/// </summary>
public interface IAudioDeviceProvider
{
    bool IsSupported { get; }
    Task<IReadOnlyList<AudioRenderDeviceInfo>> GetRenderDevicesAsync(CancellationToken ct = default);
    Task<string?> GetDeviceDisplayNameAsync(string deviceId, CancellationToken ct = default);
}

/// <summary>
/// Verifies native Dolby Digital Plus (E-AC-3) decoding capability on the current platform.
/// </summary>
public interface IDolbyDecodeTester
{
    bool IsSupported { get; }
    Task<string> TestDecodeAsync(string deviceId, CancellationToken ct = default);
}

public sealed class UnsupportedAudioDeviceProvider : IAudioDeviceProvider
{
    public bool IsSupported => false;

    public Task<IReadOnlyList<AudioRenderDeviceInfo>> GetRenderDevicesAsync(CancellationToken ct = default) =>
        Task.FromResult<IReadOnlyList<AudioRenderDeviceInfo>>([]);

    public Task<string?> GetDeviceDisplayNameAsync(string deviceId, CancellationToken ct = default) =>
        Task.FromResult<string?>(null);
}

public sealed class UnsupportedDolbyDecodeTester : IDolbyDecodeTester
{
    public bool IsSupported => false;

    public Task<string> TestDecodeAsync(string deviceId, CancellationToken ct = default) =>
        Task.FromResult("当前平台不支持原生杜比全景声解码测试。");
}
