#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using HyPlayer.Domain.Settings;
using HyPlayer.Platform.AppData;
using Microsoft.ML.OnnxRuntime;

namespace HyPlayer.Features.Playback.Models;

public enum ModelState
{
    NotInstalled,
    Downloading,
    Installed,
    Failed
}

public sealed partial class ModelEntry : ObservableObject
{
    private readonly AutoMixSettings _settings;

    public ModelEntry(ModelDescriptor descriptor, AutoMixSettings settings)
    {
        _settings = settings;
        Descriptor = descriptor;
        IsEnabled = settings.IsModelEnabled(descriptor.Id);
    }

    public ModelDescriptor Descriptor { get; }
    public string Name => Descriptor.Name;
    public string Details => $"{Descriptor.Description}\n{FormatSize(Descriptor.TotalSize)} · {Descriptor.License} 许可 · {Descriptor.Homepage}";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsInstalled), nameof(IsDownloading), nameof(CanDownload), nameof(StatusText))]
    public partial ModelState State { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial double Progress { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial string? Error { get; set; }

    [ObservableProperty]
    public partial bool IsEnabled { get; set; }

    public bool IsInstalled => State == ModelState.Installed;
    public bool IsDownloading => State == ModelState.Downloading;
    public bool CanDownload => State is ModelState.NotInstalled or ModelState.Failed;

    public string StatusText => State switch
    {
        ModelState.Downloading => Speed > 0 ? $"下载中 {Progress:0}% · {FormatSpeed(Speed)}" : $"下载中 {Progress:0}%",
        ModelState.Installed => "已安装",
        ModelState.Failed => $"失败：{Error}",
        _ => "未下载"
    };

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(StatusText))]
    public partial double Speed { get; set; }

    internal CancellationTokenSource? DownloadCts { get; set; }

    private static string FormatSpeed(double bytesPerSecond) =>
        bytesPerSecond >= 1024 * 1024 ? $"{bytesPerSecond / 1024 / 1024:0.0} MB/s" : $"{bytesPerSecond / 1024:0} KB/s";

    partial void OnIsEnabledChanged(bool value) => _settings.SetModelEnabled(Descriptor.Id, value);

    private static string FormatSize(long bytes) => bytes >= 1024 * 1024 ? $"{bytes / 1024d / 1024d:0.#} MB" : $"{bytes / 1024d:0} KB";
}

public sealed partial class ModelManager : ObservableObject
{
    private static readonly TimeSpan SessionIdleRelease = TimeSpan.FromSeconds(60);

    private readonly AutoMixSettings _settings;
    private readonly Dictionary<string, SessionSlot> _sessions = new();
    private readonly Lock _sessionLock = new();
    private Task? _refresh;
    private int _leases;

    public ModelManager(AutoMixSettings settings)
    {
        _settings = settings;
        Entries = new System.Collections.ObjectModel.ObservableCollection<ModelEntry>(ModelCatalog.All.Select(d => new ModelEntry(d, settings)));
        FolderPath = settings.ModelFolder;
        Mirror = settings.ModelMirror;
        UseGpu = false;
        GpuChoiceIndex = 0;
        foreach (var entry in Entries) entry.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName is not (nameof(ModelEntry.State) or nameof(ModelEntry.IsEnabled))) return;
            OnPropertyChanged(nameof(AnalyzerSummary));
        };
        settings.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(AutoMixSettings.VocalThreads)) DisposeSession(ModelCatalog.VocalId);
            if (e.PropertyName == nameof(AutoMixSettings.ModelsSuspended))
                Post(() => OnPropertyChanged(nameof(AnalyzerSummary)));
        };
    }

    public string AnalyzerSummary =>
        $"节拍：{(IsUsable(ModelCatalog.BeatThisId) ? "Beat This!" : "内置算法")}　调性：{(IsUsable(ModelCatalog.SKeyId) ? "S-KEY" : "内置算法")}　人声：{(IsUsable(ModelCatalog.VocalId) ? "歌词时间轴 + MDX-Net" : "歌词时间轴 + 中频活动检测（内置）")}";

    public System.Collections.ObjectModel.ObservableCollection<ModelEntry> Entries { get; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(FolderDisplayPath), nameof(IsCustomFolder))]
    public partial string FolderPath { get; set; }

    [ObservableProperty]
    public partial string Mirror { get; set; }

    [ObservableProperty]
    public partial bool UseGpu { get; set; }

    public bool SupportsGpu => false;

    public IReadOnlyList<GpuAdapter> Adapters { get; } = GpuAdapters.Enumerate();

    public List<string> GpuChoices { get; } = ["自动", .. GpuAdapters.Enumerate().Select(a => a.Name)];

    [ObservableProperty]
    public partial int GpuChoiceIndex { get; set; }

    public bool IsCustomFolder => !string.IsNullOrEmpty(FolderPath);
    public bool IsCustomFolderAccessible => IsCustomFolder && Directory.Exists(FolderPath);
    public string FolderDisplayPath => IsCustomFolderAccessible ? FolderPath : GetDefaultFolderPath();

    partial void OnFolderPathChanged(string value) => _settings.ModelFolder = value;

    partial void OnMirrorChanged(string value) => _settings.ModelMirror = value;

    partial void OnGpuChoiceIndexChanged(int value)
    {
        var name = value > 0 && value <= Adapters.Count ? Adapters[value - 1].Name : string.Empty;
        if (_settings.GpuAdapter == name) return;
        _settings.GpuAdapter = name;
        DisposeAllSessions();
    }

    partial void OnUseGpuChanged(bool value)
    {
        _settings.UseGpu = value;
        DisposeAllSessions();
    }

    public ModelEntry? Find(string id) => Entries.FirstOrDefault(e => e.Descriptor.Id == id);

    public bool IsUsable(string id) => !_settings.ModelsSuspended && Find(id) is { IsInstalled: true, IsEnabled: true };

    public bool HasUsableModel
    {
        get
        {
            foreach (var entry in Entries)
                if (entry is { IsInstalled: true, IsEnabled: true }) return true;
            return false;
        }
    }

    public Task EnsureRefreshedAsync() => _refresh ??= RefreshAsync();

    public Task RefreshAsync()
    {
        string folder;
        try
        {
            folder = GetFolderPath();
        }
        catch
        {
            foreach (var entry in Entries)
                if (!entry.IsDownloading) Post(() => entry.State = ModelState.NotInstalled);
            return Task.CompletedTask;
        }
        foreach (var entry in Entries)
        {
            if (entry.IsDownloading) continue;
            var installed = IsInstalled(folder, entry.Descriptor);
            Post(() =>
            {
                entry.Error = null;
                entry.State = installed ? ModelState.Installed : ModelState.NotInstalled;
            });
        }
        return Task.CompletedTask;
    }

    public string GetFolderPath()
    {
        var path = IsCustomFolderAccessible ? FolderPath : GetDefaultFolderPath();
        Directory.CreateDirectory(path);
        return path;
    }

    public static string GetDefaultFolderPath()
    {
        var path = AppData.Current.GetPath(AppDataArea.Cache, "Models");
        Directory.CreateDirectory(path);
        return path;
    }

    public static IReadOnlyList<string> GetModelFiles(string folderPath)
    {
        var files = new List<string>();
        foreach (var descriptor in ModelCatalog.All)
            foreach (var file in descriptor.Files)
            {
                var candidate = Path.Combine(folderPath, file.Name);
                if (File.Exists(candidate)) files.Add(candidate);
            }
        return files;
    }

    public Task MigrateAsync(string fromFolder, string toFolder, bool deleteOriginal)
    {
        return Task.Run(() =>
        {
            DisposeAllSessions();
            Directory.CreateDirectory(toFolder);
            var files = GetModelFiles(fromFolder);
            foreach (var file in files)
            {
                var dest = Path.Combine(toFolder, Path.GetFileName(file));
                File.Copy(file, dest, overwrite: true);
            }
            if (!deleteOriginal) return;
            foreach (var file in files)
            {
                try { File.Delete(file); }
                catch { }
            }
        });
    }

    public async Task SetFolderAsync(string? folderPath)
    {
        DisposeAllSessions();
        FolderPath = string.IsNullOrWhiteSpace(folderPath) ? string.Empty : folderPath;
        await RefreshAsync();
    }

    private bool IsInstalled(string folderPath, ModelDescriptor descriptor)
    {
        foreach (var file in descriptor.Files)
        {
            var path = Path.Combine(folderPath, file.Name);
            if (!File.Exists(path)) return false;
            var size = new FileInfo(path).Length;
            var importedSize = file.IsModel ? _settings.GetImportedModelSize(descriptor.Id) : 0L;
            if (size != file.Size && size != importedSize) return false;
        }
        return true;
    }

    public async Task DownloadAsync(ModelEntry entry)
    {
        if (entry.IsDownloading) return;
        var cts = new CancellationTokenSource();
        entry.DownloadCts = cts;
        entry.Error = null;
        entry.Progress = 0;
        entry.State = ModelState.Downloading;
        try
        {
            var folder = GetFolderPath();
            await DownloadFilesAsync(folder, entry, entry.Descriptor.Files, cts.Token);
            _settings.SetImportedModelSize(entry.Descriptor.Id, 0L);
            Post(() =>
            {
                entry.Speed = 0;
                entry.State = ModelState.Installed;
            });
        }
        catch (OperationCanceledException)
        {
            Post(() =>
            {
                entry.Speed = 0;
                entry.State = ModelState.NotInstalled;
            });
        }
        catch (Exception ex)
        {
            HyPlayer.Features.Playback.AutoMix.AutoMixLog.Write($"model download {entry.Descriptor.Id} failed: {ex}");
            Post(() =>
            {
                entry.Speed = 0;
                entry.Error = ex.Message;
                entry.State = ModelState.Failed;
            });
        }
        finally
        {
            entry.DownloadCts = null;
            cts.Dispose();
        }
    }

    public void CancelDownload(ModelEntry entry) => entry.DownloadCts?.Cancel();

    private async Task DownloadFilesAsync(string folderPath, ModelEntry entry, IEnumerable<ModelFile> files, CancellationToken ct)
    {
        var pending = new List<ModelFile>();
        foreach (var file in files)
        {
            var existingPath = Path.Combine(folderPath, file.Name);
            if (File.Exists(existingPath) && new FileInfo(existingPath).Length == file.Size)
                continue;
            pending.Add(file);
        }
        var total = Math.Max(1, pending.Sum(f => f.Size));
        long done = 0;
        using var http = new HttpClient { Timeout = Timeout.InfiniteTimeSpan };
        foreach (var file in pending)
        {
            var url = $"{Mirror.Trim().TrimEnd('/')}/{file.Repository}/resolve/main/{file.RemotePath}";
            using var response = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            var finalPath = Path.Combine(folderPath, file.Name);
            var partPath = finalPath + ".part";
            try
            {
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                long written = 0;
                await using (var input = await response.Content.ReadAsStreamAsync(ct))
                await using (var output = File.Create(partPath))
                {
                    var buffer = new byte[1 << 20];
                    var lastReport = 0d;
                    var speedWatch = System.Diagnostics.Stopwatch.StartNew();
                    long windowBytes = 0;
                    var speed = 0d;
                    int read;
                    while ((read = await input.ReadAsync(buffer, ct)) > 0)
                    {
                        hash.AppendData(buffer, 0, read);
                        await output.WriteAsync(buffer.AsMemory(0, read), ct);
                        written += read;
                        windowBytes += read;
                        var progress = (done + written) * 100d / total;
                        var elapsed = speedWatch.Elapsed.TotalSeconds;
                        if (elapsed >= 0.5)
                        {
                            var instant = windowBytes / elapsed;
                            speed = speed <= 0 ? instant : speed * 0.6 + instant * 0.4;
                            windowBytes = 0;
                            speedWatch.Restart();
                            var reported = speed;
                            Post(() => entry.Speed = reported);
                        }
                        if (progress - lastReport >= 0.5)
                        {
                            lastReport = progress;
                            Post(() => entry.Progress = progress);
                        }
                    }
                }
                var digest = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
                if (written != file.Size) throw new InvalidDataException($"{file.Name} 大小不符");
                if (digest != file.Sha256) throw new InvalidDataException($"{file.Name} 校验失败");
                File.Move(partPath, finalPath, overwrite: true);
                done += file.Size;
            }
            catch
            {
                try
                {
                    if (File.Exists(partPath))
                        File.Delete(partPath);
                }
                catch
                {
                }
                throw;
            }
        }
    }

    public async Task<string?> ImportAsync(ModelEntry entry, string pickedPath)
    {
        var descriptor = entry.Descriptor;
        var modelFile = descriptor.ModelFile;
        try
        {
            DisposeSession(descriptor.Id);
            var folder = GetFolderPath();
            var importPath = Path.Combine(folder, modelFile.Name + ".import");
            var finalPath = Path.Combine(folder, modelFile.Name);
            File.Copy(pickedPath, importPath, overwrite: true);
            var size = new FileInfo(importPath).Length;
            var error = await Task.Run(() =>
            {
                try
                {
                    using var imported = CreateSession(importPath, descriptor);
                    return ValidateShape(imported.Session, descriptor);
                }
                catch (Exception ex)
                {
                    return ex.Message;
                }
            });
            if (error is not null)
            {
                try { File.Delete(importPath); } catch { }
                return error;
            }
            File.Move(importPath, finalPath, overwrite: true);
            _settings.SetImportedModelSize(descriptor.Id, size == modelFile.Size ? 0L : size);
            var auxiliary = descriptor.Files.Where(f => !f.IsModel).ToArray();
            if (auxiliary.Length > 0)
            {
                Post(() => entry.State = ModelState.Downloading);
                await DownloadFilesAsync(folder, entry, auxiliary, CancellationToken.None);
            }
            Post(() =>
            {
                entry.Error = null;
                entry.State = ModelState.Installed;
            });
            return null;
        }
        catch (Exception ex)
        {
            Post(() => entry.State = ModelState.NotInstalled);
            return ex.Message;
        }
    }

    public Task DeleteAsync(ModelEntry entry)
    {
        DisposeSession(entry.Descriptor.Id);
        var folder = GetFolderPath();
        foreach (var file in entry.Descriptor.Files)
        {
            try
            {
                var path = Path.Combine(folder, file.Name);
                if (File.Exists(path)) File.Delete(path);
            }
            catch
            {
            }
        }
        _settings.SetImportedModelSize(entry.Descriptor.Id, 0L);
        Post(() => entry.State = ModelState.NotInstalled);
        return Task.CompletedTask;
    }

    public Task<byte[]> ReadFileAsync(string id, string name)
    {
        var path = Path.Combine(GetFolderPath(), name);
        return File.ReadAllBytesAsync(path);
    }

    public async Task<ModelLease> AcquireSessionAsync(string id)
    {
        var descriptor = ModelCatalog.Find(id) ?? throw new ArgumentException(id);
        SessionSlot slot;
        lock (_sessionLock)
        {
            if (!_sessions.TryGetValue(id, out slot!))
            {
                slot = new SessionSlot();
                _sessions[id] = slot;
            }
            slot.Users++;
            _leases++;
            slot.IdleTimer?.Dispose();
            slot.IdleTimer = null;
        }
        try
        {
            await slot.Gate.WaitAsync();
            try
            {
                if (slot.Session is null)
                {
                    var path = Path.Combine(GetFolderPath(), descriptor.ModelFile.Name);
                    slot.Owned = await Task.Run(() => CreateSession(path, descriptor));
                    var error = ValidateShape(slot.Session!, descriptor);
                    if (error is not null)
                    {
                        slot.Owned!.Dispose();
                        slot.Owned = null;
                        throw new InvalidDataException(error);
                    }
                }
            }
            finally
            {
                slot.Gate.Release();
            }
            return new ModelLease(slot.Session!, slot.Owned!.BeatPauseMs, () => Release(id, slot));
        }
        catch
        {
            Release(id, slot);
            throw;
        }
    }

    private void Release(string id, SessionSlot slot)
    {
        ModelLease? retired = null;
        lock (_sessionLock)
        {
            _leases--;
            if (--slot.Users > 0) return;
            if (_sessions.TryGetValue(id, out var current) && ReferenceEquals(current, slot))
                slot.IdleTimer = new Timer(_ => DisposeSession(id, true, slot), null, SessionIdleRelease, Timeout.InfiniteTimeSpan);
            else retired = slot.Owned;
        }
        retired?.Dispose();
    }

    private void DisposeSession(string id, bool onlyIdle = false, SessionSlot? expected = null)
    {
        ModelLease? retired = null;
        lock (_sessionLock)
        {
            if (!_sessions.TryGetValue(id, out var slot) || (expected != null && slot != expected)) return;
            if (onlyIdle && slot.Users > 0) return;
            slot.IdleTimer?.Dispose();
            _sessions.Remove(id);
            if (slot.Users == 0) retired = slot.Owned;
        }
        retired?.Dispose();
    }

    public bool IsBusy => Volatile.Read(ref _leases) > 0;

    public void ReleaseIdleSessions()
    {
        string[] ids;
        lock (_sessionLock) ids = _sessions.Keys.ToArray();
        foreach (var id in ids) DisposeSession(id, onlyIdle: true);
    }

    private void DisposeAllSessions()
    {
        string[] ids;
        lock (_sessionLock) ids = _sessions.Keys.ToArray();
        foreach (var id in ids) DisposeSession(id);
    }

    private ModelLease CreateSession(string filePath, ModelDescriptor descriptor)
    {
        var label = descriptor.Id;
        var watch = System.Diagnostics.Stopwatch.StartNew();
        using var cpuOptions = CreateOptions(descriptor, _settings.VocalThreads);
        var cpuSession = new InferenceSession(filePath, cpuOptions);
        HyPlayer.Features.Playback.AutoMix.AutoMixLog.Write($"model {label}: CPU session in {watch.ElapsedMilliseconds} ms");
        return new ModelLease(cpuSession, 0, cpuSession.Dispose);
    }

    internal static SessionOptions CreateOptions(ModelDescriptor descriptor, int vocalThreads)
    {
        var options = new SessionOptions
        {
            IntraOpNumThreads = descriptor.Id == ModelCatalog.VocalId ? vocalThreads : Math.Clamp(Environment.ProcessorCount / 4, 1, 4),
            InterOpNumThreads = 1,
            ExecutionMode = ExecutionMode.ORT_SEQUENTIAL,
            GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
            LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR,
            EnableCpuMemArena = false,
            EnableMemoryPattern = false
        };
        options.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
        return options;
    }

    private static string? ValidateShape(InferenceSession session, ModelDescriptor descriptor)
    {
        if (!session.InputMetadata.TryGetValue(descriptor.InputName, out var input))
            return $"模型缺少输入 {descriptor.InputName}";
        var dims = input.Dimensions;
        if (dims.Length != descriptor.InputShape.Length) return "模型输入维度不符";
        for (var i = 0; i < dims.Length; i++)
            if (descriptor.InputShape[i] >= 0 && dims[i] >= 0 && dims[i] != descriptor.InputShape[i])
                return $"模型输入形状不符 [{string.Join(",", dims)}]";
        foreach (var output in descriptor.OutputNames)
            if (!session.OutputMetadata.ContainsKey(output)) return $"模型缺少输出 {output}";
        return null;
    }

    private static void Post(Action action)
    {
        try
        {
            if (Dispatcher.UIThread.CheckAccess()) action();
            else Dispatcher.UIThread.Post(action);
        }
        catch
        {
            action();
        }
    }

    private sealed class SessionSlot
    {
        public readonly SemaphoreSlim Gate = new(1, 1);
        public ModelLease? Owned;
        public InferenceSession? Session => Owned?.Session;
        public int Users;
        public Timer? IdleTimer;
    }
}

public sealed class ModelLease : IDisposable
{
    private Action? _release;
    internal ModelLease(InferenceSession session, int beatPauseMs, Action release)
    {
        Session = session;
        BeatPauseMs = beatPauseMs;
        _release = release;
    }

    public InferenceSession Session { get; }
    public int BeatPauseMs { get; }
    public void Dispose() => Interlocked.Exchange(ref _release, null)?.Invoke();
}
