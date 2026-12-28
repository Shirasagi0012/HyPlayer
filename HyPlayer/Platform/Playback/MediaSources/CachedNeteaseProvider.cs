using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Domain.Settings;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Platform.Storage.Cache;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.UWP.Chopin.Abstractions.Models;

namespace HyPlayer.Platform.Playback.MediaSources;

public sealed class CachedNeteaseProvider : IMediaSourceProvider, IMediaPrefetchProvider, IMediaTransferProvider,
    IMediaOfflineProvider
{
    public const string ProviderId = "nca";
    private const string CacheFileNameFormat = "{0}.{1}";
    private static readonly string[] _offlineExtensions = ["flac", "mp3", "m4a", "ogg", "mp4"];

    private readonly HttpClient _httpClient;
    private readonly IBackgroundTaskRunner _taskRunner;
    private readonly PlaybackSettings _playbackSettings;
    private readonly ConcurrentDictionary<string, CancellationTokenSource> _transfers = new();

    public CachedNeteaseProvider(
        HttpClient httpClient,
        IBackgroundTaskRunner taskRunner,
        PlaybackSettings playbackSettings)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _taskRunner = taskRunner ?? throw new ArgumentNullException(nameof(taskRunner));
        _playbackSettings = playbackSettings ?? throw new ArgumentNullException(nameof(playbackSettings));
    }

    public string Id => ProviderId;

    public async Task<PlaybackMediaSource?> CreateAsync(SingleSongBase song, MusicResourceBase resource, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var cachedPath = await GetCacheFilePathAsync(song, resource, ct).ConfigureAwait(false);
        if (cachedPath is not null)
            return PlaybackMediaSource.FromFile(cachedPath);

        if (resource.Uri is not { } playUri)
            return null;

        if (OperatingSystem.IsAndroid())
            return PlaybackMediaSource.FromMemory(await _httpClient.GetByteArrayAsync(playUri, ct).ConfigureAwait(false));

        if (_playbackSettings.EnableCache)
            StartBackgroundCache(song, resource, playUri);

        return PlaybackMediaSource.FromUri(playUri);
    }

    public async Task PrefetchAsync(SingleSongBase song, MusicResourceBase resource, CancellationToken ct)
    {
        if (!_playbackSettings.EnableCache || resource.Uri is not { } playUri)
            return;
        if (await GetCacheFilePathAsync(song, resource, ct).ConfigureAwait(false) is not null)
            return;

        StartBackgroundCache(song, resource, playUri);
    }

    public bool IsTransferring(SingleSongBase song)
    {
        var id = NeteaseTrack.IdOf(song);
        return !string.IsNullOrEmpty(id) && _transfers.ContainsKey(id);
    }

    public void CancelTransfersExcept(SingleSongBase keep)
    {
        var keepId = NeteaseTrack.IdOf(keep);
        foreach (var pair in _transfers)
        {
            if (pair.Key == keepId)
                continue;

            try
            {
                pair.Value.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }

    public async Task<bool> IsCachedAsync(SingleSongBase song, MusicResourceBase resource, CancellationToken ct)
    {
        var id = NeteaseTrack.IdOf(song);
        return (string.IsNullOrEmpty(id) || !_transfers.ContainsKey(id))
               && await GetCacheFilePathAsync(song, resource, ct).ConfigureAwait(false) is not null;
    }

    public Task<string?> FindCachedFilePathAsync(SingleSongBase song, MusicResourceBase resource, CancellationToken ct)
    {
        return GetCacheFilePathAsync(song, resource, ct);
    }

    public async Task<string?> FindOfflineFilePathAsync(SingleSongBase song)
    {
        try
        {
            var id = NeteaseTrack.IdOf(song);
            if (string.IsNullOrEmpty(id) || _transfers.ContainsKey(id))
                return null;

            var cacheDir = await StorageMaintenance.GetCacheDirectoryAsync().ConfigureAwait(false);
            foreach (var extension in _offlineExtensions)
            {
                var path = Path.Combine(cacheDir, string.Format(CacheFileNameFormat, id, extension));
                var info = new FileInfo(path);
                if (info.Exists && info.Length > 0)
                    return info.FullName;
            }
        }
        catch
        {
        }

        return null;
    }

    private void StartBackgroundCache(SingleSongBase song, MusicResourceBase resource, Uri playUri)
    {
        var id = NeteaseTrack.IdOf(song);
        if (string.IsNullOrEmpty(id))
            return;

        var cts = new CancellationTokenSource();
        if (!_transfers.TryAdd(id, cts))
        {
            cts.Dispose();
            return;
        }

        _taskRunner.Forget(
            DownloadToCacheAsync(id, resource, playUri, cts),
            "download and cache NetEase media");
    }

    private async Task DownloadToCacheAsync(string id, MusicResourceBase resource, Uri playUri, CancellationTokenSource cts)
    {
        string? tempPath = null;
        try
        {
            var cacheDir = await StorageMaintenance.GetCacheDirectoryAsync().ConfigureAwait(false);
            Directory.CreateDirectory(cacheDir);
            var targetPath = Path.Combine(cacheDir, string.Format(CacheFileNameFormat, id, GetExtension(resource)));
            tempPath = $"{targetPath}.{Guid.NewGuid():N}.part";

            using var response = await _httpClient
                .GetAsync(playUri, HttpCompletionOption.ResponseHeadersRead, cts.Token)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            await using var input = await response.Content.ReadAsStreamAsync(cts.Token).ConfigureAwait(false);
            await using (var output = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, true))
            {
                await input.CopyToAsync(output, cts.Token).ConfigureAwait(false);
            }

            File.Move(tempPath, targetPath, overwrite: true);
            tempPath = null;
            StorageMaintenance.ScheduleTrim();
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Cache download failed for {id}: {ex.Message}");
        }
        finally
        {
            if (tempPath is not null)
            {
                try
                {
                    if (File.Exists(tempPath))
                        File.Delete(tempPath);
                }
                catch
                {
                }
            }

            _transfers.TryRemove(new KeyValuePair<string, CancellationTokenSource>(id, cts));
            cts.Dispose();
        }
    }

    private static string GetExtension(MusicResourceBase resource)
    {
        return string.IsNullOrWhiteSpace(resource.ExtensionName)
            ? "mp3"
            : resource.ExtensionName.TrimStart('.').ToLowerInvariant();
    }

    private async Task<string?> GetCacheFilePathAsync(
        SingleSongBase song,
        MusicResourceBase resource,
        CancellationToken ct)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            var id = NeteaseTrack.IdOf(song);
            if (string.IsNullOrEmpty(id) || _transfers.ContainsKey(id))
                return null;

            var cacheDir = await StorageMaintenance.GetCacheDirectoryAsync().ConfigureAwait(false);
            var path = Path.Combine(cacheDir, string.Format(CacheFileNameFormat, id, GetExtension(resource)));
            var info = new FileInfo(path);
            if (!info.Exists)
                return null;

            var expectedSize = resource is NeteaseMusicResource neteaseResource ? neteaseResource.Size : 0;
            if ((expectedSize > 0 && info.Length == expectedSize) || (expectedSize <= 0 && info.Length > 0))
                return info.FullName;

            info.Delete();
            return null;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch
        {
            return null;
        }
    }
}
