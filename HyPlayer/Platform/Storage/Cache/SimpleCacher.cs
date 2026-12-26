#nullable enable
using System;
using System.Collections.Concurrent;
using System.IO;
using System.Runtime.ExceptionServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Domain.Settings;
using HyPlayer.Platform.Serialization;

namespace HyPlayer.Platform.Storage.Cache;

public static class SimpleCacher
{
    private static string? _cacheFolderPath;
    private static int _folderVersion;
    private static readonly object _folderSync = new();
    private static readonly SemaphoreSlim _initializeLock = new(1, 1);
    private static readonly ConcurrentDictionary<Type, bool> _jsonSupportedTypes = new();

    public static async Task InitializeAsync()
    {
        await GetFolderPathAsync().ConfigureAwait(false);
    }

    public static void Reset()
    {
        lock (_folderSync)
        {
            _folderVersion++;
            _cacheFolderPath = null;
        }
    }

    private static async Task<string> GetFolderPathAsync()
    {
        if (_cacheFolderPath is { } current) return current;

        await _initializeLock.WaitAsync().ConfigureAwait(false);
        try
        {
            int version;
            lock (_folderSync)
            {
                if (_cacheFolderPath is { } initialized) return initialized;
                version = _folderVersion;
            }

            var folder = await StorageMaintenance.GetCacheDirectoryAsync().ConfigureAwait(false);
            Directory.CreateDirectory(folder);
            lock (_folderSync)
            {
                if (version == _folderVersion) _cacheFolderPath = folder;
            }

            return folder;
        }
        finally
        {
            _initializeLock.Release();
        }
    }

    public static async Task<T?> GetOrCreateCacheAsync<T>(CacheType cacheType, string id, Func<Task<T?>> creator,
        TimeSpan? expiration = null, bool forceRefresh = false, bool forceUseCache = false,
        CancellationToken cancellationToken = default) where T : class
    {
        if (!Ioc.Default.GetRequiredService<ApiSettings>().EnableApiCache) return await creator();

        var type = cacheType.ToString();

        string dir;
        try
        {
            dir = Path.Combine(await GetFolderPathAsync().ConfigureAwait(false), type);
            Directory.CreateDirectory(dir);
        }
        catch
        {
            Reset();
            return await creator();
        }

        cancellationToken.ThrowIfCancellationRequested();
        restart:
        var filePath = Path.Combine(dir, $"{id}.cache");
        var hasCache = false;
        var supportsJsonCache = SupportsJsonCache<T>();
        if (supportsJsonCache && File.Exists(filePath) && !forceRefresh)
        {
            hasCache = true;
            var modified = new DateTimeOffset(File.GetLastWriteTimeUtc(filePath), TimeSpan.Zero);
            cancellationToken.ThrowIfCancellationRequested();
            if (forceUseCache || !expiration.HasValue || DateTimeOffset.UtcNow - modified < expiration.Value)
            {
                try
                {
                    await using var stream = File.OpenRead(filePath);
                    var rst = await JsonSerializer.DeserializeAsync<T>(
                        stream,
                        JsonDefaults.TypeInfo<T>(),
                        cancellationToken).ConfigureAwait(false);
                    return rst;
                }
                catch (NotSupportedException)
                {
                    _jsonSupportedTypes[typeof(T)] = false;
                    supportsJsonCache = false;
                    if (forceUseCache)
                        return default;
                }
                catch
                {
                    if (forceUseCache)
                        return default;
                }
            }
        }

        T? data = default;
        try
        {
            data = await creator();
            cancellationToken.ThrowIfCancellationRequested();
        }
        catch
        {
            if (hasCache)
            {
                forceUseCache = true;
                goto restart;
            }
        }

        if (data == null) return default;
        if (!supportsJsonCache) return data;

        var tempPath = $"{filePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            await using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                await JsonSerializer.SerializeAsync(stream, data, JsonDefaults.TypeInfo<T>(), cancellationToken)
                    .ConfigureAwait(false);
            }

            File.Move(tempPath, filePath, overwrite: true);
        }
        catch (NotSupportedException)
        {
            _jsonSupportedTypes[typeof(T)] = false;
            TryDeleteFile(tempPath);
        }
        catch
        {
            TryDeleteFile(tempPath);
        }

        return data;
    }

    public static async Task<T?> GetOrCreateCacheOrThrowAsync<T>(CacheType cacheType, string id,
        Func<Task<T?>> creator, TimeSpan? expiration = null, CancellationToken cancellationToken = default)
        where T : class
    {
        ExceptionDispatchInfo? failure = null;
        var result = await GetOrCreateCacheAsync(cacheType, id, async () =>
        {
            try
            {
                return await creator();
            }
            catch (Exception exception)
            {
                failure = ExceptionDispatchInfo.Capture(exception);
                throw;
            }
        }, expiration, cancellationToken: cancellationToken);
        if (result is null)
            failure?.Throw();

        return result;
    }

    private static bool SupportsJsonCache<T>() where T : class
    {
        return _jsonSupportedTypes.GetOrAdd(typeof(T), static type =>
        {
            try
            {
                return JsonDefaults.Options.TypeInfoResolver?.GetTypeInfo(type, JsonDefaults.Options) is not null;
            }
            catch (NotSupportedException)
            {
                return false;
            }
        });
    }

    public static async Task ResetCacheAsync(CacheType type, string id, bool isPrefix = false)
    {
        var dir = Path.Combine(await GetFolderPathAsync().ConfigureAwait(false), type.ToString());
        if (!Directory.Exists(dir)) return;

        foreach (var path in Directory.EnumerateFiles(dir))
        {
            var name = Path.GetFileName(path);
            if ((isPrefix && name.StartsWith(id, StringComparison.Ordinal))
                || (!isPrefix && name == $"{id}.cache"))
            {
                TryDeleteFile(path);
            }
        }
    }

    public static async Task ClearCacheAsync(CacheType type)
    {
        var dir = Path.Combine(await GetFolderPathAsync().ConfigureAwait(false), type.ToString());
        if (!Directory.Exists(dir)) return;

        foreach (var path in Directory.EnumerateFiles(dir))
            TryDeleteFile(path);
    }

    public static async Task ClearAllCacheAsync()
    {
        var root = await GetFolderPathAsync().ConfigureAwait(false);
        if (!Directory.Exists(root)) return;

        foreach (var dir in Directory.EnumerateDirectories(root))
        {
            var name = Path.GetFileName(dir);
            if (StorageMaintenance.IsCacheFolderName(name))
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch
                {
                }
            }
        }
    }

    private static void TryDeleteFile(string path)
    {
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

public enum CacheType
{
    Unspecified,
    Comments,
    SongUrl,
    HyLyricInfo,
    LyricApi,
    SongDetail,
    AlbumInfo,
    PlaylistTracks,
    PlaylistDetail,
    PlaylistTracksDetail,
    AlbumDynamic,
    ArtistDetail,
    ArtistSongsDetial,
    ArtistTopSongsDetail,
    ArtistAlbumsList,
    Login,
    Toplist,
    UserDetail,
    UserPlaylist,
    RadioPrograms,
    RadioInfo,
    DynamicCover
}
