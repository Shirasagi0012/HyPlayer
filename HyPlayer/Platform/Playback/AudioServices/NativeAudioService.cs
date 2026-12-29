using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Domain.Settings;
using HyPlayer.Platform.Playback.MediaSources;
using HyPlayer.Playback.Abstractions.Interfaces;
using HyPlayer.Playback.Abstractions.Models;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.PlayCore.Abstraction.Interfaces.AudioServices;
using HyPlayer.PlayCore.Abstraction.Models.AudioServiceComponents;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using static HyPlayer.PlayCore.Abstraction.Interfaces.AudioServices.IPlaybackSpeedChangeable;

namespace HyPlayer.Platform.Playback.AudioServices;

/// <summary>
/// Unified PlayCore AudioService backed by any <see cref="IPlayer" /> implementation
/// (e.g. Chopin AudioGraphPlayer on Windows, MiniaudioPlayer on Linux/Android).
/// </summary>
public sealed class NativeAudioService :
    AudioServiceBase,
    IPlaybackAudioController,
    IPlayAudioTicketService,
    IPauseAudioTicketService,
    IStopAudioTicketService,
    IAudioTicketSeekableService,
    IOutgoingVolumeChangeable,
    IAudioTicketVolumeChangeable,
    IPlaybackRateChangeableService,
    IPreparedAudioTicketService,
    IAudioTicketListProvidable
{
    private readonly SemaphoreSlim _initializeLock = new(1, 1);
    private readonly IPlayer _player;
    private readonly PlaybackSettings _setting;
    private readonly List<NativeAudioTicket> _tickets = [];
    private readonly object _ticketSyncRoot = new();
    private bool _audioGainEnabled;
    private double _lastPrimaryGain = 1d;
    private NativeAudioTicket? _lastPreparedTicket;
    private long _pendingFadeInTicks;

    public NativeAudioService(IPlayer player, PlaybackSettings setting)
    {
        _player = player;
        _setting = setting;
        _audioGainEnabled = setting.EnableAudioGain;
    }

    public override string Id => "hyplayer.audio";

    public double PlaybackSpeed { get; set; } = 1d;

    public override string Name => "HyPlayer AudioService";

    public Task<List<AudioTicketBase>> GetAudioTicketListAsync(CancellationToken ctk = default)
    {
        return GetCreatedAudioTicketsAsync(ctk);
    }

    public Task SeekAudioTicketAsync(AudioTicketBase audioTicket, double position, CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        if (audioTicket is NativeAudioTicket nativeTicket)
            _player.SeekPlaybackSource(TimeSpan.FromMilliseconds(position), nativeTicket.PlaybackSource);

        return Task.CompletedTask;
    }

    public Task ChangeVolumeAsync(AudioTicketBase ticket, double volume, CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        if (ticket is NativeAudioTicket nativeTicket)
        {
            _player.SetPlaybackSourceOutputVolume(volume, nativeTicket.PlaybackSource);
            nativeTicket.Volume = volume;
        }

        return Task.CompletedTask;
    }

    public Task ChangeOutgoingVolumeAsync(double volume, CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        _player.SetOutputVolume(volume);
        return Task.CompletedTask;
    }

    public void SetAudioGainEnabled(bool enabled)
    {
        lock (_ticketSyncRoot)
        {
            _audioGainEnabled = enabled;
            if (!enabled) _lastPrimaryGain = 1d;

            var primary = _tickets.Find(t => ReferenceEquals(t.PlaybackSource, _player.PrimaryPlaybackSource));
            if (primary is not null)
                _lastPrimaryGain = ResolveAudioGain(primary.MusicResource);

            foreach (var ticket in _tickets)
            {
                try
                {
                    RefreshAudioGain(ticket);
                }
                catch (ArgumentException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
            }
        }
    }

    private double ResolveAudioGain(MusicResourceBase resource) =>
        AudioGainCalculator.Calculate(resource as IAudioGainMetadata, _audioGainEnabled, _lastPrimaryGain);

    private void RefreshAudioGain(NativeAudioTicket ticket)
    {
        var gain = ResolveAudioGain(ticket.MusicResource);
        if (gain == ticket.AudioGain) return;
        _player.SetPlaybackSourceAudioGain(gain, ticket.PlaybackSource);
        ticket.AudioGain = gain;
    }

    private void RememberPrimaryGain(NativeAudioTicket ticket)
    {
        lock (_ticketSyncRoot)
        {
            if (ReferenceEquals(_player.PrimaryPlaybackSource, ticket.PlaybackSource))
                _lastPrimaryGain = ticket.AudioGain;
        }
    }

    public Task PauseAudioTicketAsync(AudioTicketBase ticket, CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        if (ticket is NativeAudioTicket nativeTicket)
        {
            // Stop the master graph/output before touching its primary input (required for WASAPI exclusive mode).
            if (ReferenceEquals(_player.PrimaryPlaybackSource, nativeTicket.PlaybackSource))
                _player.PauseAll();
            _player.PausePlaybackSource(nativeTicket.PlaybackSource);
            nativeTicket.Status = AudioTicketStatus.Paused;
        }

        return Task.CompletedTask;
    }

    public Task PlayAudioTicketAsync(AudioTicketBase ticket, CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        if (ticket is NativeAudioTicket nativeTicket)
        {
            _player.PlayPlaybackSource(nativeTicket.PlaybackSource);
            _player.PlayAll(TimeSpan.FromTicks(Interlocked.Exchange(ref _pendingFadeInTicks, 0)));
            nativeTicket.Status = AudioTicketStatus.Playing;
            RememberPrimaryGain(nativeTicket);
        }

        return Task.CompletedTask;
    }

    public Task ChangePlaybackSpeedAsync(AudioTicketBase ticket, double playbackSpeed, CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        if (ticket is NativeAudioTicket nativeTicket)
            ApplyPlaybackSpeed(nativeTicket.PlaybackSource, playbackSpeed);

        return Task.CompletedTask;
    }

    public void ApplyPlaybackSpeed(IPlaybackSource source, double playbackSpeed)
    {
        _player.SetPlaybackSourceSpeed(playbackSpeed, source, !_setting.SpeedChangesPitch);
    }

    public void ApplyPlaybackSpeedToAll(double playbackSpeed)
    {
        List<IPlaybackSource> sources;
        lock (_ticketSyncRoot)
        {
            sources = new List<IPlaybackSource>(_tickets.Count + 1);
            foreach (var ticket in _tickets)
                sources.Add(ticket.PlaybackSource);
        }

        if (_player.PrimaryPlaybackSource is { } primary && !sources.Contains(primary))
            sources.Add(primary);

        foreach (var source in sources)
        {
            try
            {
                ApplyPlaybackSpeed(source, playbackSpeed);
            }
            catch (ArgumentException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public async Task<AudioTicketBase> GetPreparedAudioTicketAsync(
        MusicResourceBase musicResource,
        CancellationToken ctk = default)
    {
        // Native playback (e.g. Dolby Atmos) must wait until the outgoing graph releases the endpoint.
        if (musicResource is NeteaseMediaResource { Level: "dolby" } or LocalFileMediaResource { IsDolbyAtmos: true })
            throw new DirectPlaybackRequiredException();

        var ticket = await CreateAudioTicketAsync(musicResource, false, ctk: ctk).ConfigureAwait(false);
        if (!ctk.IsCancellationRequested)
            Volatile.Write(ref _lastPreparedTicket, ticket);
        return ticket;
    }

    public IPlaybackSource? TakeLastPreparedSource()
    {
        return Interlocked.Exchange(ref _lastPreparedTicket, null)?.PlaybackSource;
    }

    public void FadeInNextPlay(TimeSpan duration)
    {
        Interlocked.Exchange(ref _pendingFadeInTicks, Math.Max(0, duration.Ticks));
    }

    public Task<bool> RampVolumeAsync(IPlaybackSource source, double volume, TimeSpan duration)
    {
        try
        {
            var ramp = _player.RampPlaybackSourceVolumeAsync(source, volume, duration);
            lock (_ticketSyncRoot)
            {
                foreach (var ticket in _tickets)
                    if (ReferenceEquals(ticket.PlaybackSource, source))
                        ticket.Volume = volume;
            }

            return ramp;
        }
        catch (ArgumentException)
        {
            return Task.FromResult(false);
        }
        catch (ObjectDisposedException)
        {
            return Task.FromResult(false);
        }
    }

    public double GetVolume(IPlaybackSource source)
    {
        try
        {
            return _player.GetPlaybackSourceOutputVolume(source);
        }
        catch (ArgumentException)
        {
            return 1d;
        }
        catch (ObjectDisposedException)
        {
            return 1d;
        }
    }

    public Task SetPrimaryAudioTicketAsync(AudioTicketBase ticket, CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        if (ticket is not NativeAudioTicket nativeTicket)
            throw new ArgumentException("Ticket does not belong to NativeAudioService.", nameof(ticket));

        _player.SetPrimaryPlaybackSource(nativeTicket.PlaybackSource);
        RememberPrimaryGain(nativeTicket);
        return Task.CompletedTask;
    }

    public Task StopTicketAsync(AudioTicketBase ticket, CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        if (ticket is NativeAudioTicket nativeTicket)
        {
            if (_player is IExclusiveAudioPlayer { ExclusiveRequested: true }
                && _player.ConnectedPlaybackSourceCount == 1
                && ReferenceEquals(_player.PrimaryPlaybackSource, nativeTicket.PlaybackSource))
            {
                _player.PauseAll();
            }

            _player.PausePlaybackSource(nativeTicket.PlaybackSource);
            nativeTicket.Status = AudioTicketStatus.Stopped;
        }

        return Task.CompletedTask;
    }

    public override async Task<AudioTicketBase> GetAudioTicketAsync(MusicResourceBase musicResource,
        CancellationToken ctk = default)
    {
        return await CreateAudioTicketAsync(musicResource, true, ctk: ctk);
    }

    public async Task<NativeAudioTicket> CreateAudioTicketAsync(
        MusicResourceBase musicResource,
        bool setAsPrimarySource,
        double? initialVolume = null,
        CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        await EnsurePlayerInitializedAsync(ctk).ConfigureAwait(false);
        try
        {
            return await ConnectTicketAsync(musicResource, setAsPrimarySource, initialVolume, ctk);
        }
        catch (Exception ex) when (ex is not OperationCanceledException and not DirectPlaybackRequiredException &&
                                   musicResource is IPlaybackSourceResource { ResolveFallbackAsync: { } fallback })
        {
            ctk.ThrowIfCancellationRequested();
            var alternative = await fallback(ctk).ConfigureAwait(false);
            if (alternative is null) throw;
            return await ConnectTicketAsync(alternative, setAsPrimarySource, initialVolume, ctk);
        }
    }

    private async Task<NativeAudioTicket> ConnectTicketAsync(
        MusicResourceBase musicResource, bool setAsPrimarySource, double? initialVolume, CancellationToken ctk)
    {
        ctk.ThrowIfCancellationRequested();
        if (musicResource is not IPlaybackSourceResource && musicResource.Uri is null)
            throw new ArgumentException("Music resource must have a Uri.", nameof(musicResource));

        IPlaybackSource? source = null;
        try
        {
            var targetVolume = initialVolume ?? 1d;
            PlaybackMediaSource? mediaSource;
            if (musicResource is IPlaybackSourceResource customResource)
            {
                mediaSource = await customResource.CreateMediaSourceAsync(ctk).ConfigureAwait(false);
                if (mediaSource is null)
                    throw new ArgumentException("Music resource did not create a playback source.",
                        nameof(musicResource));

                targetVolume = initialVolume ?? customResource.SuggestedVolume ?? 1d;
            }
            else
            {
                mediaSource = PlaybackMediaSource.FromUri(musicResource.Uri!);
            }

            if ((musicResource is NeteaseMediaResource { Level: "dolby" } or LocalFileMediaResource { IsDolbyAtmos: true })
                && _player.SupportsDolbyNativePlayback)
            {
                mediaSource.UseNativeMediaPlayer = true;
            }

            ctk.ThrowIfCancellationRequested();
            if (!setAsPrimarySource && mediaSource.UseNativeMediaPlayer)
                throw new DirectPlaybackRequiredException();

            source = _player.CreatePlaybackSource(mediaSource);

            double audioGain;
            lock (_ticketSyncRoot)
                audioGain = ResolveAudioGain(musicResource);

            await _player.ConnectPlaybackSourceAsync(source, new PlaybackOptions
            {
                AutoPlay = false,
                SetAsPrimarySource = setAsPrimarySource,
                Volume = targetVolume,
                AudioGain = audioGain,
                Speed = PlaybackSpeed,
                PreservePitch = !_setting.SpeedChangesPitch
            }, ctk).ConfigureAwait(false);

            var ticket = new NativeAudioTicket
            {
                Status = AudioTicketStatus.Paused,
                AudioServiceId = Id,
                MusicResource = musicResource,
                PlaybackSource = source,
                Volume = targetVolume,
                AudioGain = audioGain
            };

            lock (_ticketSyncRoot)
            {
                RefreshAudioGain(ticket);
                _tickets.Add(ticket);
            }

            return ticket;
        }
        catch
        {
            if (source is not null)
            {
                try
                {
                    _player.DisconnectPlaybackSource(source);
                }
                catch
                {
                }

                source.Dispose();
            }

            throw;
        }
    }

    public override Task DisposeAudioTicketAsync(AudioTicketBase audioTicket, CancellationToken ctk = default)
    {
        if (audioTicket is not NativeAudioTicket ticket || !ticket.TryBeginDispose())
            return Task.CompletedTask;

        try
        {
            try
            {
                _player.PausePlaybackSource(ticket.PlaybackSource);
            }
            catch
            {
            }

            ticket.Status = AudioTicketStatus.Stopped;
            _player.DisconnectPlaybackSource(ticket.PlaybackSource);
            ticket.PlaybackSource.Dispose();

            lock (_ticketSyncRoot)
            {
                _tickets.Remove(ticket);
            }

            ticket.CompleteDispose();
            return Task.CompletedTask;
        }
        catch
        {
            ticket.CancelDispose();
            throw;
        }
    }

    public override Task<List<AudioTicketBase>> GetCreatedAudioTicketsAsync(CancellationToken ctk = default)
    {
        ctk.ThrowIfCancellationRequested();
        lock (_ticketSyncRoot)
        {
            var tickets = new List<AudioTicketBase>(_tickets.Count);
            foreach (var ticket in _tickets)
                tickets.Add(ticket);
            return Task.FromResult(tickets);
        }
    }

    private async Task EnsurePlayerInitializedAsync(CancellationToken ctk)
    {
        if (_player.IsInitialized)
            return;

        await _initializeLock.WaitAsync(ctk).ConfigureAwait(false);
        try
        {
            if (_player.IsInitialized)
                return;

            await _player.InitializePlayer(new AudioPlayerSettings
            {
                DefaultDeviceId = _setting.AudioRenderDevice,
                ExclusiveMode = _setting.WasapiExclusive,
                FollowSourceRate = _setting.FollowSourceRate,
                BitPerfect = _setting.BitPerfect,
                OutputVolume = _setting.Volume / 100d,
                AutoFallback = true,
                EnableFFTProcessing = _setting.EnableFFT || _setting.ShowSpectrum
            }).ConfigureAwait(false);
        }
        finally
        {
            _initializeLock.Release();
        }
    }
}
