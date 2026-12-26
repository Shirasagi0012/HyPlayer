#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Application;
using HyPlayer.Domain.Settings;
using HyPlayer.Platform.AppData;
using HyPlayer.Platform.Runtime.Background;

namespace HyPlayer.Platform.Storage.Cache;

public enum StorageContentKind
{
    Music,
    Cache
}

public sealed record StorageItemInfo(string FilePath, string RelativeFolder, ulong Size, DateTimeOffset Modified)
{
    public string Name => Path.GetFileName(FilePath);
}

public sealed record StorageMigrationResult(int Moved, int Skipped, int Failed, int Remaining, int OriginalsKept);

public static class StorageMaintenance
{
    private const int MaxMusicDepth = 4;
    private const string StagedSuffix = ".hymove";

    private static readonly string[] _musicExtensions =
    [
        ".flac", ".mp3", ".ncm", ".ape", ".m4a", ".wav", ".ogg", ".opus", ".aac", ".lrc", ".yrc", ".ttml", ".alrc",
        ".lys"
    ];

    private static readonly string[] _cacheAudioExtensions = [".flac", ".mp3", ".m4a", ".ogg", ".aac", ".wav"];

    private static readonly HashSet<string> _cacheFolderNames =
        new(Enum.GetNames<CacheType>(), StringComparer.OrdinalIgnoreCase);

    private static readonly SemaphoreSlim _trimLock = new(1, 1);
    private static readonly ScheduledBackgroundWork TrimWork = new();
    private static DateTime _lastTrim = DateTime.MinValue;

    public static bool IsCacheFolderName(string name)
    {
        return _cacheFolderNames.Contains(name);
    }

    private static bool IsCacheAudioFile(string name)
    {
        var extension = Path.GetExtension(name);
        if (Array.FindIndex(_cacheAudioExtensions, e => e.Equals(extension, StringComparison.OrdinalIgnoreCase)) < 0)
            return false;

        var stem = Path.GetFileNameWithoutExtension(name);
        return stem.Length > 0 && stem.All(char.IsAsciiDigit);
    }

    private static bool IsMusicFile(string name)
    {
        var extension = Path.GetExtension(name);
        return Array.FindIndex(_musicExtensions, e => e.Equals(extension, StringComparison.OrdinalIgnoreCase)) >= 0;
    }

    public static Task<List<StorageItemInfo>> CollectCacheAsync(
        string rootPath,
        string? excludePath = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var result = new List<StorageItemInfo>();
            if (!Directory.Exists(rootPath)) return result;

            AddFiles(result, rootPath, "", IsCacheAudioFile, ct);
            foreach (var dir in Directory.EnumerateDirectories(rootPath))
            {
                var name = Path.GetFileName(dir);
                if (!IsCacheFolderName(name) || FolderAccess.IsSamePath(dir, excludePath)) continue;
                AddFiles(result, dir, name, _ => true, ct);
            }

            return result;
        }, ct);
    }

    public static async Task<List<StorageItemInfo>> CollectAsync(
        string rootPath,
        StorageContentKind kind,
        string? excludePath = null,
        CancellationToken ct = default)
    {
        if (kind == StorageContentKind.Cache)
            return await CollectCacheAsync(rootPath, excludePath, ct).ConfigureAwait(false);

        var cachePath = await GetCacheDirectoryAsync().ConfigureAwait(false);
        return await Task.Run(() =>
        {
            var result = new List<StorageItemInfo>();
            if (!Directory.Exists(rootPath)) return result;

            var sharesCacheRoot = FolderAccess.IsSamePath(rootPath, cachePath);
            Walk(rootPath, "", 0);
            return result;

            void Walk(string folderPath, string relative, int depth)
            {
                var atCacheRoot = sharesCacheRoot && depth == 0;
                AddFiles(
                    result,
                    folderPath,
                    relative,
                    name => IsMusicFile(name) && !(atCacheRoot && IsCacheAudioFile(name)),
                    ct);
                if (depth >= MaxMusicDepth) return;

                foreach (var child in Directory.EnumerateDirectories(folderPath))
                {
                    var name = Path.GetFileName(child);
                    if (FolderAccess.IsSamePath(child, excludePath)
                        || (atCacheRoot && IsCacheFolderName(name)))
                        continue;

                    Walk(
                        child,
                        relative.Length == 0 ? name : Path.Combine(relative, name),
                        depth + 1);
                }
            }
        }, ct).ConfigureAwait(false);
    }

    private static void AddFiles(
        List<StorageItemInfo> result,
        string folderPath,
        string relative,
        Func<string, bool> filter,
        CancellationToken ct)
    {
        foreach (var filePath in Directory.EnumerateFiles(folderPath))
        {
            ct.ThrowIfCancellationRequested();
            var name = Path.GetFileName(filePath);
            if (!filter(name)) continue;
            try
            {
                var info = new FileInfo(filePath);
                result.Add(new StorageItemInfo(
                    filePath,
                    relative,
                    (ulong)Math.Max(0L, info.Length),
                    new DateTimeOffset(info.LastWriteTimeUtc, TimeSpan.Zero)));
            }
            catch
            {
            }
        }
    }

    public static Task<StorageMigrationResult> MigrateAsync(
        string fromPath,
        string toPath,
        IReadOnlyList<StorageItemInfo> items,
        bool deleteOriginal,
        IProgress<int>? progress = null,
        CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            int moved = 0, skipped = 0, failed = 0, originalsKept = 0, done = 0;
            var touched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in items)
            {
                if (ct.IsCancellationRequested) break;
                try
                {
                    var destinationDir = string.IsNullOrEmpty(item.RelativeFolder)
                        ? toPath
                        : Path.Combine(toPath, item.RelativeFolder);
                    Directory.CreateDirectory(destinationDir);

                    var destinationFile = Path.Combine(destinationDir, item.Name);
                    var migrated = false;
                    if (File.Exists(destinationFile))
                    {
                        if ((ulong)new FileInfo(destinationFile).Length == item.Size)
                            migrated = true;
                        else
                            skipped++;
                    }
                    else
                    {
                        CopyVerified(item.FilePath, destinationFile, item.Size);
                        migrated = true;
                    }

                    if (migrated)
                    {
                        moved++;
                        if (deleteOriginal && !TryDelete(item.FilePath))
                            originalsKept++;
                        else if (deleteOriginal && item.RelativeFolder.Length > 0)
                            touched.Add(item.RelativeFolder);
                    }
                }
                catch
                {
                    failed++;
                }

                progress?.Report(++done);
            }

            foreach (var relative in touched.OrderByDescending(r => r.Length))
            {
                try
                {
                    var current = relative;
                    while (current.Length > 0)
                    {
                        var dirPath = Path.Combine(fromPath, current);
                        if (!Directory.Exists(dirPath) || Directory.EnumerateFileSystemEntries(dirPath).Any()) break;
                        Directory.Delete(dirPath);
                        current = Path.GetDirectoryName(current) ?? "";
                    }
                }
                catch
                {
                }
            }

            return new StorageMigrationResult(moved, skipped, failed, items.Count - done, originalsKept);
        }, ct);
    }

    private static void CopyVerified(string sourcePath, string destinationPath, ulong expectedSize)
    {
        var stagedPath = destinationPath + StagedSuffix;
        try
        {
            File.Copy(sourcePath, stagedPath, overwrite: true);
            if ((ulong)new FileInfo(stagedPath).Length != expectedSize)
                throw new IOException("Copied file size mismatch.");

            File.Move(stagedPath, destinationPath, overwrite: false);
        }
        catch
        {
            TryDelete(stagedPath);
            throw;
        }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static string FormatSize(double bytes)
    {
        return bytes switch
        {
            >= 1024d * 1024 * 1024 => $"{bytes / 1024 / 1024 / 1024:0.##} GB",
            >= 1024d * 1024 => $"{bytes / 1024 / 1024:0.#} MB",
            _ => $"{bytes / 1024:0} KB"
        };
    }

    public static async Task<string> GetCacheDirectoryAsync()
    {
        try
        {
            var custom = AppDepository.Resolve<PlaybackSettings>().CustomCacheDirectory;
            if (await FolderAccess.OpenPathAsync(custom).ConfigureAwait(false) is { } folder) return folder;
        }
        catch
        {
        }

        var path = AppData.AppData.Current.GetRootPath(AppDataArea.Cache);
        Directory.CreateDirectory(path);
        return path;
    }

    public static async Task ClearAudioCacheAsync()
    {
        var root = await GetCacheDirectoryAsync().ConfigureAwait(false);
        if (!Directory.Exists(root)) return;

        foreach (var file in Directory.EnumerateFiles(root))
            if (IsCacheAudioFile(Path.GetFileName(file)))
                TryDelete(file);
    }

    public static async Task<ulong> GetCacheUsageAsync()
    {
        var root = await GetCacheDirectoryAsync().ConfigureAwait(false);
        ulong total = 0;
        foreach (var item in await CollectCacheAsync(root).ConfigureAwait(false)) total += item.Size;
        return total;
    }

    public static void ScheduleTrim(TimeSpan? delay = null)
    {
        var wait = delay ?? TimeSpan.FromSeconds(5);
        var sinceLast = DateTime.UtcNow - _lastTrim;
        if (sinceLast < TimeSpan.FromMinutes(1)) wait = TimeSpan.FromMinutes(1) - sinceLast;
        TrimWork.Schedule(wait, TrimCacheAsync, "trim storage cache");
    }

    public static Task StopAsync() => TrimWork.StopAsync();

    public static void Resume() => TrimWork.Resume();

    public static async Task TrimCacheAsync(CancellationToken token = default)
    {
        if (!await _trimLock.WaitAsync(0, token).ConfigureAwait(false)) return;
        try
        {
            _lastTrim = DateTime.UtcNow;
            var limit = (ulong)(AppDepository.Resolve<PlaybackSettings>().CacheLimitGB * 1024 * 1024 * 1024);
            if (limit == 0) return;
            var root = await GetCacheDirectoryAsync().ConfigureAwait(false);
            var items = await CollectCacheAsync(root, ct: token).ConfigureAwait(false);
            ulong total = 0;
            foreach (var item in items) total += item.Size;
            if (total <= limit) return;
            var target = limit / 10 * 9;
            foreach (var item in items.OrderBy(i => i.Modified))
            {
                token.ThrowIfCancellationRequested();
                if (total <= target) break;
                if (TryDelete(item.FilePath))
                    total -= item.Size;
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch
        {
        }
        finally
        {
            _trimLock.Release();
        }
    }
}
