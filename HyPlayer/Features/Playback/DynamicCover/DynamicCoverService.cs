#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using HyPlayer.Application.Threading;
using HyPlayer.Domain;
using HyPlayer.Platform.Storage.Cache;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Features.Playback.DynamicCover;

public sealed record DynamicCoverVideo(string FilePath, string? PreviewImageUrl, DynamicCoverSource Source);

public interface IDynamicCoverService
{
    AppleMusicCoverStatus AppleMusicStatus { get; }
    Task<DynamicCoverVideo?> ResolveAsync(SingleSongBase song, DynamicCoverSource source, CancellationToken ct,
        bool forceRefresh = false);
    Task<byte[]?> CreatePosterAsync(DynamicCoverVideo video, CancellationToken ct);
    Task CheckAppleMusicAsync(CancellationToken ct = default);
    Task ClearCacheAsync();
}

internal sealed class DynamicCoverService : IDynamicCoverService
{
    private const int MaxCachedVideos = 20;
    private const int MaxVideoEdge = 1080;
    private static readonly TimeSpan AppleMusicRetryDelay = TimeSpan.FromMinutes(5);
    private static readonly (string Storefront, string Language)[] Storefronts = [("cn", "zh-Hans-CN"), ("us", "en-US")];

    private readonly IDynamicCoverProvidable _netease;
    private readonly IUIThreadDispatcher _ui;
    private readonly HttpClient _http;
    private readonly AppleMusicCatalog _appleMusic;
    private readonly object _sync = new();
    private readonly Dictionary<string, DynamicCoverVideo?> _resolved = new();
    private readonly LinkedList<string> _videoOrder = new();
    private readonly SemaphoreSlim _folderGate = new(1, 1);
    private long _appleMusicFailedAtTicks;
    private int _cacheVersion;

    public DynamicCoverService(IDynamicCoverProvidable netease, IUIThreadDispatcher ui)
    {
        _netease = netease;
        _ui = ui;
        _http = new HttpClient(new HttpClientHandler
        {
            UseCookies = false,
            AutomaticDecompression = DecompressionMethods.All
        })
        {
            Timeout = TimeSpan.FromSeconds(30)
        };
        _http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent",
            "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
        _appleMusic = new AppleMusicCatalog(_http);
    }

    public AppleMusicCoverStatus AppleMusicStatus { get; } = new();

    public async Task<DynamicCoverVideo?> ResolveAsync(SingleSongBase song, DynamicCoverSource source, CancellationToken ct,
        bool forceRefresh = false)
    {
        if (song.ProviderId != "ncm" || string.IsNullOrEmpty(song.ActualId)) return null;
        DynamicCoverSource[] order = source switch
        {
            DynamicCoverSource.AppleMusic => [DynamicCoverSource.AppleMusic],
            DynamicCoverSource.Netease => [DynamicCoverSource.Netease],
            _ => [DynamicCoverSource.AppleMusic, DynamicCoverSource.Netease]
        };
        string Key(DynamicCoverSource candidate) =>
            (candidate == DynamicCoverSource.AppleMusic ? "am:" : "ncm:") + song.ActualId;

        if (forceRefresh)
        {
            foreach (var candidate in order)
            {
                var key = Key(candidate);
                DynamicCoverVideo? known;
                lock (_sync) _resolved.TryGetValue(key, out known);
                if (known is null) continue;
                if (IsUsable(known.FilePath)) return known;
                lock (_sync)
                {
                    if (!_resolved.TryGetValue(key, out var current) || !ReferenceEquals(current, known)) continue;
                    _resolved.Remove(key);
                    _videoOrder.Remove(key);
                }
            }
        }

        foreach (var candidate in order)
        {
            var key = Key(candidate);
            lock (_sync)
            {
                if (!forceRefresh && _resolved.TryGetValue(key, out var known))
                {
                    if (known is not null) return known;
                    continue;
                }
            }

            var version = Volatile.Read(ref _cacheVersion);
            var (found, video) = candidate == DynamicCoverSource.AppleMusic
                ? await ResolveAppleMusicAsync(song, ct).ConfigureAwait(false)
                : await ResolveNeteaseAsync(song, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();
            if (!found) continue;
            foreach (var evicted in Remember(key, video, version))
                TryDelete(evicted);
            if (video is not null) return video;
        }

        return null;
    }

    public async Task<byte[]?> CreatePosterAsync(DynamicCoverVideo video, CancellationToken ct)
    {
        try
        {
            var poster = await ExtractFirstFrameWithFfmpegAsync(video.FilePath, ct).ConfigureAwait(false);
            if (poster is { Length: > 0 }) return poster;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Debug.WriteLine($"Dynamic cover first frame failed: {ex.Message}");
        }

        if (string.IsNullOrEmpty(video.PreviewImageUrl)) return null;
        try
        {
            return await _http.GetByteArrayAsync(video.PreviewImageUrl, ct).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            Debug.WriteLine($"Dynamic cover preview download failed: {ex.Message}");
            return null;
        }
    }

    private static async Task<byte[]?> ExtractFirstFrameWithFfmpegAsync(string filePath, CancellationToken ct)
    {
        if (!File.Exists(filePath)) return null;
        var psi = new ProcessStartInfo
        {
            FileName = "ffmpeg",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.ArgumentList.Add("-v");
        psi.ArgumentList.Add("error");
        psi.ArgumentList.Add("-i");
        psi.ArgumentList.Add(filePath);
        psi.ArgumentList.Add("-frames:v");
        psi.ArgumentList.Add("1");
        psi.ArgumentList.Add("-f");
        psi.ArgumentList.Add("image2pipe");
        psi.ArgumentList.Add("-vcodec");
        psi.ArgumentList.Add("mjpeg");
        psi.ArgumentList.Add("-");

        using var process = Process.Start(psi);
        if (process is null) return null;
        using var ms = new MemoryStream();
        await process.StandardOutput.BaseStream.CopyToAsync(ms, ct).ConfigureAwait(false);
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        return process.ExitCode == 0 && ms.Length > 0 ? ms.ToArray() : null;
    }

    public async Task CheckAppleMusicAsync(CancellationToken ct = default)
    {
        try
        {
            await _appleMusic.EnsureTokenAsync(ct).ConfigureAwait(false);
            await _appleMusic.SearchSongsAsync("cn", "zh-Hans-CN", "love", ct).ConfigureAwait(false);
            await MarkAppleMusicAsync(null).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await MarkAppleMusicAsync(ReasonOf(ex)).ConfigureAwait(false);
        }
    }

    public async Task ClearCacheAsync()
    {
        lock (_sync)
        {
            _cacheVersion++;
            _resolved.Clear();
            _videoOrder.Clear();
        }

        await _folderGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var folder = await GetFolderAsync().ConfigureAwait(false);
            if (Directory.Exists(folder))
            {
                foreach (var file in Directory.GetFiles(folder))
                    TryDelete(file);
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Dynamic cover cache cleanup failed: {ex.Message}");
        }
        finally
        {
            _folderGate.Release();
        }
    }

    private async Task<(bool Found, DynamicCoverVideo? Video)> ResolveAppleMusicAsync(SingleSongBase song, CancellationToken ct)
    {
        if (!AppleMusicStatus.IsAvailable &&
            DateTimeOffset.UtcNow.UtcTicks - Volatile.Read(ref _appleMusicFailedAtTicks) < AppleMusicRetryDelay.Ticks)
            return (false, null);
        var query = new DynamicCoverQuery(
            song.Name,
            song.CreatorList ?? [],
            song.Album?.Name ?? string.Empty,
            song.Duration);
        var term = $"{song.Name} {query.Artists.FirstOrDefault()}".Trim();
        try
        {
            foreach (var (storefront, language) in Storefronts)
            {
                var songs = await _appleMusic.SearchSongsAsync(storefront, language, term, ct).ConfigureAwait(false);
                var matched = AppleMusicMatcher.PickSong(query, songs);
                if (matched?.Isrc is not { Length: > 0 } isrc) continue;
                var albums = await _appleMusic.GetAlbumsByIsrcAsync(storefront, language, isrc, ct).ConfigureAwait(false);
                var album = AppleMusicMatcher.PickAlbum(query, albums, matched.AlbumName);
                if (album?.VideoUrl is not { } videoUrl) continue;
                var file = await DownloadHlsAsync(new Uri(videoUrl), $"am_{album.Id}.mp4", ct).ConfigureAwait(false);
                await MarkAppleMusicAsync(null).ConfigureAwait(false);
                if (file is null) return (false, null);
                return (true, new DynamicCoverVideo(file, PreviewUrl(album.PreviewUrl), DynamicCoverSource.AppleMusic));
            }

            await MarkAppleMusicAsync(null).ConfigureAwait(false);
            return (true, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            await MarkAppleMusicAsync(ReasonOf(ex)).ConfigureAwait(false);
            return (false, null);
        }
    }

    private async Task<(bool Found, DynamicCoverVideo? Video)> ResolveNeteaseAsync(SingleSongBase song, CancellationToken ct)
    {
        Uri? url;
        try
        {
            url = await _netease.GetDynamicCoverAsync(song.ActualId!, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"NetEase dynamic cover request failed: {ex.Message}");
            return (false, null);
        }

        if (url is null) return (true, null);
        try
        {
            var file = await DownloadFilesAsync([url], $"ncm_{song.ActualId}.mp4", ct).ConfigureAwait(false);
            return file is null ? (false, null) : (true, new DynamicCoverVideo(file, null, DynamicCoverSource.Netease));
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException ||
                                   ex is OperationCanceledException && !ct.IsCancellationRequested)
        {
            Debug.WriteLine($"NetEase dynamic cover download failed: {ex.Message}");
            return (false, null);
        }
    }

    private async Task<string?> DownloadHlsAsync(Uri master, string fileName, CancellationToken ct)
    {
        var variants = HlsPlaylist.ParseVariants(await _http.GetStringAsync(master, ct).ConfigureAwait(false), master);
        var variant = HlsPlaylist.SelectVariant(variants, MaxVideoEdge);
        if (variant is null) return null;
        var files = HlsPlaylist.ParseMediaFiles(
            await _http.GetStringAsync(variant.Uri, ct).ConfigureAwait(false),
            variant.Uri);
        return files.Count == 0 ? null : await DownloadFilesAsync(files, fileName, ct).ConfigureAwait(false);
    }

    private static bool IsUsable(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists && info.Length > 0;
        }
        catch
        {
            return false;
        }
    }

    private async Task<string?> DownloadFilesAsync(IReadOnlyList<Uri> parts, string fileName, CancellationToken ct)
    {
        await _folderGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var folder = await GetFolderAsync().ConfigureAwait(false);
            Directory.CreateDirectory(folder);
            var targetPath = Path.Combine(folder, fileName);
            if (IsUsable(targetPath)) return targetPath;

            var tempPath = targetPath + ".part";
            try
            {
                await using (var output = File.Create(tempPath))
                {
                    foreach (var part in parts)
                    {
                        using var response = await _http
                            .GetAsync(part, HttpCompletionOption.ResponseHeadersRead, ct)
                            .ConfigureAwait(false);
                        response.EnsureSuccessStatusCode();
                        await using var input = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                        await input.CopyToAsync(output, ct).ConfigureAwait(false);
                    }
                }

                ct.ThrowIfCancellationRequested();
                File.Move(tempPath, targetPath, overwrite: true);
                return targetPath;
            }
            catch
            {
                TryDelete(tempPath);
                throw;
            }
        }
        finally
        {
            _folderGate.Release();
        }
    }

    private List<string> Remember(string key, DynamicCoverVideo? video, int version)
    {
        List<string> evicted = [];
        lock (_sync)
        {
            if (version != _cacheVersion) return evicted;
            _resolved[key] = video;
            if (video is null) return evicted;
            _videoOrder.Remove(key);
            _videoOrder.AddLast(key);
            while (_videoOrder.Count > MaxCachedVideos && _videoOrder.First is { } oldest)
            {
                _videoOrder.RemoveFirst();
                if (_resolved.Remove(oldest.Value, out var stale) && stale is not null &&
                    _resolved.Values.All(other => other?.FilePath != stale.FilePath))
                    evicted.Add(stale.FilePath);
            }
        }

        return evicted;
    }

    private async Task MarkAppleMusicAsync(string? failureReason)
    {
        if (failureReason is not null) Volatile.Write(ref _appleMusicFailedAtTicks, DateTimeOffset.UtcNow.UtcTicks);
        await _ui.TryRunAsync(() =>
        {
            if (failureReason is null) AppleMusicStatus.MarkAvailable();
            else AppleMusicStatus.MarkUnavailable(failureReason);
        }).ConfigureAwait(false);
    }

    private static string ReasonOf(Exception ex) =>
        ex switch
        {
            AppleMusicUnavailableException unavailable => unavailable.Reason,
            HttpRequestException or OperationCanceledException => "请求失败",
            _ => "其他原因"
        };

    private static string? PreviewUrl(string? template) =>
        template?.Replace("{w}", "1080").Replace("{h}", "1080").Replace("{f}", "jpg");

    private static async Task<string> GetFolderAsync()
    {
        var root = await StorageMaintenance.GetCacheDirectoryAsync().ConfigureAwait(false);
        return Path.Combine(root, nameof(CacheType.DynamicCover));
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Dynamic cover file delete failed: {ex.Message}");
        }
    }
}
