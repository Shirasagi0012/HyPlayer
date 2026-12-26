#region

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using HyPlayer.Application.Diagnostics;
using HyPlayer.Application.Notifications;
using HyPlayer.Application.Threading;
using HyPlayer.Domain;
using HyPlayer.Domain.Lyrics;
using HyPlayer.Domain.Settings;
using HyPlayer.NeteaseProvider.LocalMusic;
using HyPlayer.NeteaseProvider.Models;
using HyPlayer.Platform.Downloads;
using HyPlayer.Platform.Playback.MediaSources;
using HyPlayer.Platform.Storage.Audio;
using HyPlayer.PlayCore.Abstraction.Interfaces.ProvidableItem;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.PlayCore.Abstraction.Models.Lyric;
using HyPlayer.PlayCore.Abstraction.Models.Resources;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using TagLib;
using File = System.IO.File;

#endregion

namespace HyPlayer.Features.Downloads.Services;

public sealed partial class DownloadObject : ObservableObject
{
    public enum DownloadStatus
    {
        Queueing,
        Downloading,
        Finished,
        Paused,
        Error,
        Processing
    }

    private readonly IDiagnosticsStateService _diagnostics;
    private readonly string? _downloadAlbumId;
    private readonly string[] _downloadArtistNames;
    private readonly string? _downloadCdName;
    private readonly int _downloadOrder;
    private readonly string _downloadSongId;
    private readonly int _downloadTrackId;
    private readonly HttpClient _httpClient;
    private readonly ILyricProvidable _lyricProvider;
    private readonly IReadOnlyList<IMusicResourceProvidable> _musicResourceProviders;
    private readonly INotificationService _notification;
    private readonly SingleSongBase _providerSong;
    private readonly IResourceQualityTagProvidable _qualityTagProvider;
    private readonly NeteaseSongUrlResolver? _urlResolver;
    private readonly DownloadSettings _downloadSettings;
    private readonly ApiSettings _apiSettings;
    private readonly LyricSettings _lyricSettings;
    private readonly IUIThreadDispatcher _uiThreadDispatcher;
    private int _downloadBitrate;
    private string _downloadFormat = string.Empty;
    private string _fileName = string.Empty;
    private ulong _hadSize;
    private bool _hasError;
    private bool _hasPaused;
    private string _message = string.Empty;
    private int _progress;
    private long _lastProgressTimestamp;
    private int _progressDispatchPending;
    private int _startInProgress;
    private volatile bool _removed;
    private int _status;
    private bool _transferCompleted;
    private bool _processingFailed;
    private readonly CancellationTokenSource _downloadCancellation = new();
    private ulong _totalSize;

    public DownloadObject(
        SingleSongBase song,
        INotificationService notification,
        IUIThreadDispatcher uiThreadDispatcher,
        DownloadSettings downloadSettings,
        ApiSettings apiSettings,
        LyricSettings lyricSettings,
        HttpClient httpClient,
        ILyricProvidable lyricProvider,
        IEnumerable<IMusicResourceProvidable> musicResourceProviders,
        IResourceQualityTagProvidable qualityTagProvider,
        IDiagnosticsStateService diagnostics,
        NeteaseSongUrlResolver? urlResolver = null)
    {
        _notification = notification;
        _uiThreadDispatcher = uiThreadDispatcher;
        _downloadSettings = downloadSettings;
        _apiSettings = apiSettings;
        _lyricSettings = lyricSettings;
        _httpClient = httpClient;
        _lyricProvider = lyricProvider;
        _musicResourceProviders = musicResourceProviders?.ToList() ??
                                  throw new ArgumentNullException(nameof(musicResourceProviders));
        _qualityTagProvider = qualityTagProvider;
        _diagnostics = diagnostics;
        _urlResolver = urlResolver;
        _providerSong = song;
        AlbumName = song.Album?.Name ?? string.Empty;
        _downloadArtistNames = GetProviderArtistNames(song);
        SongName = song.Name ?? string.Empty;
        _downloadOrder = 0;
        var trackMetadata = song as IHasTrackMetadata;
        _downloadTrackId = trackMetadata?.TrackNumber ?? 0;
        _downloadCdName = trackMetadata?.DiscName;
        _downloadSongId = NeteaseTrack.IdOf(song) ?? string.Empty;
        _downloadAlbumId = string.IsNullOrWhiteSpace(song.Album?.ActualId)
            ? null
            : song.ProviderId + ":" + song.Album.ActualId;
        AlbumCover = null;
    }

    public string FileName
    {
        get => _fileName;
        set => SetProperty(ref _fileName, value);
    }

    public string FullPath { get; set; } = string.Empty;

    public SingleSongBase ProviderSong => _providerSong;

    public string SongName { get; }

    public string ArtistText => string.Join(';', _downloadArtistNames);

    public override string ToString()
    {
        return string.IsNullOrWhiteSpace(ArtistText) ? SongName : $"{SongName} - {ArtistText}";
    }

    public string AlbumName { get; }

    public string? AlbumCover { get; private set; }

    public ulong HadSize
    {
        get => _hadSize;
        set => SetProperty(ref _hadSize, value);
    }

    public int Progress
    {
        get => _progress;
        set => SetProperty(ref _progress, value);
    }

    public DownloadStatus Status
    {
        get => (DownloadStatus)Volatile.Read(ref _status);
        set => Volatile.Write(ref _status, (int)value);
    }

    public bool HasError
    {
        get => _hasError;
        set => SetProperty(ref _hasError, value);
    }

    public bool HasPaused
    {
        get => _hasPaused;
        set => SetProperty(ref _hasPaused, value);
    }

    public string Message
    {
        get => _message;
        set => SetProperty(ref _message, value);
    }

    public ulong TotalSize
    {
        get => _totalSize;
        set => SetProperty(ref _totalSize, value);
    }

    public void Pause()
    {
        if (Status == DownloadStatus.Processing) return;
        Status = DownloadStatus.Paused;
        _ = _uiThreadDispatcher.TryRunAsync(() =>
        {
            Message = "暂停中";
            HasPaused = true;
            HasError = false;
        });
    }

    public void Resume()
    {
        Queue();
    }

    public void Queue()
    {
        if (_removed || Status is DownloadStatus.Processing or DownloadStatus.Finished) return;
        Status = DownloadStatus.Queueing;
        _ = _uiThreadDispatcher.TryRunAsync(() =>
        {
            Message = "排队中";
            HasPaused = false;
            HasError = false;
        });
    }

    public void Retry()
    {
        Progress = 0;
        HadSize = 0;
        Queue();
    }

    public void Remove()
    {
        _removed = true;
        _downloadCancellation.Cancel();
        Status = DownloadStatus.Finished;
        _ = _uiThreadDispatcher.TryRunAsync(() =>
        {
            Message = "已移除";
            HasPaused = false;
        });
    }

    private void Wc_DownloadFileCompleted()
    {
        if (_removed) return;
        _transferCompleted = true;
        _processingFailed = false;
        Status = DownloadStatus.Processing;
        var task = Task.Run(async () =>
        {
            try
            {
                if (_lyricSettings.DownloadLyric && _providerSong is not NeteaseRadioProgram)
                    await DownloadLyric().ConfigureAwait(false);
                if (_downloadSettings.WriteDownloadFileInfo)
                    await WriteInfoToFile().ConfigureAwait(false);
                if (_processingFailed && !_removed)
                    Status = DownloadStatus.Error;
                else if (!_removed)
                {
                    if (_providerSong.ProviderId == "ncm")
                        await DownloadedTrackIndex.RecordAsync(_downloadSongId, FullPath).ConfigureAwait(false);
                    Status = DownloadStatus.Finished;
                    await _uiThreadDispatcher.TryRunAsync(() =>
                    {
                        Progress = 100;
                        Message = "下载完成";
                    });
                }
            }
            catch (Exception ex)
            {
                if (_removed) return;
                Status = DownloadStatus.Error;
                await _uiThreadDispatcher.TryRunAsync(() =>
                {
                    HasError = true;
                    HasPaused = true;
                    Message = "下载后处理错误: " + ex.Message;
                });
                _diagnostics.AddError("下载后处理错误: " + ex.Message);
            }
            finally
            {
                DownloadManager.CleanupCompletedWritingTasks();
            }
        });
        DownloadManager.RegisterWritingTask(task);
    }

    private Task WriteInfoToFile()
    {
        _ = _uiThreadDispatcher.TryRunAsync(() => Message = "正在写文件信息");
        return Task.Run(async () =>
        {
            try
            {
                var abstraction = new TagLib.File.LocalFileAbstraction(FullPath);
                using var file = TagLibHelper.Create(abstraction, "." + _downloadFormat);
                if (_downloadSettings.Write163Info)
                    The163KeyHelper.TrySetMusicInfo(file.Tag, NeteaseTrack.Of(_providerSong), _downloadBitrate, _downloadFormat);
                file.Tag.Album = AlbumName;
                file.Tag.Performers = _downloadArtistNames;
                file.Tag.Title = SongName;
                file.Tag.Track = (uint)(_downloadTrackId == -1 ? _downloadOrder + 1 : _downloadTrackId);

                var regexRet = DiscInfoRegex().Match(_downloadCdName ?? "01");
                file.Tag.Disc = regexRet.Success ? uint.Parse(regexRet.Value) : 1;

                if (!string.IsNullOrWhiteSpace(AlbumCover))
                {
                    Picture pic;
                    if (!string.IsNullOrWhiteSpace(_downloadAlbumId)
                        && DownloadManager.TryGetAlbumPicture(_downloadAlbumId, out var cachedPic))
                    {
                        pic = cachedPic;
                    }
                    else
                    {
                        using var responseMessage = await _httpClient.GetAsync(
                            new Uri(AlbumCover + "?param=" + StaticSource.PicSizeDownloadAlbumCover),
                            _downloadCancellation.Token).ConfigureAwait(false);
                        responseMessage.EnsureSuccessStatusCode();
                        var imageBytes = await responseMessage.Content.ReadAsByteArrayAsync(_downloadCancellation.Token)
                            .ConfigureAwait(false);
                        using var imageStream = new MemoryStream(imageBytes, writable: false);
                        pic = TagLibHelper.CreateCoverPicture(imageStream);
                    }

                    if (!string.IsNullOrWhiteSpace(_downloadAlbumId))
                        DownloadManager.CacheAlbumPicture(_downloadAlbumId, pic);

                    TagLibHelper.SetCover(file, pic);
                }

                file.Save();
            }
            catch (Exception ex)
            {
                if (_removed) return;
                _processingFailed = true;
                _ = _uiThreadDispatcher.TryRunAsync(() =>
                {
                    HasError = true;
                    HasPaused = true;
                    Progress = 100;
                    Message = "写入音乐信息时出现错误" + ex.Message;
                });
                _diagnostics.AddError("写入音乐信息时出现错误" + ex.Message);
                _notification.ShowException("写入信息错误", ex);
            }
        });
    }

    private Task DownloadLyric()
    {
        _ = _uiThreadDispatcher.TryRunAsync(() => Message = "下载歌词中");
        return Task.Run(async () =>
        {
            try
            {
                var lyrics = await _lyricProvider.GetLyricInfoAsync(_providerSong);
                var original = await GetLyricTextAsync(lyrics, LyricType.Original, false);
                if (string.IsNullOrWhiteSpace(original)) return;
                if (original == "[99:00.00]纯音乐，请欣赏") return;
                var lrc = Utils.ConvertPureLyric(original);
                var translation = await GetLyricTextAsync(lyrics, LyricType.Translation, false);
                if (_lyricSettings.DownloadTranslation && !string.IsNullOrWhiteSpace(translation))
                    Utils.ConvertTranslation(translation, lrc);
                var lrctxt = string.Join("\r\n", lrc.Select(t =>
                {
                    if (t.HaveTranslation && !string.IsNullOrWhiteSpace(t.Translation))
                        return "[" + t.LyricLine.StartTime.ToString(@"mm\:ss\.ff") + "]" + t.LyricLine.CurrentLyric +
                               " 「" + t.Translation + "」";
                    return "[" + t.LyricLine.StartTime.ToString(@"mm\:ss\.ff") + "]" + t.LyricLine.CurrentLyric;
                }));
                if (string.IsNullOrWhiteSpace(lrctxt)) return;
                var lrcPath = Path.ChangeExtension(FullPath, ".lrc");
                await File.WriteAllTextAsync(lrcPath, lrctxt, _downloadCancellation.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (_removed) return;
                _processingFailed = true;
                _ = _uiThreadDispatcher.TryRunAsync(() =>
                {
                    Message = "下载歌词错误: " + ex.Message;
                    HasError = true;
                    HasPaused = true;
                    Progress = 100;
                });
                _notification.ShowException("下载歌词错误", ex);
            }
        });
    }

    private static string GetSize(double size)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        const double mod = 1024.0;
        var i = 0;
        while (size >= mod && i < units.Length - 1)
        {
            size /= mod;
            i++;
        }

        return Math.Round(size, 2) + units[i];
    }

    private void ReportDownloadProgress(ulong received, ulong total)
    {
        if (total == 0 || Status != DownloadStatus.Downloading) return;

        var now = Environment.TickCount64;
        if (received != total && now - Interlocked.Read(ref _lastProgressTimestamp) < 250) return;
        if (Interlocked.Exchange(ref _progressDispatchPending, 1) != 0) return;
        Interlocked.Exchange(ref _lastProgressTimestamp, now);
        _ = PublishProgressAsync(received, total);
    }

    private async Task PublishProgressAsync(ulong received, ulong total)
    {
        try
        {
            await _uiThreadDispatcher.TryRunAsync(() =>
            {
                if (_removed || Status != DownloadStatus.Downloading) return;
                TotalSize = total;
                HadSize = received;
                Progress = (int)(received * 100 / total);
                Message = $"下载中: {GetSize(received)} / {GetSize(total)}";
            });
        }
        finally
        {
            Volatile.Write(ref _progressDispatchPending, 0);
        }
    }

    public void DownloadStartToast(string songName)
    {
        _notification.ShowMessage("下载开始", "歌曲" + songName + "下载开始");
    }

    public Task StartDownload()
    {
        if (_removed || Status != DownloadStatus.Queueing) return Task.CompletedTask;
        Status = DownloadStatus.Downloading;
        return Task.Run(StartDownloadCoreAsync);
    }

    private async Task StartDownloadCoreAsync()
    {
        if (Interlocked.Exchange(ref _startInProgress, 1) != 0)
            return;

        try
        {
            if (_transferCompleted)
            {
                Wc_DownloadFileCompleted();
                return;
            }
            await DownloadCoreAsync();
        }
        finally
        {
            Volatile.Write(ref _startInProgress, 0);
        }
    }

    private async Task DownloadCoreAsync()
    {
        _ = _uiThreadDispatcher.TryRunAsync(() =>
        {
            HasError = false;
            HasPaused = false;
            Message = "正在预加载";
        });
        if (_removed) return;
        try
        {
            await WaitForDownloadSlotAsync();
            var fileName = _downloadSettings.DownloadFileName
                .Replace("{$SINGER}", EscapePathSegment(string.Join(';', _downloadArtistNames)))
                .Replace("{$SONGNAME}", EscapePathSegment(SongName))
                .Replace("{$ALBUM}", EscapePathSegment(AlbumName))
                .Replace("{$INDEX}",
                    EscapePathSegment((_downloadTrackId > 0 ? _downloadTrackId : _downloadOrder + 1).ToString()))
                .Replace("{$CDNAME}", EscapePathSegment(_downloadCdName ?? string.Empty))
                .Replace("{$SONGID}", EscapePathSegment(_downloadSongId));
            var folderPath = await _downloadSettings.GetDownloadDirectoryAsync();
            Directory.CreateDirectory(folderPath);
            var segments = fileName.Replace('\\', '/').Split('/');
            for (var index = 0; index < segments.Length - 1; index++)
            {
                var segment = segments[index];
                if (string.IsNullOrWhiteSpace(segment)) continue;
                folderPath = Path.Combine(folderPath, segment);
                Directory.CreateDirectory(folderPath);
            }

            _ = _uiThreadDispatcher.TryRunAsync(() =>
            {
                HasError = false;
                HasPaused = false;
                Message = "正在获取下载链接";
            });
            var qualityTags = await _qualityTagProvider.GetAvailableQualityTagsAsync(ResourceType.Audio);
            qualityTags.TryGetValue(_downloadSettings.DownloadAudioRate, out var qualityTag);
            var musicResourceProvider =
                _musicResourceProviders.FirstOrDefault(provider => provider.Id == _providerSong.ProviderId);
            if (musicResourceProvider is null)
            {
                Status = DownloadStatus.Error;
                _ = _uiThreadDispatcher.TryRunAsync(() =>
                {
                    Message = "未找到歌曲下载源";
                    HasError = true;
                    HasPaused = true;
                    Progress = 100;
                });
                return;
            }

            var musicResource = await ResolveMusicResourceAsync(
                musicResourceProvider,
                qualityTag,
                _downloadSettings.PreferDolbyAtmos,
                _downloadCancellation.Token);

            if (musicResource?.Uri is null)
            {
                Status = DownloadStatus.Error;
                _ = _uiThreadDispatcher.TryRunAsync(() =>
                {
                    Message = "获取下载链接错误";
                    HasError = true;
                    HasPaused = true;
                    Progress = 100;
                });
                return;
            }

            if (ShouldSkipTrial(musicResource, _apiSettings.JumpVipSongDownloading))
            {
                Status = DownloadStatus.Paused;
                _ = _uiThreadDispatcher.TryRunAsync(() =>
                {
                    HasPaused = true;
                    Progress = 100;
                    Message = "VIP 试听歌曲, 跳过";
                });
                return;
            }

            var extension = NormalizeAudioExtension(musicResource.ExtensionName);
            var albumCover = AlbumCover ?? await GetProviderAlbumCoverAsync(_providerSong);
            fileName += "." + extension;
            AlbumCover = albumCover;
            await _uiThreadDispatcher.TryRunAsync(() =>
            {
                FileName = fileName;
                OnPropertyChanged(nameof(AlbumCover));
            });
            _downloadBitrate = 0;
            _downloadFormat = extension;

            var targetFileName = Path.GetFileName(fileName);
            var targetPath = Path.Combine(folderPath, targetFileName);
            if (File.Exists(targetPath))
            {
                switch (_downloadSettings.DownloadNameOccupySolution)
                {
                    case OccupySolution.Skip:
                        Status = DownloadStatus.Paused;
                        _ = _uiThreadDispatcher.TryRunAsync(() =>
                        {
                            Message = "歌曲已存在, 跳过";
                            HasPaused = true;
                        });
                        return;
                    case OccupySolution.ReWrite:
                        File.Delete(targetPath);
                        break;
                    case OccupySolution.AppendID:
                        fileName = Path.GetFileNameWithoutExtension(fileName) + _downloadSongId + "." + extension;
                        targetFileName = Path.GetFileName(fileName);
                        targetPath = Path.Combine(folderPath, targetFileName);
                        await _uiThreadDispatcher.TryRunAsync(() => FileName = fileName);
                        break;
                    case OccupySolution.UpdateInfo:
                        FullPath = targetPath;
                        Wc_DownloadFileCompleted();
                        return;
                }
            }

            await WaitForDownloadSlotAsync();
            FullPath = targetPath;
            var tempPath = targetPath + ".hydownload";
            try
            {
                using var response = await _httpClient.GetAsync(
                    musicResource.Uri,
                    HttpCompletionOption.ResponseHeadersRead,
                    _downloadCancellation.Token).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();

                var totalBytes = (ulong)(response.Content.Headers.ContentLength ?? 0);
                await using var input = await response.Content.ReadAsStreamAsync(_downloadCancellation.Token)
                    .ConfigureAwait(false);
                await using (var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
                {
                    var buffer = new byte[81920];
                    ulong received = 0;
                    int read;
                    while ((read = await input.ReadAsync(buffer, _downloadCancellation.Token).ConfigureAwait(false)) > 0)
                    {
                        await WaitForDownloadSlotAsync();
                        await output.WriteAsync(buffer.AsMemory(0, read), _downloadCancellation.Token).ConfigureAwait(false);
                        received += (ulong)read;
                        ReportDownloadProgress(received, totalBytes > 0 ? totalBytes : received);
                    }
                }

                if (_removed)
                {
                    TryDeleteFile(tempPath);
                    return;
                }

                File.Move(tempPath, targetPath, overwrite: true);
            }
            catch
            {
                TryDeleteFile(tempPath);
                throw;
            }

            Wc_DownloadFileCompleted();
        }
        catch (Exception ex)
        {
            if (_removed) return;
            Status = DownloadStatus.Error;
            _ = _uiThreadDispatcher.TryRunAsync(() =>
            {
                Message = "下载错误: " + ex.Message;
                HasError = true;
                HasPaused = true;
            });
            _diagnostics.AddError("无法下载歌曲 " + SongName + "\n已自动将其从下载列表中移除" + ex.Message);
        }
    }

    private static string EscapePathSegment(string input)
    {
        if (string.IsNullOrEmpty(input)) return string.Empty;
        var invalid = Path.GetInvalidFileNameChars();
        var chars = input.ToCharArray();
        for (var i = 0; i < chars.Length; i++)
        {
            if (Array.IndexOf(invalid, chars[i]) >= 0)
                chars[i] = '_';
        }
        return new string(chars);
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

    private async Task WaitForDownloadSlotAsync()
    {
        while (Status is DownloadStatus.Paused or DownloadStatus.Queueing)
            await Task.Delay(100, _downloadCancellation.Token);
        _downloadCancellation.Token.ThrowIfCancellationRequested();
    }

    private static string[] GetProviderArtistNames(SingleSongBase song)
    {
        return song.CreatorList?.Where(name => !string.IsNullOrWhiteSpace(name)).ToArray() ?? [];
    }

    internal Task<MusicResourceBase?> ResolveMusicResourceAsync(
        IMusicResourceProvidable musicResourceProvider,
        ResourceQualityTag? qualityTag,
        CancellationToken ct)
    {
        return ResolveMusicResourceAsync(
            musicResourceProvider,
            qualityTag,
            _downloadSettings.PreferDolbyAtmos,
            ct);
    }

    internal async Task<MusicResourceBase?> ResolveMusicResourceAsync(
        IMusicResourceProvidable musicResourceProvider,
        ResourceQualityTag? qualityTag,
        bool preferDolbyAtmos,
        CancellationToken ct)
    {
        if (preferDolbyAtmos
            && _providerSong.ProviderId == "ncm"
            && !string.IsNullOrWhiteSpace(_downloadSongId)
            && _urlResolver is not null)
        {
            ResolvedSongUrl? dolby = null;
            try
            {
                dolby = await _urlResolver.TryRequestDolbyAsync(_downloadSongId, ct).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
            }

            if (dolby is not null)
            {
                var uri = dolby.Uri;
                var url = uri.ToString();
                if (_apiSettings.UseHttpWhenGettingSongs &&
                    url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                {
                    if (Uri.TryCreate("http://" + url["https://".Length..], UriKind.Absolute, out var httpUri))
                        uri = httpUri;
                }

                var songUrl = dolby.Item;
                return new NeteaseMusicResource
                {
                    Md5 = songUrl.Md5,
                    Size = songUrl.Size,
                    BitRate = songUrl.BitRate,
                    EncodeType = songUrl.EncodeType,
                    Time = songUrl.Time,
                    MusicType = songUrl.Type,
                    ExtensionName = string.IsNullOrWhiteSpace(songUrl.Type) ? songUrl.EncodeType : songUrl.Type,
                    Level = songUrl.Level,
                    GainDb = songUrl.Gain,
                    Peak = songUrl.Peak,
                    IsTrial = songUrl.FreeTrialInfo is not null,
                    Uri = uri
                };
            }
        }

        return await musicResourceProvider
            .GetMusicResourceAsync(NeteaseTrack.Of(_providerSong), qualityTag, ct)
            .ConfigureAwait(false);
    }

    internal static string NormalizeAudioExtension(string? extension)
    {
        if (string.IsNullOrWhiteSpace(extension))
            throw new InvalidDataException("下载 API 未返回音频文件格式");

        var normalized = extension.Trim().TrimStart('.').ToLowerInvariant();
        return normalized switch
        {
            "mp3" or "flac" or "ape" or "m4a" or "wav" or "aac" => normalized,
            "mp4" => "m4a",
            _ => throw new InvalidDataException($"下载 API 返回了不支持的音频文件格式: {extension}")
        };
    }

    private static async Task<string?> GetProviderAlbumCoverAsync(SingleSongBase song)
    {
        var coverProvider = song.Album as IHasCover ?? song as IHasCover;
        if (coverProvider is null)
            return null;

        var result = await coverProvider.GetCoverAsync();
        return result is IResourceResultOf<Uri?> uriResult
            ? (await uriResult.GetResourceAsync())?.ToString()
            : null;
    }

    internal static bool ShouldSkipTrial(MusicResourceBase resource, bool skipTrials)
    {
        return skipTrials && resource is IAudioTrialMetadata { IsTrial: true };
    }

    private static async Task<string?> GetLyricTextAsync(IEnumerable<RawLyricInfo> lyrics, LyricType type, bool word)
    {
        foreach (var lyric in lyrics)
        {
            var isWord = lyric.Source?.Contains("yrc", StringComparison.OrdinalIgnoreCase) is true;
            if (isWord != word || lyric.LyricType != type)
                continue;

            var result = await lyric.GetResourceAsync();
            if (result is not IResourceResultOf<string> textResult)
                continue;

            var text = await textResult.GetResourceAsync();
            if (!string.IsNullOrWhiteSpace(text))
                return text;
        }

        return null;
    }

    [GeneratedRegex("[0-9]+")]
    private static partial Regex DiscInfoRegex();
}
