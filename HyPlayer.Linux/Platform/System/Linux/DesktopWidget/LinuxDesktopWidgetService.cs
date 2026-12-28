#if HYPLAYER_LINUX
#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Lyrics.Effects;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Platform.Playback;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;

namespace HyPlayer.Platform.SystemServices.Linux.DesktopWidget;

/// <summary>
/// Listens on a per-user Unix domain socket and spawns a headless SkiaSharp render
/// session for each connected KDE Plasma desktop widget instance.
/// </summary>
public sealed class LinuxDesktopWidgetService : IDisposable
{
    private readonly PlaybackStateService _playbackState;
    private readonly IPlayer _player;
    private readonly FFTProcessor _fftProcessor;
    private readonly UISettings _uiSettings;
    private readonly LyricSettings _lyricSettings;
    private readonly PlaybackSettings _playbackSettings;
    private readonly ILyricRenderSettingsService _lyricRenderSettings;

    private readonly object _gate = new();
    private readonly HashSet<LinuxDesktopWidgetSession> _sessions = [];
    private CancellationTokenSource? _cts;
    private Socket? _listener;
    private string? _socketPath;
    private bool _started;
    private bool _disposed;

    public LinuxDesktopWidgetService(
        PlaybackStateService playbackState,
        IPlayer player,
        FFTProcessor fftProcessor,
        UISettings uiSettings,
        LyricSettings lyricSettings,
        PlaybackSettings playbackSettings,
        ILyricRenderSettingsService lyricRenderSettings)
    {
        _playbackState = playbackState;
        _player = player;
        _fftProcessor = fftProcessor;
        _uiSettings = uiSettings;
        _lyricSettings = lyricSettings;
        _playbackSettings = playbackSettings;
        _lyricRenderSettings = lyricRenderSettings;
    }

    public void Start()
    {
        lock (_gate)
        {
            if (_started || _disposed || !OperatingSystem.IsLinux())
                return;
            _started = true;
            _cts = new CancellationTokenSource();
        }

        _ = Task.Run(() => ListenLoopAsync(_cts!.Token));
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        var socketPath = DesktopWidgetProtocol.GetSocketPath();
        _socketPath = socketPath;

        try
        {
            TryDeleteSocketFile(socketPath);
            var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            listener.Bind(new UnixDomainSocketEndPoint(socketPath));
            listener.Listen(8);

            // Restrict socket access to the current user (0600).
            try
            {
                if (OperatingSystem.IsLinux())
                    File.SetUnixFileMode(socketPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            catch
            {
            }

            lock (_gate)
            {
                if (_disposed)
                {
                    listener.Dispose();
                    return;
                }

                _listener = listener;
            }

            while (!ct.IsCancellationRequested)
            {
                var client = await listener.AcceptAsync(ct).ConfigureAwait(false);
                var session = new LinuxDesktopWidgetSession(
                    client,
                    _playbackState,
                    _player,
                    _fftProcessor,
                    _uiSettings,
                    _lyricSettings,
                    _playbackSettings,
                    _lyricRenderSettings,
                    RemoveSession);

                lock (_gate)
                {
                    if (_disposed)
                    {
                        session.Dispose();
                        break;
                    }

                    _sessions.Add(session);
                }

                session.Start();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (ObjectDisposedException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"[DesktopWidget] Socket server stopped: {ex.Message}");
        }
    }

    private void RemoveSession(LinuxDesktopWidgetSession session)
    {
        lock (_gate)
            _sessions.Remove(session);
    }

    public void Dispose()
    {
        LinuxDesktopWidgetSession[] active;
        Socket? listener;
        string? socketPath;
        CancellationTokenSource? cts;

        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            active = [.. _sessions];
            _sessions.Clear();
            listener = _listener;
            _listener = null;
            socketPath = _socketPath;
            _socketPath = null;
            cts = _cts;
            _cts = null;
        }

        try { cts?.Cancel(); } catch { }
        try { listener?.Dispose(); } catch { }
        foreach (var session in active)
        {
            try { session.Dispose(); } catch { }
        }

        TryDeleteSocketFile(socketPath);
        cts?.Dispose();
    }

    private static void TryDeleteSocketFile(string? path)
    {
        if (string.IsNullOrEmpty(path))
            return;
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch
        {
        }
    }
}
#endif
