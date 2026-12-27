#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Lyrics.Services;
using HyPlayer.Features.Playback.Analysis;
using HyPlayer.Features.Playback.Analysis.Dsp;
using HyPlayer.Features.Playback.AutoMix;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.PlayCore.Abstraction.Models.AudioServiceComponents;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;

namespace HyPlayer.Features.Playback.Transitions;

public sealed class AutoMixTransition : ITrackTransition, IDisposable
{
    private static readonly TimeSpan _preloadLead = TimeSpan.FromSeconds(80);
    private static readonly TimeSpan _seekMargin = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan _catchUpTime = TimeSpan.FromMilliseconds(250);
    private static readonly TimeSpan _restoreTime = TimeSpan.FromMilliseconds(200);
    private const double RetryLeadSeconds = 6;
    private const double AnalysisStartSeconds = 12;
    private const double AnalysisUrgentRemainingSeconds = 150;

    private readonly AutoMixSettings _settings;
    private readonly IPlayer _player;
    private readonly IAudioAnalysisService _analysis;
    private readonly ILyricService _lyrics;
    private readonly IBackgroundTaskRunner _taskRunner;
    private readonly NextTrackPreloader _preloader = new();
    private readonly CrossFadeTransition _fallback;
    private readonly MixHistory _history = new();

    private IPlaybackSource? _analyzedFor;
    private TransitionPreparedTrack? _plannedFor;
    private Task<TrackAnalysis?>? _analysisA;
    private Task<TrackAnalysis?>? _analysisB;
    private Task<VocalRegions>? _vocalsA;
    private Task<VocalRegions>? _vocalsB;
    private DateTime _lastAnalysisAttempt;
    private CancellationTokenSource _cts = new();

    private SingleSongBase? _aheadFor;
    private Task<bool>? _aheadTask;
    private DateTime _aheadAttempt;
    private DateTime _aheadPeek;

    private MixPlan? _plan;
    private MixPair _planPair;
    private FallbackFade? _fading;
    private ActiveMix? _activeMix;
    private PreparedPlaybackPromotion? _settling;
    private bool _planHadVocals;
    private volatile bool _planBlocked;
    private volatile IPlaybackSource? _blockedFor;
    private bool _disposed;

    public AutoMixTransition(
        AutoMixSettings settings,
        IPlayer player,
        IAudioAnalysisService analysis,
        ILyricService lyrics,
        IBackgroundTaskRunner taskRunner)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _player = player ?? throw new ArgumentNullException(nameof(player));
        _analysis = analysis ?? throw new ArgumentNullException(nameof(analysis));
        _lyrics = lyrics ?? throw new ArgumentNullException(nameof(lyrics));
        _taskRunner = taskRunner ?? throw new ArgumentNullException(nameof(taskRunner));
        _fallback = new CrossFadeTransition(_preloader);
    }

    public string Id => "mix";

    internal MixPlan? Plan => _plan;

    internal MixHistory History => _history;

    public async Task OnPositionChangedAsync(TrackTransitionContext context, CancellationToken ct)
    {
        if (_activeMix is { } mix)
        {
            await SuperviseActiveMixAsync(mix, context, ct).ConfigureAwait(false);
            return;
        }

        if (_settling is not null)
        {
            await SettleAsync().ConfigureAwait(false);
            return;
        }

        if (_fading is { } fading && ReferenceEquals(context.Source, fading.Incoming))
        {
            _fading = null;
            RecordPerformed(fading.Pair, MixTechnique.Crossfade);
        }

        if (_fallback.IsActive)
        {
            await _fallback.OnPositionChangedAsync(context, ct).ConfigureAwait(false);
            if (!_fallback.IsActive)
                _fading = null;
            return;
        }

        var current = context.Song;
        if (current is null)
            return;

        if (!ReferenceEquals(_analyzedFor, context.Source))
        {
            ResetForTrack();
            _analyzedFor = context.Source;
        }

        await _preloader.PrepareAsync(context, _preloadLead, ct).ConfigureAwait(false);
        var prepared = _preloader.Prepared;
        if (!ReferenceEquals(prepared, _plannedFor))
        {
            _plannedFor = prepared;
            _analysisB = null;
            _vocalsB = null;
            _plan = null;
            _planBlocked = ReferenceEquals(_blockedFor, context.Source);
        }

        var remaining = context.Duration - context.Position;
        await RequestAnalysesAsync(context, current, prepared, remaining, ct).ConfigureAwait(false);

        if (_planBlocked)
            _plan = null;
        else
            await UpdatePlanAndExecuteAsync(context, current, prepared, remaining, ct).ConfigureAwait(false);

        if (_activeMix is null && _plan is null)
        {
            await _fallback.OnPositionChangedAsync(context, ct).ConfigureAwait(false);
            TrackFallback(prepared);
        }
    }

    private void TrackFallback(TransitionPreparedTrack? prepared)
    {
        if (!_fallback.IsActive)
        {
            _fading = null;
            return;
        }

        if (_fading is not null
            || prepared?.IncomingSource is not { } incoming
            || _analysisA is not { IsCompletedSuccessfully: true, Result: { } a }
            || _analysisB is not { IsCompletedSuccessfully: true, Result: { } b })
            return;

        _fading = new FallbackFade(incoming, new MixPair(a.TrackKey, b.TrackKey));
    }

    internal void RecordPerformed(MixPair pair, MixTechnique technique)
    {
        if (pair.Outgoing is not { Length: > 0 } outgoing || pair.Incoming is not { Length: > 0 } incoming)
            return;

        _history.Record(outgoing, incoming, technique);
    }

    public async Task OnTrackCompletedAsync(TrackTransitionContext context, CancellationToken ct)
    {
        if (_activeMix is { } mix)
        {
            if (mix.Promotion is not null)
            {
                await CompleteMixAsync(mix).ConfigureAwait(false);
                await context.Host.AdvanceDirectAsync(context, ct).ConfigureAwait(false);
                return;
            }

            if (await CommitMixAsync(mix, ct).ConfigureAwait(false))
            {
                _activeMix = null;
                mix.Host.SetTransitioning(false);
                _settling = mix.Promotion;
                _ = mix.Host.RampVolumeAsync(mix.IncomingSource, mix.Incoming.Ticket.TargetVolume, _catchUpTime);
                await SettleAsync().ConfigureAwait(false);
                return;
            }

            await context.Host.AdvanceDirectAsync(context, ct).ConfigureAwait(false);
            return;
        }

        if (_settling is not null)
        {
            await SettleAsync().ConfigureAwait(false);
            return;
        }

        // If a gapless/cut AutoMix plan was ready when outgoing ended, start B at planned BEntry.
        if (_plan is { } plan && _preloader.Take() is { } prepared)
        {
            _preloader.CancelLoading();
            if (prepared.IncomingSource is { } incoming && plan.BEntry > 0.05)
            {
                try { _player.SeekPlaybackSource(TimeSpan.FromSeconds(plan.BEntry), incoming); }
                catch { }
            }

            await StartPreparedAsync(context, prepared, _planPair, plan.Technique, ct).ConfigureAwait(false);
            return;
        }

        await _fallback.OnTrackCompletedAsync(context, ct).ConfigureAwait(false);
    }

    public async Task OnSeekAsync(TrackTransitionContext context, TimeSpan target, CancellationToken ct)
    {
        if (_activeMix is { } mix)
        {
            await StopActiveMixAsync(mix).ConfigureAwait(false);
            _plan = null;
            _planBlocked = false;
            _blockedFor = null;
            return;
        }

        await SettleAsync().ConfigureAwait(false);

        if (_fallback.IsActive)
        {
            await _fallback.OnSeekAsync(context, target, ct).ConfigureAwait(false);
            if (!_fallback.IsActive)
                _fading = null;
            return;
        }

        if (target >= context.Duration - _preloadLead - _seekMargin)
            return;

        await _preloader.DiscardAsync().ConfigureAwait(false);
        _plan = null;
        _plannedFor = null;
        _analysisB = null;
        _vocalsB = null;
    }

    public async Task OnQueueChangedAsync(CancellationToken ct)
    {
        if (_activeMix is { Promotion: not null })
            return;

        if (_activeMix is null && _fallback.IsActive)
        {
            await _fallback.OnQueueChangedAsync(ct).ConfigureAwait(false);
            return;
        }

        await CancelAsync(ct).ConfigureAwait(false);
    }

    public async Task OnPlaybackRateChangedAsync(CancellationToken ct)
    {
        _plan = null;
        if (_activeMix is not { } mix)
            return;

        AutoMixLog.Write("playback speed changed, leaving the mix");
        await StopActiveMixAsync(mix).ConfigureAwait(false);
    }

    public async Task CancelAsync(CancellationToken ct)
    {
        if (_activeMix is { } mix)
            await StopActiveMixAsync(mix).ConfigureAwait(false);

        await SettleAsync().ConfigureAwait(false);
        await _fallback.CancelAsync(ct).ConfigureAwait(false);
        _fading = null;
        _plan = null;
        _planBlocked = false;
        _blockedFor = null;
        _plannedFor = null;
        _analysisB = null;
        _vocalsB = null;
    }

    private async Task RequestAnalysesAsync(
        TrackTransitionContext context,
        SingleSongBase current,
        TransitionPreparedTrack? prepared,
        TimeSpan remaining,
        CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var token = _cts.Token;
        var retry = (now - _lastAnalysisAttempt).TotalSeconds > 8;
        var settled = context.Position.TotalSeconds >= AnalysisStartSeconds
                      || remaining.TotalSeconds < AnalysisUrgentRemainingSeconds
                      || _analysis.TryGetCached(current) is not null;
        if ((_analysisA is null || _analysisA.IsCompleted && _analysisA.Result is null && retry) && remaining.TotalSeconds > 30 && settled)
        {
            _lastAnalysisAttempt = now;
            _analysisA = _analysis.AnalyzeAsync(current, token);
        }

        if (_vocalsA is null && (context.Position.TotalSeconds > 30 || remaining.TotalSeconds < 120))
            _vocalsA = SafeVocals(current, true, token);

        if (prepared is null)
        {
            if (context.Position.TotalSeconds > 20 && remaining.TotalSeconds > 90 && _analysisA is { IsCompleted: true })
                await AnalyzeNextAheadAsync(context, now, ct).ConfigureAwait(false);
            return;
        }

        if (_analysisB is null || _analysisB.IsCompleted && _analysisB.Result is null && retry)
        {
            _lastAnalysisAttempt = now;
            _analysisB = _analysis.AnalyzeAsync(prepared.Song, token);
        }

        _vocalsB ??= SafeVocals(prepared.Song, false, token);
    }

    private async Task AnalyzeNextAheadAsync(TrackTransitionContext context, DateTime now, CancellationToken ct)
    {
        if (_aheadTask is { IsCompleted: false } || (now - _aheadPeek).TotalSeconds < 5)
            return;

        _aheadPeek = now;
        var next = await context.Host.PeekNextAsync(context, ct).ConfigureAwait(false);
        if (next is null || ReferenceEquals(next, context.Song))
            return;

        var same = ReferenceEquals(next, _aheadFor);
        if (same && _aheadTask is { IsCompletedSuccessfully: true, Result: true })
            return;
        if (same && (now - _aheadAttempt).TotalSeconds < 20)
            return;

        _aheadFor = next;
        _aheadAttempt = now;
        _aheadTask = AnalyzeAheadAsync(next, _cts.Token);
    }

    private async Task<bool> AnalyzeAheadAsync(SingleSongBase next, CancellationToken ct)
    {
        try
        {
            var analysis = await _analysis.AnalyzeAsync(next, ct).ConfigureAwait(false);
            if (analysis is null)
                return false;

            await _analysis.AnalyzeVocalsAsync(next, false, ct).ConfigureAwait(false);
            return true;
        }
        catch
        {
            return false;
        }
    }

    private async Task<VocalRegions> SafeVocals(SingleSongBase item, bool outro, CancellationToken ct)
    {
        IReadOnlyList<(double Start, double End)> lyric;
        try
        {
            lyric = await _lyrics.GetVocalRegionsAsync(item, ct).ConfigureAwait(false);
        }
        catch
        {
            lyric = Array.Empty<(double, double)>();
        }

        VocalActivity? activity = null;
        try
        {
            activity = await _analysis.AnalyzeVocalsAsync(item, outro, ct).ConfigureAwait(false);
        }
        catch
        {
        }

        var regions = VocalActivity.Resolve(lyric, activity);
        if (activity is not null)
        {
            var lyricInWindow = lyric.Count(r => r.End > activity.Start && r.Start < activity.End);
            var inWindow = regions.Vocals.Where(r => r.End > activity.Start && r.Start < activity.End);
            AutoMixLog.Write(activity.IsLeadActivity
                ? $"vocals {(outro ? "outro" : "intro")} {item.Name} {activity.Start:0.0}-{activity.End:0.0}s: lyrics {lyricInWindow} lines, mid-band {Describe(activity.Regions(MidBandActivity.EnterThreshold, MidBandActivity.ExitThreshold))} -> vocals {Describe(inWindow)} leads {Describe(regions.Leads)}"
                : $"vocals {(outro ? "outro" : "intro")} {item.Name} {activity.Start:0.0}-{activity.End:0.0}s: lyrics {lyricInWindow} lines, model {Describe(activity.Regions(0.12, 0.06))} -> {Describe(inWindow)}");
        }

        return regions;
    }

    private static string Describe(IEnumerable<(double Start, double End)> regions) =>
        string.Join(" ", regions.Select(r => $"[{r.Start:0.0}-{r.End:0.0}]"));

    private async Task UpdatePlanAndExecuteAsync(
        TrackTransitionContext context,
        SingleSongBase current,
        TransitionPreparedTrack? prepared,
        TimeSpan remaining,
        CancellationToken ct)
    {
        if (_plan is not null && !_planHadVocals && _vocalsA is { IsCompleted: true } && _vocalsB is { IsCompleted: true })
            _plan = null;
        if (_plan is null && prepared is not null)
            TryPlan(context, current, prepared, remaining);
        if (_plan is not { } plan || prepared?.IncomingSource is null)
            return;

        var posSeconds = context.Position.TotalSeconds;
        if (posSeconds < plan.AExit - 0.08)
            return;

        // Reached planned exit point on outgoing track A!
        await BeginMixAsync(context, plan, _planPair, ct).ConfigureAwait(false);
    }

    private void TryPlan(
        TrackTransitionContext context,
        SingleSongBase current,
        TransitionPreparedTrack prepared,
        TimeSpan remaining)
    {
        if (Math.Abs(context.PlaybackRate - 1) > 0.001)
            return;
        if ((_vocalsA is { IsCompleted: false } || _vocalsB is { IsCompleted: false }) && remaining.TotalSeconds > 40)
            return;
        if (_analysisA is not { IsCompletedSuccessfully: true } || _analysisA.Result is not { } a)
            return;
        if (_analysisB is not { IsCompletedSuccessfully: true } || _analysisB.Result is not { } b)
            return;

        var regionsA = _vocalsA is { IsCompletedSuccessfully: true } ? _vocalsA.Result : VocalRegions.Empty;
        var regionsB = _vocalsB is { IsCompletedSuccessfully: true } ? _vocalsB.Result : VocalRegions.Empty;
        var vocalsA = regionsA.Vocals;
        var vocalsB = regionsB.Vocals;
        var next = prepared.Song;
        var album = current.Album?.ActualId is { Length: > 0 } albumA && albumA != "0" && next.Album?.ActualId == albumA;
        AutoMixLog.Write($"analysis A {current.Name}: bpm {a.Bpm:0.0} conf {a.BeatConfidence:0.00} bar {a.DownbeatConfidence:0.00} beats {a.Beats.Length} lufs {a.IntegratedLoudness:0.0} sound {a.SoundStart:0.0}-{a.SoundEnd:0.0} outro {a.OutroStart:0.0} key {a.Key} vocals {vocalsA.Count} leads {regionsA.Leads.Count} by {a.BeatAnalyzer}/{a.KeyAnalyzer}/{_analysis.CurrentVocalAnalyzerId}");
        AutoMixLog.Write($"analysis B {next.Name}: bpm {b.Bpm:0.0} conf {b.BeatConfidence:0.00} bar {b.DownbeatConfidence:0.00} beats {b.Beats.Length} lufs {b.IntegratedLoudness:0.0} sound {b.SoundStart:0.0}-{b.SoundEnd:0.0} intro {b.IntroEnd:0.0} key {b.Key} vocals {vocalsB.Count} leads {regionsB.Leads.Count} by {b.BeatAnalyzer}/{b.KeyAnalyzer}/{_analysis.CurrentVocalAnalyzerId}");
        _planHadVocals = _vocalsA is { IsCompleted: true } && _vocalsB is { IsCompleted: true };
        _planPair = new MixPair(a.TrackKey, b.TrackKey);
        _plan = AutoMixPlanner.Plan(a, b, vocalsA, vocalsB, new AutoMixPlannerOptions
        {
            MaxOverlapSeconds = Math.Clamp(_settings.MaxOverlap, 8, 60),
            CrossfadeSeconds = Math.Clamp(context.CrossFadeDuration.TotalSeconds, 2, 12),
            AllowTimeStretch = false,
            AllowGlide = false,
            AlbumContinuation = album && _settings.KeepAlbumGapless,
            TailEffects = false,
            PlaybackOffsetDb = 0,
            EarliestExit = EarliestPreparableExit(context.Position.TotalSeconds),
            History = _history,
            RecordPlanned = false
        }, regionsA.Leads, regionsB.Leads);
        AutoMixLog.Write($"plan {_plan.Technique}: exit A {_plan.AExit:0.00}s overlap {_plan.Overlap:0.00}s entry B {_plan.BEntry:0.00}s gainB {_plan.GainB:0.00} ({_plan.Reason})");
        if (_plan.Loudness is { } loudness)
            AutoMixLog.Write($"plan loudness: {loudness.Describe()}");
    }

    private async Task BeginMixAsync(
        TrackTransitionContext context,
        MixPlan plan,
        MixPair pair,
        CancellationToken ct)
    {
        var prepared = _preloader.Take();
        if (prepared?.IncomingSource is not { } incoming)
            return;

        var rate = Math.Max(context.PlaybackRate, 0.1);
        var maxRemaining = Math.Max(0.25, (context.Duration - context.Position).TotalSeconds);
        var overlapSeconds = plan.Overlap <= 0.1
            ? Math.Min(0.15, maxRemaining)
            : Math.Clamp(plan.Overlap, 0.25, maxRemaining);
        var overlapDuration = TimeSpan.FromSeconds(overlapSeconds / rate);

        try
        {
            if (plan.BEntry > 0.05)
                _player.SeekPlaybackSource(TimeSpan.FromSeconds(plan.BEntry), incoming);
            _player.SetPlaybackSourceOutputVolume(0, incoming);
            await prepared.Ticket.PlayAsync(ct).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            AutoMixLog.Write($"start incoming failed: {ex.Message}");
            try { await prepared.Ticket.DisposeAsync().ConfigureAwait(false); } catch { }
            _planBlocked = true;
            _plan = null;
            return;
        }

        var outgoingVolume = context.Host.GetVolume(context.Source);
        var targetVolumeB = Math.Clamp(prepared.Ticket.TargetVolume * plan.GainB, 0.05, 1.0);
        _ = context.Host.RampVolumeAsync(incoming, targetVolumeB, overlapDuration);
        var fadeOut = context.Host.RampVolumeAsync(context.Source, 0, overlapDuration);

        _activeMix = new ActiveMix
        {
            Host = context.Host,
            Plan = plan,
            Pair = pair,
            Incoming = prepared,
            IncomingSource = incoming,
            Outgoing = context.Source,
            OutgoingVolume = outgoingVolume,
            StartPosition = context.Position,
            HalfSpan = TimeSpan.FromSeconds(overlapSeconds / 2.0),
            FadeOut = fadeOut
        };
        context.Host.SetTransitioning(true);
        AutoMixLog.Write($"mix started ({plan.Technique}): A@{context.Position.TotalSeconds:0.00}s -> B@{plan.BEntry:0.00}s overlap {overlapSeconds:0.00}s gainB {plan.GainB:0.00}");
    }

    private async Task SuperviseActiveMixAsync(ActiveMix mix, TrackTransitionContext context, CancellationToken ct)
    {
        if (mix.Promotion is null)
        {
            if (context.Position - mix.StartPosition >= mix.HalfSpan)
                await CommitMixAsync(mix, ct).ConfigureAwait(false);
        }
        else if (mix.FadeOut.IsCompleted)
        {
            await CompleteMixAsync(mix).ConfigureAwait(false);
        }
    }

    private async Task<bool> CommitMixAsync(ActiveMix mix, CancellationToken ct)
    {
        PreparedPlaybackPromotion? promotion;
        try
        {
            promotion = await mix.Host.PromoteAsync(mix.Incoming, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await AbortMixAsync(mix).ConfigureAwait(false);
            throw;
        }
        catch
        {
            promotion = null;
        }

        if (promotion is null)
        {
            await AbortMixAsync(mix).ConfigureAwait(false);
            return false;
        }

        mix.Promotion = promotion;
        RecordPerformed(mix.Pair, mix.Plan.Technique);
        return true;
    }

    private async Task StopActiveMixAsync(ActiveMix mix)
    {
        if (mix.Promotion is null)
            await AbortMixAsync(mix).ConfigureAwait(false);
        else
            await CompleteMixAsync(mix).ConfigureAwait(false);
    }

    private async Task AbortMixAsync(ActiveMix mix)
    {
        if (ReferenceEquals(_activeMix, mix))
            _activeMix = null;

        mix.Host.SetTransitioning(false);
        _ = mix.Host.RampVolumeAsync(mix.Outgoing, mix.OutgoingVolume, _restoreTime);
        try { await mix.Incoming.Ticket.DisposeAsync().ConfigureAwait(false); } catch { }
    }

    private async Task CompleteMixAsync(ActiveMix mix)
    {
        if (ReferenceEquals(_activeMix, mix))
            _activeMix = null;

        mix.Host.SetTransitioning(false);
        if (mix.Promotion is not { } promotion)
            return;

        _settling = promotion;
        try
        {
            // Gently normalize loudness-matched volume back to TargetVolume.
            _ = mix.Host.RampVolumeAsync(mix.IncomingSource, promotion.Incoming.TargetVolume, _catchUpTime);
        }
        catch
        {
        }

        await SettleAsync().ConfigureAwait(false);
        AutoMixLog.Write($"mix completed ({mix.Plan.Technique})");
    }

    private async Task StartPreparedAsync(
        TrackTransitionContext context,
        TransitionPreparedTrack prepared,
        MixPair pair,
        MixTechnique technique,
        CancellationToken ct)
    {
        PreparedPlaybackPromotion? promotion;
        try
        {
            await prepared.Ticket.PlayAsync(ct).ConfigureAwait(false);
            promotion = await context.Host.PromoteAsync(prepared, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await prepared.Ticket.DisposeAsync().ConfigureAwait(false);
            throw;
        }
        catch
        {
            promotion = null;
        }

        if (promotion is null)
        {
            await prepared.Ticket.DisposeAsync().ConfigureAwait(false);
            await context.Host.AdvanceDirectAsync(context, ct).ConfigureAwait(false);
            return;
        }

        RecordPerformed(pair, technique);
        if (prepared.IncomingSource is { } incoming)
            _ = context.Host.RampVolumeAsync(incoming, prepared.Ticket.TargetVolume, _catchUpTime);
        else
            await promotion.Incoming.SetVolumeAsync(promotion.Incoming.TargetVolume, CancellationToken.None).ConfigureAwait(false);
        await promotion.SettleOutgoingAsync().ConfigureAwait(false);
    }

    private async Task SettleAsync()
    {
        var promotion = _settling;
        if (promotion is null)
            return;

        try
        {
            await promotion.SettleOutgoingAsync().ConfigureAwait(false);
        }
        finally
        {
            if (promotion.Outgoing is null && ReferenceEquals(_settling, promotion))
                _settling = null;
        }
    }

    private void ResetForTrack()
    {
        _cts.Cancel();
        _cts.Dispose();
        _cts = new CancellationTokenSource();
        _analysisA = null;
        _analysisB = null;
        _vocalsA = null;
        _vocalsB = null;
        _plan = null;
        _planBlocked = false;
        _blockedFor = null;
        _plannedFor = null;
        _analyzedFor = null;
        _aheadFor = null;
        _aheadTask = null;
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        _cts.Cancel();
    }

    internal static double EarliestPreparableExit(double positionSeconds) =>
        positionSeconds + RetryLeadSeconds;

    internal readonly record struct MixPair(string Outgoing, string Incoming);

    private sealed record FallbackFade(IPlaybackSource Incoming, MixPair Pair);

    private sealed class ActiveMix
    {
        public required ITrackTransitionHost Host { get; init; }
        public required MixPlan Plan { get; init; }
        public required MixPair Pair { get; init; }
        public required TransitionPreparedTrack Incoming { get; init; }
        public required IPlaybackSource IncomingSource { get; init; }
        public required IPlaybackSource Outgoing { get; init; }
        public required double OutgoingVolume { get; init; }
        public required TimeSpan StartPosition { get; init; }
        public required TimeSpan HalfSpan { get; init; }
        public required Task<bool> FadeOut { get; init; }
        public PreparedPlaybackPromotion? Promotion { get; set; }
    }
}
