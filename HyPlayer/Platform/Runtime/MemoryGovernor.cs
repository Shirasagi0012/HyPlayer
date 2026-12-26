#nullable enable
using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Platform.Storage.Cache;

namespace HyPlayer.Platform.Runtime;

public sealed class MemoryGovernor : IMemoryGovernor, IDisposable, IAsyncDisposable
{
    private const ulong MB = 1024 * 1024;
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(3);
    private static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(2);
    private static readonly TimeSpan InactiveDelay = TimeSpan.FromSeconds(60);

    private readonly PlaybackStateService _playbackState;
    private readonly IBackgroundTaskRunner _tasks;
    private readonly Lock _gate = new();
    private readonly IdleResourceRelease _release;
    private Timer? _pollTimer;
    private Window? _window;
    private DateTime _lastRelease = DateTime.MinValue;
    private DateTime? _navigationDue, _inactiveDue;
    private bool _windowInactive, _appInBackground, _expandedOpen, _paused, _disposed;

    public MemoryGovernor(PlaybackStateService playbackState, IBackgroundTaskRunner tasks)
    {
        _playbackState = playbackState;
        _tasks = tasks;
        _release = new IdleResourceRelease(() =>
        {
            SimpleCacher.Reset();
        });
    }

    private static ulong WorkingSetBytes
    {
        get
        {
            try
            {
                return (ulong)Math.Max(0L, Environment.WorkingSet);
            }
            catch
            {
                return 0;
            }
        }
    }

    public void Attach(Window window)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!ReferenceEquals(_window, window))
            {
                if (_window is not null)
                {
                    _window.Activated -= OnWindowActivated;
                    _window.Deactivated -= OnWindowDeactivated;
                }

                _window = window;
                _window.Activated += OnWindowActivated;
                _window.Deactivated += OnWindowDeactivated;
            }

            ResumePolling();
        }
    }

    private void ResumePolling()
    {
        _paused = false;
        _pollTimer ??= new Timer(_ => Evaluate(), null, PollInterval, PollInterval);
    }

    public void OnEnteredBackground()
    {
        lock (_gate)
        {
            _appInBackground = true;
            RestartInactiveTimer();
        }
    }

    public void OnLeavingBackground()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _appInBackground = false;
            if (!_windowInactive) _inactiveDue = null;
            ResumePolling();
        }
    }

    public void ScheduleNavigationReclaim()
    {
        lock (_gate)
            if (!_disposed && !_paused && !_expandedOpen)
                _navigationDue = DateTime.UtcNow.AddSeconds(2);
    }

    public void OnExpandedPlayerVisibilityChanged(bool open)
    {
        lock (_gate)
        {
            _expandedOpen = open;
            _navigationDue = open ? null : DateTime.UtcNow.AddSeconds(2);
        }
    }

    private void OnWindowActivated(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            _windowInactive = false;
            if (!_appInBackground) _inactiveDue = null;
        }
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        lock (_gate)
        {
            _windowInactive = true;
            RestartInactiveTimer();
        }
    }

    private void RestartInactiveTimer()
    {
        _inactiveDue = DateTime.UtcNow + InactiveDelay;
    }

    private void Evaluate()
    {
        try
        {
            lock (_gate)
            {
                if (_disposed || _paused || _playbackState.IsTransitioning) return;
                var now = DateTime.UtcNow;
                if (now - _lastRelease < Cooldown) return;
                var navigation = _navigationDue is { } nav && now >= nav;
                var inactive = (_windowInactive || _appInBackground) && _inactiveDue is { } due && now >= due;
                if (!navigation && !inactive && WorkingSetBytes <= Threshold()) return;
                _navigationDue = null;
                _inactiveDue = null;
                _lastRelease = now;
                _tasks.Forget(_release.RunAsync(), "release idle resources");
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Idle resource evaluation failed: {ex}");
        }
    }

    private ulong Threshold()
    {
        var gcInfo = GC.GetGCMemoryInfo();
        var totalPhys = gcInfo.TotalAvailableMemoryBytes > 0
            ? (ulong)gcInfo.TotalAvailableMemoryBytes
            : 8192 * MB;
        var tight = gcInfo.MemoryLoadBytes > 0 && (ulong)gcInfo.MemoryLoadBytes > totalPhys * 7 / 8;
        if (tight) return 384 * MB;
        if (_windowInactive || _appInBackground) return 768 * MB;
        return Math.Max(2048 * MB, totalPhys / 5);
    }

    public async Task PauseAsync()
    {
        Timer? timer;
        lock (_gate)
        {
            _paused = true;
            _navigationDue = null;
            _inactiveDue = null;
            timer = _pollTimer;
            _pollTimer = null;
        }

        if (timer is not null) await timer.DisposeAsync().ConfigureAwait(false);
        await _release.DrainAsync().ConfigureAwait(false);
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (_disposed) return;
            ResumePolling();
            if (_windowInactive || _appInBackground) RestartInactiveTimer();
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _paused = true;
            _pollTimer?.Dispose();
            _pollTimer = null;
            if (_window is not null)
            {
                _window.Activated -= OnWindowActivated;
                _window.Deactivated -= OnWindowDeactivated;
            }

            _window = null;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            await PauseAsync().ConfigureAwait(false);
        }
        finally
        {
            Dispose();
        }
    }
}
