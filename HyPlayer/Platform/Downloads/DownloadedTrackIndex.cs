#nullable enable
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Application;
using HyPlayer.Domain.Settings;
using HyPlayer.NeteaseProvider.LocalMusic;
using HyPlayer.Platform.AppData;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Platform.Storage.Audio;

namespace HyPlayer.Platform.Downloads;

public static class DownloadedTrackIndex
{
    private const string IndexFileName = "downloaded_tracks.tsv";
    private static readonly HashSet<string> AudioExtensions =
        new([".flac", ".mp3", ".m4a", ".ogg", ".wav", ".ape"], StringComparer.OrdinalIgnoreCase);
    private static readonly ConcurrentDictionary<string, string> _entries = new();
    private static readonly SemaphoreSlim _gate = new(1, 1);
    private static Task? _loading;
    private static readonly object LoadingSync = new();
    private static readonly ScheduledBackgroundWork ScanWork = new();

    private static Task EnsureLoadedAsync()
    {
        lock (LoadingSync) return _loading ??= LoadAsync();
    }

    private static async Task LoadAsync()
    {
        try
        {
            var path = AppData.AppData.Current.GetPath(AppDataArea.Local, IndexFileName);
            if (!File.Exists(path))
                return;

            foreach (var line in await File.ReadAllLinesAsync(path).ConfigureAwait(false))
            {
                var tab = line.IndexOf('\t');
                if (tab <= 0) continue;
                _entries[line[..tab]] = line[(tab + 1)..];
            }
        }
        catch
        {
        }
    }

    private static async Task SaveAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var builder = new StringBuilder();
            foreach (var (id, path) in _entries)
                builder.Append(id).Append('\t').Append(path).Append('\n');
            var indexPath = AppData.AppData.Current.GetPath(AppDataArea.Local, IndexFileName);
            await File.WriteAllTextAsync(indexPath, builder.ToString()).ConfigureAwait(false);
        }
        catch
        {
        }
        finally
        {
            _gate.Release();
        }
    }

    public static async Task RecordAsync(string? songId, string? filePath)
    {
        if (string.IsNullOrEmpty(songId) || string.IsNullOrEmpty(filePath)) return;
        await EnsureLoadedAsync().ConfigureAwait(false);
        _entries[songId] = filePath;
        await SaveAsync().ConfigureAwait(false);
    }

    public static async Task<string?> TryGetPathAsync(string? songId)
    {
        if (string.IsNullOrEmpty(songId)) return null;
        if (!AppDepository.Resolve<DownloadSettings>().PreferDownloadedFile) return null;
        await EnsureLoadedAsync().ConfigureAwait(false);
        if (!_entries.TryGetValue(songId, out var path)) return null;
        try
        {
            var info = new FileInfo(path);
            if (info.Exists && info.Length > 0) return info.FullName;
        }
        catch
        {
        }

        if (_entries.TryRemove(songId, out _)) await SaveAsync().ConfigureAwait(false);
        return null;
    }

    public static void ScheduleScan(TimeSpan delay) =>
        ScanWork.Schedule(delay, ScanAsync, "scan downloaded tracks");

    public static Task StopAsync() => ScanWork.StopAsync();

    public static void Resume() => ScanWork.Resume();

    private static async Task ScanAsync(CancellationToken token)
    {
        await EnsureLoadedAsync().ConfigureAwait(false);
        var downloadDirectory = await AppDepository.Resolve<DownloadSettings>()
            .GetDownloadDirectoryAsync()
            .ConfigureAwait(false);
        var searchDirectory = AppDepository.Resolve<LocalLibrarySettings>().SearchDirectory;
        var known = new HashSet<string>(_entries.Values, StringComparer.OrdinalIgnoreCase);
        var changed = false;
        foreach (var path in new[] { downloadDirectory, searchDirectory }.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            if (string.IsNullOrEmpty(path) || !Directory.Exists(path)) continue;
            try
            {
                var options = new EnumerationOptions
                {
                    RecurseSubdirectories = true,
                    IgnoreInaccessible = true
                };
                foreach (var filePath in Directory.EnumerateFiles(path, "*", options))
                {
                    token.ThrowIfCancellationRequested();
                    var ext = Path.GetExtension(filePath);
                    if (!AudioExtensions.Contains(ext)) continue;
                    if (!known.Add(filePath)) continue;
                    var id = await Task.Run(() => ReadTrackId(filePath, ext), token).ConfigureAwait(false);
                    if (id is null) continue;
                    _entries[id] = filePath;
                    changed = true;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                System.Diagnostics.Debug.WriteLine($"Downloaded track scan skipped '{path}': {exception}");
            }
        }

        if (changed) await SaveAsync().ConfigureAwait(false);
    }

    private static string? ReadTrackId(string filePath, string extension)
    {
        try
        {
            var abstraction = new TagLib.File.LocalFileAbstraction(filePath);
            using var tagFile = TagLibHelper.Create(abstraction, extension.ToLowerInvariant());
            return The163KeyHelper.TryGetTrackId(tagFile.Tag, out var id) ? id.ToString() : null;
        }
        catch
        {
            return null;
        }
    }
}
