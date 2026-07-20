#region

using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using HyPlayer.Classes;
using HyPlayer.NeteaseApi;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Song;
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.Messages;
using Microsoft.Toolkit.Uwp.Helpers;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using TagLib;
using Windows.Graphics.Imaging;
using Windows.Storage;
using Windows.Storage.Streams;
using File = TagLib.File;

#endregion

namespace HyPlayer.HyPlayControl;

internal sealed partial class DownloadObject(NCSong song) : INotifyPropertyChanged
{
    public HyPlayItem PlayItem;
    private bool _downloadStarted;

    private IStorageFile _resultFileBackingField;
    public IStorageFile ResultFile
    {
        get => _resultFileBackingField ?? throw new InvalidOperationException("The download file is not ready.");
        set
        {
            _resultFileBackingField = value;
        }
    }

    public string FileName
    {
        get => _fileName;
        set => SetField(ref _fileName, value);
    }

    public string FullPath { get; set; }

    public ulong HadSize
    {
        get => _hadSize;
        set => SetField(ref _hadSize, value);
    }

    public NCSong NcSong { get; set; } = song;

    public int Progress
    {
        get => _progress;
        set => SetField(ref _progress, value);
    }

    public enum DownloadStatus
    {
        Queueing,
        Downloading,
        Finished,
        Error
    }

    // 0 - 排队 1 - 下载中 2 - 下载完成  3 - 暂停
    public DownloadStatus Status { get; set; }

    public bool HasError
    {
        get => _hasError;
        set => SetField(ref _hasError, value);
    }

    public string Message
    {
        get => _message;
        set => SetField(ref _message, value);
    }


    private ulong _totalSize;
    private int _progress;
    private ulong _hadSize;
    private string _fileName;
    private string _message;
    private bool _hasError;

    public ulong TotalSize
    {
        get => _totalSize;
        set => SetField(ref _totalSize, value);
    }

    private void Wc_DownloadFileCompleted()
    {
        DownloadManager.WritingTasks.Add(Task.Run(async () =>
        {
            if (Ioc.Default.GetRequiredService<Setting>().downloadLyric)
                await DownloadLyric().ConfigureAwait(false);
            if (Ioc.Default.GetRequiredService<Setting>().writedownloadFileInfo)
                await WriteInfoToFile().ConfigureAwait(false);
            DownloadManager.WritingTasks.RemoveAll(t => t.IsCompleted);
            Status = DownloadStatus.Finished;
        }));
        _ = Ioc.Default.GetRequiredService<INotificationService>().InvokeOnUIThread(() => Message = "下载完成");
    }

    private Task WriteInfoToFile()
    {
        _ = Ioc.Default.GetRequiredService<INotificationService>().InvokeOnUIThread(() => Message = "正在写文件信息");
        return Task.Run(async () =>
        {
            using var streamAbstraction = new UwpStorageFileAbstraction(ResultFile);
            using var file = TagLibHelper.Create(streamAbstraction, ResultFile.FileType);
            try
            {
                //写相关信息
                file.Tag.Album = NcSong.Album.Name;
                file.Tag.Performers = [.. NcSong.Artist.Select(t => t.Name)];
                file.Tag.Title = NcSong.SongName;
                file.Tag.Track = (uint)(NcSong.TrackId == -1 ? NcSong.Order + 1 : NcSong.TrackId);

                // 获取 Disc Id
                var regexRet = DiscInfoRegex().Match(NcSong.CDName ?? "01");
                if (regexRet.Success)
                {
                    file.Tag.Disc = uint.Parse(regexRet.Value);
                }
                else
                {
                    file.Tag.Disc = 1;
                }

                //file.Save();

                Picture pic;
                using var responseMessage = await Ioc.Default.GetRequiredService<HttpClient>().GetAsync(new Uri(NcSong.Album.Cover + "?param=" +
                                                                        StaticSource.PICSIZE_DOWNLOAD_ALBUMCOVER));
                using IRandomAccessStream outputStream = new InMemoryRandomAccessStream();
                using var stream = await responseMessage.Content.ReadAsStreamAsync();
                using var inputStream = stream.AsRandomAccessStream();
                SoftwareBitmap softwareBitmap;
                BitmapDecoder decoder = await BitmapDecoder.CreateAsync(inputStream);
                softwareBitmap = await decoder.GetSoftwareBitmapAsync();
                BitmapEncoder encoder =
                    await BitmapEncoder.CreateAsync(BitmapEncoder.JpegEncoderId, outputStream);
                encoder.SetSoftwareBitmap(softwareBitmap);
                await encoder.FlushAsync();
                pic = new Picture(ByteVector.FromStream(outputStream.AsStreamForRead()));
                DownloadManager.AlbumPicturesCache[NcSong.Album.Id] = pic;

                file.Tag.Pictures =
                [
                    pic
                ];
                file.Tag.Pictures[0].MimeType = "image/jpeg";
                file.Tag.Pictures[0].Description = "Cover.jpg";
                file.Save();
            }
            catch (Exception ex)
            {
                Status = DownloadStatus.Error;
                _ = Ioc.Default.GetRequiredService<INotificationService>().InvokeOnUIThread(() =>
                {
                    HasError = true;
                    Progress = 100;
                    Message = "写入音乐信息时出现错误" + ex.Message;
                });
                Ioc.Default.GetRequiredService<IUIStateService>().ErrorMessageList.Add("写入音乐信息时出现错误" + ex.Message);
                Ioc.Default.GetRequiredService<INotificationService>().ShowMessage("写入信息错误: " + ex.Message, (ex.InnerException ?? new Exception()).Message);
            }
        });
    }

    private Task DownloadLyric()
    {
        _ = Ioc.Default.GetRequiredService<INotificationService>().InvokeOnUIThread(() => Message = "下载歌词中");
        //下载歌词
        return Task.Run(async () =>
        {
            var lyricRequest = new LyricRequest() { Id = NcSong.SongId };
            var lyricResult = await Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>().RequestAsync(NeteaseApis.LyricApi, lyricRequest);
            if (lyricResult.IsSuccess)
            {
                var data = lyricResult.Value;
                if (data.Lyric == null) return;
                if (data.Lyric.Lyric == "[99:00.00]纯音乐，请欣赏") return;
                var lrc = Utils.ConvertPureLyric(data.Lyric.Lyric);
                if (Ioc.Default.GetRequiredService<Setting>().downloadTranslation && data.TranslationLyric != null)
                {
                    Utils.ConvertTranslation(data.TranslationLyric.Lyric, lrc);
                }
                var lrctxt = string.Join("\r\n", lrc.Select(t =>
                {
                    if (t.HaveTranslation && !string.IsNullOrWhiteSpace(t.Translation))
                        return "[" + t.LyricLine.StartTime.ToString(@"mm\:ss\.ff") + "]" + t.LyricLine.CurrentLyric + " 「" +
                               t.Translation + "」";
                    return "[" + t.LyricLine.StartTime.ToString(@"mm\:ss\.ff") + "]" + t.LyricLine.CurrentLyric;
                }));
                if (string.IsNullOrWhiteSpace(lrctxt)) return;
                var sf = await (await StorageFolder.GetFolderFromPathAsync(Path.GetDirectoryName(FullPath)))
                    .CreateFileAsync(
                        Path.GetFileName(Path.ChangeExtension(FullPath, "lrc")),
                        CreationCollisionOption.ReplaceExisting);
                await FileIO.WriteTextAsync(sf, lrctxt);
            }
            else
            {
                Status = DownloadStatus.Error;
                _ = Ioc.Default.GetRequiredService<INotificationService>().InvokeOnUIThread(() =>
                {
                    Message = "下载歌词错误: " + lyricResult.Error.Message;
                    HasError = true;
                    Progress = 100;
                });
                Ioc.Default.GetRequiredService<INotificationService>().ShowMessage("下载歌词错误: " + lyricResult.Error.Message);
            }
        });
    }

    private static string GetSize(double size)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB", "PB"];
        const double mod = 1024.0;
        var i = 0;
        while (size >= mod)
        {
            size /= mod;
            i++;
        }

        return Math.Round(size, 2) + units[i];
    }

    private void Wc_DownloadProgressChanged(ulong bytesReceived, ulong totalBytesToReceive)
    {
        if (Status != DownloadStatus.Downloading) return;

        _ = Ioc.Default.GetRequiredService<INotificationService>().InvokeOnUIThread((() =>
        {
            TotalSize = totalBytesToReceive;
            HadSize = bytesReceived;
            Progress = totalBytesToReceive == 0
                ? 0
                : (int)Math.Min(100, bytesReceived * 100 / totalBytesToReceive);
            Message = totalBytesToReceive == 0
                ? $"下载中: {GetSize(bytesReceived)}"
                : $"下载中: {GetSize(bytesReceived)} / {GetSize(totalBytesToReceive)}";
        }));

        if (HadSize == TotalSize && Status == DownloadStatus.Finished) return;
    }

    public static void DownloadStartToast(string SongName)
    {
        Ioc.Default.GetRequiredService<INotificationService>().ShowMessage("下载开始", "歌曲" + SongName + "下载开始");
    }

    public async Task StartDownload()
    {
        if (_downloadStarted) return;
        _downloadStarted = true;
        Status = DownloadStatus.Downloading;
        _ = Ioc.Default.GetRequiredService<INotificationService>().InvokeOnUIThread(() =>
        {
            HasError = false;
            Message = "正在预加载";
        });
        try
        {
            FileName = $"{NcSong.SongName} - {string.Join(';', NcSong.Artist.Select(t => t.Name))}".EscapeForPath();
            var folderName = Ioc.Default.GetRequiredService<Setting>().downloadDir;
            Directory.CreateDirectory(folderName);
            _ = Ioc.Default.GetRequiredService<INotificationService>().InvokeOnUIThread(() =>
            {
                HasError = false;
                Message = "正在获取下载链接";
            });
            var urlRequest = new SongUrlRequest() { Id = NcSong.SongId, Level = Ioc.Default.GetRequiredService<Setting>().downloadAudioRate };
            var urlResult = await Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>().RequestAsync(NeteaseApis.SongUrlApi, urlRequest);

            if (urlResult.IsError || urlResult.Value?.SongUrls?[0] is null)
            {
                Status = DownloadStatus.Error;
                _ = Ioc.Default.GetRequiredService<INotificationService>().InvokeOnUIThread(() =>
                {
                    Message = "获取下载链接错误";
                    HasError = true;
                    Progress = 100;
                });
                return;
            }

            if (urlResult.Value.SongUrls[0].FreeTrialInfo is not null && Ioc.Default.GetRequiredService<Setting>().jumpVipSongDownloading)
            {
                Status = DownloadStatus.Finished;
                _ = Ioc.Default.GetRequiredService<INotificationService>().InvokeOnUIThread(() =>
                {
                    Progress = 100;
                    Message = "VIP 试听歌曲, 跳过";
                });
                return;
            }

            FileName += "." + urlResult.Value.SongUrls[0].Type?.ToLowerInvariant();
            PlayItem = new HyPlayItem
            {
                Bitrate = Convert.ToInt32(urlResult.Value.SongUrls[0].BitRate),
                QualityTag = "下载",
                InfoTag = "下载",
                Album = NcSong.Album,
                Translation = NcSong.TranslatedName,
                Artist = NcSong.Artist,
                SubExt = urlResult.Value.SongUrls[0].Type.ToLowerInvariant(),
                Id = NcSong.SongId,
                Name = NcSong.SongName,
                ItemType = HyPlayItemType.Netease,
                TrackId = NcSong.TrackId,
                CDName = NcSong.CDName,
                Url = urlResult.Value.SongUrls[0].Url,
                LengthInMilliseconds = NcSong.LengthInMilliseconds,
                Size = urlResult.Value.SongUrls[0].Size,
                //md5 = json["data"][0]["md5"].ToString()
            };

            await DownloadFileAsync(
                Ioc.Default.GetRequiredService<HttpClient>(),
                new Uri(urlResult.Value.SongUrls[0].Url),
                folderName,
                Path.GetFileName(FileName),
                (ulong)Math.Max(0, urlResult.Value.SongUrls[0].Size));
            Wc_DownloadFileCompleted();
        }
        catch (Exception ex)
        {
            Status = DownloadStatus.Error;
            _ = Ioc.Default.GetRequiredService<INotificationService>().InvokeOnUIThread(() => { Message = "下载错误: " + ex.Message; });
            Ioc.Default.GetRequiredService<IUIStateService>().ErrorMessageList.Add("无法下载歌曲 " + NcSong.SongName + "\n已自动将其从下载列表中移除" + ex.Message);
        }
    }

    private async Task DownloadFileAsync(
        HttpClient httpClient,
        Uri source,
        string directory,
        string fileName,
        ulong expectedSize)
    {
        string? incompletePath = null;
        try
        {
            using var response = await httpClient.GetAsync(source, HttpCompletionOption.ResponseHeadersRead);
            response.EnsureSuccessStatusCode();

            var contentLength = response.Content.Headers.ContentLength;
            var totalSize = contentLength is > 0
                ? (ulong)contentLength.Value
                : expectedSize;

            var (destination, path) = CreateUniqueDownloadFile(directory, fileName);
            await using (destination)
            {
                incompletePath = path;
                FullPath = path;

                await using var sourceStream = await response.Content.ReadAsStreamAsync();
                var buffer = new byte[81920];
                ulong bytesReceived = 0;
                while (true)
                {
                    var bytesRead = await sourceStream.ReadAsync(buffer);
                    if (bytesRead == 0)
                        break;

                    await destination.WriteAsync(buffer.AsMemory(0, bytesRead));
                    bytesReceived += (ulong)bytesRead;
                    Wc_DownloadProgressChanged(bytesReceived, totalSize);
                }

                await destination.FlushAsync();
                Wc_DownloadProgressChanged(bytesReceived, totalSize == 0 ? bytesReceived : totalSize);
            }

            ResultFile = await StorageFile.GetFileFromPathAsync(FullPath);
            incompletePath = null;
        }
        finally
        {
            if (incompletePath is not null && System.IO.File.Exists(incompletePath))
                System.IO.File.Delete(incompletePath);
        }
    }

    private static (FileStream Stream, string Path) CreateUniqueDownloadFile(
        string directory,
        string fileName)
    {
        var extension = Path.GetExtension(fileName);
        var nameWithoutExtension = Path.GetFileNameWithoutExtension(fileName);

        for (var suffix = 1; ; suffix++)
        {
            var candidateName = suffix == 1
                ? fileName
                : $"{nameWithoutExtension} ({suffix}){extension}";
            var candidatePath = Path.Combine(directory, candidateName);

            try
            {
                var stream = new FileStream(
                    candidatePath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);
                return (stream, candidatePath);
            }
            catch (IOException) when (System.IO.File.Exists(candidatePath))
            {
                // Match CreationCollisionOption.GenerateUniqueName without overwriting files.
            }
        }
    }

    public event PropertyChangedEventHandler PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    [GeneratedRegex("[0-9]+")]
    private static partial Regex DiscInfoRegex();
}

internal static class DownloadManager
{
    private static readonly object _timerRecipient = new();
    private static bool Timered;
    public static ObservableCollection<DownloadObject> DownloadLists = [];
    public static List<Task> WritingTasks = [];
    public static Dictionary<string, Picture> AlbumPicturesCache = [];

    public static bool CheckDownloadAbilityAndToast()
    {
        Ioc.Default.GetRequiredService<INotificationService>().ShowMessage("开始下载");
        return true;
    }

    private static void EnsureTimerStarted()
    {
        if (!Timered)
        {
            WeakReferenceMessenger.Default.Register<GlobalSecondTimerMessage>(_timerRecipient, (_, _) => Timer_Elapsed());
            Timered = true;
        }
    }

    public static void StopTimer()
    {
        if (Timered)
        {
            WeakReferenceMessenger.Default.Unregister<GlobalSecondTimerMessage>(_timerRecipient);
            Timered = false;
        }
        WritingTasks.RemoveAll(t => t.IsCompleted);
        if (DownloadLists.Count == 0)
            AlbumPicturesCache.Clear();
    }

    public static void AddDownload(NCSong song)
    {
        if (!CheckDownloadAbilityAndToast()) return;
        EnsureTimerStarted();

        DownloadLists.Add(new DownloadObject(song));
    }

    private static void Timer_Elapsed()
    {
        if (DownloadLists.Count == 0)
        {
            StopTimer();
            return;
        }
        for (var i = 0; i < DownloadLists.Count; i++)
        {
            switch (DownloadLists[i].Status)
            {
                case DownloadObject.DownloadStatus.Downloading:
                    return;
                case DownloadObject.DownloadStatus.Queueing:
                    _ = DownloadLists[i].StartDownload();
                    return;
                case DownloadObject.DownloadStatus.Finished:
                    var i1 = i;
                    _ = Ioc.Default.GetRequiredService<INotificationService>().InvokeOnUIThread(() =>
                    {
                        DownloadLists.RemoveAt(i1);
                        if (DownloadLists.Count == 0)
                            StopTimer();
                    });
                    break;
                case DownloadObject.DownloadStatus.Error:
                    DownloadLists[i].Status = DownloadObject.DownloadStatus.Finished;
                    break;
            }
        }
    }

}

public partial class UwpStorageFileAbstraction : File.IFileAbstraction, IDisposable
{
    private readonly IStorageFile file;
    private bool disposedValue;

    public UwpStorageFileAbstraction(IStorageFile file)
    {
        ArgumentNullException.ThrowIfNull(file);

        this.file = file;
        Name = file.Name;
        ReadStream = file.OpenStreamForReadAsync().GetAwaiter().GetResult();
        WriteStream = file.OpenStreamForWriteAsync().GetAwaiter().GetResult();
    }

    public UwpStorageFileAbstraction(Stream readStream, Stream writeStream, string name = "HyPlayer Music")
    {
        ReadStream = readStream;
        WriteStream = writeStream;
        Name = name;
    }


    public string Name { get; }

    public Stream ReadStream { get; }

    public Stream WriteStream { get; }

    public void CloseStream(Stream stream)
    {
    }

    protected virtual void Dispose(bool disposing)
    {
        if (!disposedValue)
        {
            if (disposing)
            {
                ReadStream?.Dispose();
                WriteStream?.Dispose();
            }
            disposedValue = true;
        }
    }
    ~UwpStorageFileAbstraction()
    {
        Dispose(disposing: false);
    }

    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }
}
