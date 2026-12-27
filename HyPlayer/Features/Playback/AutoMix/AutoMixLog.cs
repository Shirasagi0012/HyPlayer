#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Platform.AppData;
using HyPlayer.Platform.Runtime.Background;

namespace HyPlayer.Features.Playback.AutoMix;

public static class AutoMixLog
{
    private const int MaxPendingLines = 256;
    private const int MaxLineLength = 2048;
    private static readonly Queue<string> Pending = new();
    private static readonly object Sync = new();
    private static readonly IBackgroundTaskRunner Runner = new BackgroundTaskRunner();
    private static Task _flushTask = Task.CompletedTask;
    private static CancellationTokenSource? _delayCancellation;
    private static bool _flushing;
    private static bool _stopped;

    public static void Write(string message)
    {
        lock (Sync)
        {
            if (_stopped) return;
            if (Pending.Count == MaxPendingLines) Pending.Dequeue();
            if (message.Length > MaxLineLength) message = message[..MaxLineLength];
            Pending.Enqueue($"{DateTime.Now:HH:mm:ss.fff} {message}");
            if (_flushing) return;
            _flushing = true;
            var cancellation = new CancellationTokenSource();
            _delayCancellation = cancellation;
            _flushTask = FlushAsync(cancellation);
            Runner.Forget(_flushTask, "write automix log");
        }
    }

    public static async Task StopAsync()
    {
        Task flushing;
        lock (Sync)
        {
            _stopped = true;
            _delayCancellation?.Cancel();
            flushing = _flushTask;
        }
        try { await flushing.ConfigureAwait(false); }
        catch { }
    }

    public static void Resume()
    {
        lock (Sync) _stopped = false;
    }

    private static async Task FlushAsync(CancellationTokenSource delayCancellation)
    {
        await Task.Yield();
        try
        {
            try { await Task.Delay(200, delayCancellation.Token).ConfigureAwait(false); }
            catch (OperationCanceledException) when (delayCancellation.IsCancellationRequested) { }

            var logPath = AppData.Current.GetPath(AppDataArea.Cache, "automix.log");
            Directory.CreateDirectory(Path.GetDirectoryName(logPath)!);
            while (true)
            {
                string batch;
                lock (Sync)
                {
                    if (Pending.Count == 0)
                    {
                        _flushing = false;
                        return;
                    }
                    var lines = new StringBuilder();
                    while (Pending.TryDequeue(out var line)) lines.AppendLine(line);
                    batch = lines.ToString();
                }
                if (File.Exists(logPath) && new FileInfo(logPath).Length > 512 * 1024)
                    await File.WriteAllTextAsync(logPath, batch).ConfigureAwait(false);
                else
                    await File.AppendAllTextAsync(logPath, batch).ConfigureAwait(false);
            }
        }
        catch
        {
            lock (Sync) Pending.Clear();
            throw;
        }
        finally
        {
            lock (Sync)
            {
                if (ReferenceEquals(_delayCancellation, delayCancellation))
                {
                    _delayCancellation = null;
                    _flushing = false;
                }
                delayCancellation.Dispose();
            }
        }
    }
}
