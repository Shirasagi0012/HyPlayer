#nullable enable
using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Playback.Abstractions.Interfaces;
using HyPlayer.Playback.Abstractions.Models;
using Windows.Media.Audio;
using ChopinAudioGraphAudioSetting = HyPlayer.UWP.Chopin.Abstractions.Models.AudioGraphAudioSetting;
using ChopinAudioGraphPlayer = HyPlayer.UWP.Chopin.Abstractions.Models.AudioGraphPlayer;
using ChopinFadeCurve = HyPlayer.UWP.Chopin.Abstractions.Models.FadeCurve;
using ChopinIPlaybackSource = HyPlayer.UWP.Chopin.Abstractions.Interfaces.IPlaybackSource;
using ChopinPlaybackOptions = HyPlayer.UWP.Chopin.Abstractions.Models.PlaybackOptions;
using ChopinPlaybackStatus = HyPlayer.UWP.Chopin.Abstractions.Models.PlaybackStatus;

namespace HyPlayer.WinDesktop.Playback;

/// <summary>
/// Adapts upstream <see cref="ChopinAudioGraphPlayer" /> to the platform-neutral
/// <see cref="IPlayer" />, <see cref="IExclusiveAudioPlayer" />, and <see cref="IAudioSpectrumSource" />
/// contracts while keeping HyPlayer.UWP.Chopin C# sources untouched.
/// </summary>
public sealed class ChopinAudioPlayer : IPlayer, IExclusiveAudioPlayer, IAudioSpectrumSource
{
    private readonly ChopinAudioGraphPlayer _inner;
    private readonly ConcurrentDictionary<ChopinIPlaybackSource, ChopinPlaybackSource> _sources = new();
    private bool _disposed;

    public ChopinAudioPlayer(ChopinAudioGraphPlayer inner)
    {
        _inner = inner ?? throw new ArgumentNullException(nameof(inner));
        _inner.AutoUpdateSmtcTimeline = false;

        _inner.OnPositionChanged += HandlePositionChanged;
        _inner.OnTrackReachesEnd += HandleTrackReachesEnd;
        _inner.OnPlaybackSourceStatusChanged += HandlePlaybackSourceStatusChanged;
        _inner.OnGlobalPlaybackStatusChanged += HandleGlobalPlaybackStatusChanged;
        _inner.OnPrimaryPlaybackSourceChanged += HandlePrimaryPlaybackSourceChanged;
        _inner.OnPlaybackSourceFailed += HandlePlaybackSourceFailed;
        _inner.OutputChanged += HandleOutputChanged;
        _inner.OnDeviceLost += HandleDeviceLost;
    }

    public ChopinAudioGraphPlayer Inner => _inner;

    public event Action<TimeSpan>? OnPositionChanged;
    public event Action<IPlaybackSource>? OnTrackReachesEnd;
    public event Action<IPlaybackSource, PlaybackStatus>? OnPlaybackSourceStatusChanged;
    public event Action<PlaybackStatus>? OnGlobalPlaybackStatusChanged;
    public event Action<IPlaybackSource?>? OnPrimaryPlaybackSourceChanged;
    public event Action<IPlaybackSource, Exception>? OnPlaybackSourceFailed;
    public event Action? OutputChanged;
    public event Action<string>? DeviceLost;

    public bool IsInitialized => _inner.PlayerCreated;
    public bool IsMuted { get => _inner.IsMuted; set => _inner.IsMuted = value; }
    public double Volume => _inner.Volume;
    public int ConnectedPlaybackSourceCount => _inner.ConnectedPlaybackSourceCount;
    public PlaybackStatus GlobalPlaybackStatus => ChopinPlaybackSource.MapStatus(_inner.GlobalPlaybackStatus);
    public IPlaybackSource? PrimaryPlaybackSource => Wrap(_inner.PrimaryPlaybackSource);
    public TimeSpan PrimaryDuration => _inner.PrimaryDuration;
    public bool EnableFFTProcessing { get => _inner.EnableFFTProcessing; set => _inner.EnableFFTProcessing = value; }
    public bool SupportsDolbyNativePlayback => true;

    public bool ExclusiveRequested => _inner.ExclusiveRequested;
    public bool BitPerfectRequested => _inner.BitPerfectRequested;
    public bool IsExclusiveActive => _inner.IsExclusiveActive;
    public bool IsBitPerfectActive => _inner.IsBitPerfectActive;
    public bool IsNativePlayback => _inner.IsNativePlayback;
    public uint SampleRate => _inner.SampleRate;
    public uint SourceSampleRate => _inner.SourceSampleRate;
    public int ExclusiveBitDepth => _inner.ExclusiveBitDepth;
    public bool ExclusiveFloat => _inner.ExclusiveFloat;
    public int? ExclusiveFailure => _inner.ExclusiveFailure;

    public void SetOutputSuspended(bool suspended) => _inner.SetOutputSuspended(suspended);

    public Task InitializePlayer(IAudioSettings settings) =>
        _inner.InitializePlayer(ToChopinSettings(settings));

    public IPlaybackSource CreatePlaybackSource(PlaybackMediaSource mediaSource) =>
        new ChopinPlaybackSource(mediaSource);

    public async Task ConnectPlaybackSourceAsync(
        IPlaybackSource playbackSource,
        PlaybackOptions? options,
        CancellationToken cancellationToken = default)
    {
        var wrapper = RequireWrapper(playbackSource);
        var innerSource = await wrapper.EnsureInnerAsync(cancellationToken).ConfigureAwait(false);
        _sources[innerSource] = wrapper;
        try
        {
            await _inner.ConnectPlaybackSourceAsync(innerSource, ToChopinOptions(options), cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            _sources.TryRemove(innerSource, out _);
            throw;
        }
    }

    public void DisconnectPlaybackSource(IPlaybackSource playbackSource)
    {
        if (playbackSource is not ChopinPlaybackSource wrapper || wrapper.Inner is not { } innerSource)
            return;

        try
        {
            _inner.DisconnectPlaybackSource(innerSource);
        }
        finally
        {
            _sources.TryRemove(innerSource, out _);
        }
    }

    public void RemoveAllPlaybackSource()
    {
        _inner.RemoveAllPlaybackSource();
        _sources.Clear();
    }

    public void PlayAll() => _inner.PlayAll();
    public void PlayAll(TimeSpan fadeIn) => _inner.PlayAll(fadeIn);
    public void PauseAll() => _inner.PauseAll();
    public Task PauseAllAsync(TimeSpan fadeOut) => _inner.PauseAllAsync(fadeOut);

    public void SeekPlaybackSource(TimeSpan target, IPlaybackSource playbackSource) =>
        _inner.SeekPlaybackSource(target, RequireInner(playbackSource));

    public void PausePlaybackSource(IPlaybackSource playbackSource) =>
        _inner.PausePlaybackSource(RequireInner(playbackSource));

    public void PlayPlaybackSource(IPlaybackSource playbackSource) =>
        _inner.PlayPlaybackSource(RequireInner(playbackSource));

    public void SetPlaybackSourceSpeed(double speed, IPlaybackSource playbackSource, bool preservePitch = true) =>
        _inner.SetUserPlaybackSpeed(speed, RequireInner(playbackSource), preservePitch);

    public double GetPlaybackSourceSpeed(IPlaybackSource playbackSource) =>
        _inner.GetPlaybackSourceSpeed(RequireInner(playbackSource));

    public void SetOutputVolume(double volume) => _inner.SetOutputVolume(volume);

    public void SetPlaybackSourceOutputVolume(double volume, IPlaybackSource playbackSource) =>
        _inner.SetPlaybackSourceOutputVolume(volume, RequireInner(playbackSource));

    public void SetPlaybackSourceAudioGain(double audioGain, IPlaybackSource playbackSource) =>
        _inner.SetPlaybackSourceAudioGain(audioGain, RequireInner(playbackSource));

    public Task<bool> RampPlaybackSourceVolumeAsync(
        IPlaybackSource playbackSource,
        double target,
        TimeSpan duration,
        FadeCurve curve = FadeCurve.EqualPower) =>
        _inner.RampPlaybackSourceVolumeAsync(
            RequireInner(playbackSource),
            target,
            duration,
            curve == FadeCurve.Linear ? ChopinFadeCurve.Linear : ChopinFadeCurve.EqualPower);

    public double GetPlaybackSourceOutputVolume(IPlaybackSource playbackSource) =>
        _inner.GetPlaybackSourceOutputVolume(RequireInner(playbackSource));

    public void SetPrimaryPlaybackSource(IPlaybackSource playbackSource) =>
        _inner.SetPrimaryPlaybackSource(RequireInner(playbackSource));

    public bool TryGetPrimaryClock(out object? clock, out TimeSpan position, out double speed) =>
        _inner.TryGetPrimaryClock(out clock, out position, out speed);

    public bool TryReadPrimaryPcm(float[] monoSamples, out int sampleRate)
    {
        sampleRate = (int)_inner.SampleRate;
        return false;
    }

    public bool TryCopyFftMagnitudes(float[] destination, out int sampleRate, out long version) =>
        _inner.FFTProcessor.TryCopyFftMagnitudes(destination, out sampleRate, out version);

    public bool TryCopyDisplayData(float[] destination) =>
        _inner.FFTProcessor.TryCopyDisplayData(destination);

    public Task ChangePlayerServiceImplementation(IAudioSettings settings) =>
        _inner.ChangePlayerServiceImplementation(ToChopinSettings(settings));

    internal ChopinPlaybackSource? Wrap(ChopinIPlaybackSource? innerSource) =>
        innerSource is not null && _sources.TryGetValue(innerSource, out var wrapper) ? wrapper : null;

    internal static ChopinPlaybackSource RequireWrapper(IPlaybackSource playbackSource) =>
        playbackSource as ChopinPlaybackSource
        ?? throw new ArgumentException("PlaybackSource was not created by ChopinAudioPlayer.", nameof(playbackSource));

    internal static ChopinIPlaybackSource RequireInner(IPlaybackSource playbackSource) =>
        RequireWrapper(playbackSource).Inner
        ?? throw new InvalidOperationException("ChopinPlaybackSource has not been prepared.");

    private static ChopinAudioGraphAudioSetting ToChopinSettings(IAudioSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings is AudioPlayerSettings full)
        {
            return new ChopinAudioGraphAudioSetting
            {
                DefaultDeviceId = full.DefaultDeviceId ?? string.Empty,
                OutputVolume = full.OutputVolume,
                AutoFallback = full.AutoFallback,
                EnableFFTProcessing = full.EnableFFTProcessing,
                ExclusiveMode = full.ExclusiveMode,
                FollowSourceRate = full.FollowSourceRate,
                BitPerfect = full.BitPerfect
            };
        }

        return new ChopinAudioGraphAudioSetting
        {
            DefaultDeviceId = settings.DefaultDeviceId ?? string.Empty,
            OutputVolume = settings.OutputVolume,
            AutoFallback = settings.AutoFallback,
            EnableFFTProcessing = settings.EnableFFTProcessing
        };
    }

    private static ChopinPlaybackOptions ToChopinOptions(PlaybackOptions? options)
    {
        if (options is null)
            return new ChopinPlaybackOptions();

        return new ChopinPlaybackOptions
        {
            AutoPlay = options.AutoPlay,
            SetAsPrimarySource = options.SetAsPrimarySource,
            Volume = options.Volume,
            AudioGain = options.AudioGain,
            Speed = options.Speed,
            PreservePitch = options.PreservePitch
        };
    }

    private void HandlePositionChanged(TimeSpan position) => OnPositionChanged?.Invoke(position);

    private void HandleTrackReachesEnd(ChopinIPlaybackSource source)
    {
        if (Wrap(source) is { } wrapper)
            OnTrackReachesEnd?.Invoke(wrapper);
    }

    private void HandlePlaybackSourceStatusChanged(ChopinIPlaybackSource source, ChopinPlaybackStatus status)
    {
        if (Wrap(source) is { } wrapper)
            OnPlaybackSourceStatusChanged?.Invoke(wrapper, ChopinPlaybackSource.MapStatus(status));
    }

    private void HandleGlobalPlaybackStatusChanged(ChopinPlaybackStatus status) =>
        OnGlobalPlaybackStatusChanged?.Invoke(ChopinPlaybackSource.MapStatus(status));

    private void HandlePrimaryPlaybackSourceChanged(ChopinIPlaybackSource source) =>
        OnPrimaryPlaybackSourceChanged?.Invoke(Wrap(source));

    private void HandlePlaybackSourceFailed(ChopinIPlaybackSource source, Exception error)
    {
        if (Wrap(source) is { } wrapper)
            OnPlaybackSourceFailed?.Invoke(wrapper, error);
    }

    private void HandleOutputChanged() => OutputChanged?.Invoke();

    private void HandleDeviceLost(AudioGraphUnrecoverableError error) => DeviceLost?.Invoke(error.ToString());

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;

        _inner.OnPositionChanged -= HandlePositionChanged;
        _inner.OnTrackReachesEnd -= HandleTrackReachesEnd;
        _inner.OnPlaybackSourceStatusChanged -= HandlePlaybackSourceStatusChanged;
        _inner.OnGlobalPlaybackStatusChanged -= HandleGlobalPlaybackStatusChanged;
        _inner.OnPrimaryPlaybackSourceChanged -= HandlePrimaryPlaybackSourceChanged;
        _inner.OnPlaybackSourceFailed -= HandlePlaybackSourceFailed;
        _inner.OutputChanged -= HandleOutputChanged;
        _inner.OnDeviceLost -= HandleDeviceLost;

        _sources.Clear();
        _inner.Dispose();
    }
}
