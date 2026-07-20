#nullable enable
using CommunityToolkit.Mvvm.DependencyInjection;
using System;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace HyPlayer.Classes;

public static class SimpleCacher
{
    private static string? cacheFolder;


    public static Task InitializeAsync()
    {
        cacheFolder ??= Path.GetFullPath(Ioc.Default.GetRequiredService<Setting>()!.cacheDir);
        Directory.CreateDirectory(cacheFolder);
        return Task.CompletedTask;
    }

    public static async Task<T?> GetOrCreateCacheAsync<T>(CacheType cacheType, string id, Func<Task<T?>> creator, TimeSpan? expiration = null, bool forceRefresh = false, bool forceUseCache = false, CancellationToken cancellationToken = default) where T : class
    {
        if (!Ioc.Default.GetRequiredService<Setting>()!.enableApiCache)
        {
            return await creator();
        }

        if (cacheFolder == null)
        {
            await InitializeAsync();
        }
        var type = cacheType.ToString();

        // create new type dir
        var dir = Path.Combine(cacheFolder!, type);
        Directory.CreateDirectory(dir);
        cancellationToken.ThrowIfCancellationRequested();
    restart:
        var fileName = $"{id}.cache";
        var filePath = Path.Combine(dir, fileName);
        bool hasCache = false;
        if (File.Exists(filePath) && !forceRefresh)
        {
            hasCache = true;
            // Check for expiration
            cancellationToken.ThrowIfCancellationRequested();
            if (forceUseCache || !expiration.HasValue ||
                DateTimeOffset.UtcNow - File.GetLastWriteTimeUtc(filePath) < expiration.Value)
            {
                // Cache is still valid, read from it
                var content = await File.ReadAllTextAsync(filePath, cancellationToken);
                if (content.Length == 0)
                {
                    return default;
                }
                try
                {
                    var rst = JsonSerializer.Deserialize<T>(content, JsonDefaults.Options);
                    return rst;
                }
                catch
                {
                    if (forceUseCache)
                        return default;
                }

            }
        }

        // Cache is either not found or expired, create a new one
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
                // If we had a cache but the creator failed, use the existing cache
                forceUseCache = true;
                goto restart;
            }
        }
        if (data == null)
        {
            return default;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var json = JsonSerializer.Serialize(data, JsonDefaults.Options);
            await File.WriteAllTextAsync(filePath, json, cancellationToken);
        }
        catch
        {
            //ignore
        }




        return data;
    }

    public static Task ResetCacheAsync(CacheType type, string id, bool isPrefix = false)
    {
        if (cacheFolder == null)
        {
            throw new InvalidOperationException("Cache folder is not initialized. Call InitializeAsync first.");
        }

        var dir = Path.Combine(cacheFolder, type.ToString());
        if (!Directory.Exists(dir))
            return Task.CompletedTask;

        foreach (var filePath in Directory.EnumerateFiles(dir))
        {
            var fileName = Path.GetFileName(filePath);
            if (isPrefix && fileName.StartsWith(id, StringComparison.Ordinal))
            {
                File.Delete(filePath);
            }
            else if (!isPrefix && fileName == $"{id}.cache")
            {
                File.Delete(filePath);
            }
        }

        return Task.CompletedTask;
    }

    public static Task ClearCacheAsync(CacheType type)
    {
        if (cacheFolder == null)
        {
            throw new InvalidOperationException("Cache folder is not initialized. Call InitializeAsync first.");
        }

        var dir = Path.Combine(cacheFolder, type.ToString());
        if (!Directory.Exists(dir))
            return Task.CompletedTask;

        foreach (var filePath in Directory.EnumerateFiles(dir))
        {
            File.Delete(filePath);
        }

        return Task.CompletedTask;
    }

    public static Task ClearAllCacheAsync()
    {
        if (cacheFolder == null)
        {
            throw new InvalidOperationException("Cache folder is not initialized. Call InitializeAsync first.");
        }

        if (!Directory.Exists(cacheFolder))
            return Task.CompletedTask;

        foreach (var directoryPath in Directory.EnumerateDirectories(cacheFolder))
        {
            Directory.Delete(directoryPath, recursive: true);
        }

        return Task.CompletedTask;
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

}
