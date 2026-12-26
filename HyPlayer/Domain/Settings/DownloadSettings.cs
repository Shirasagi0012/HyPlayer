using System;
using System.IO;
using System.Threading.Tasks;
using HyPlayer.Platform.AppData;
using HyPlayer.Platform.Storage;
using HyPlayer.Features.Settings.Services;

namespace HyPlayer.Domain.Settings;

public partial class DownloadSettings : SettingsBase
{
    private static string? _defaultDownloadDirectory;

    protected override string SectionName => "download";

    public bool WriteDownloadFileInfo
    {
        get => GetSettings(nameof(WriteDownloadFileInfo), true);
        set => SetSettings(nameof(WriteDownloadFileInfo), value);
    }

    public bool Write163Info
    {
        get => GetSettings(nameof(Write163Info), true);
        set => SetSettings(nameof(Write163Info), value);
    }

    public OccupySolution DownloadNameOccupySolution
    {
        get => GetSettings(nameof(DownloadNameOccupySolution), OccupySolution.Skip);
        set => SetSettings(nameof(DownloadNameOccupySolution), value);
    }

    public string? CustomDownloadDirectory =>
        TryGetSettings<string>(nameof(DownloadDirectory), out var value) && !string.IsNullOrWhiteSpace(value)
            ? value
            : null;

    public string DownloadDirectory
    {
        get => CustomDownloadDirectory is { } custom && FolderAccess.IsUsable(custom)
            ? custom
            : _defaultDownloadDirectory ?? AppData.Current.GetRootPath(AppDataArea.Cache);
        set
        {
            FolderAccess.Forget(CustomDownloadDirectory);
            FolderAccess.Forget(value);
            if (!SetSettings(nameof(DownloadDirectory), value))
                OnPropertyChanged();
            OnPropertyChanged(nameof(DownloadDirectoryIsCustom));
            FolderAccessGuard.RefreshPath(value);
        }
    }

    public bool DownloadDirectoryIsCustom =>
        CustomDownloadDirectory is { } custom && FolderAccess.IsUsable(custom) &&
        !FolderAccess.IsSamePath(custom, _defaultDownloadDirectory);

    public void ResetDownloadDirectory()
    {
        FolderAccess.Forget(CustomDownloadDirectory);
        if (!SetSettings<string?>(nameof(DownloadDirectory), null, nameof(DownloadDirectory)))
            OnPropertyChanged(nameof(DownloadDirectory));
        OnPropertyChanged(nameof(DownloadDirectoryIsCustom));
    }

    internal void NotifyDirectoryAccessChanged()
    {
        OnPropertyChanged(nameof(DownloadDirectory));
        OnPropertyChanged(nameof(DownloadDirectoryIsCustom));
    }

    public async Task EnsureDefaultDownloadDirectoryAsync()
    {
        if (_defaultDownloadDirectory is not null)
            return;

        await GetDefaultDownloadDirectoryAsync();
        if (_defaultDownloadDirectory is null)
            return;

        OnPropertyChanged(nameof(DownloadDirectory));
        OnPropertyChanged(nameof(DownloadDirectoryIsCustom));
    }

    public Task<string> GetDefaultDownloadDirectoryAsync()
    {
        if (_defaultDownloadDirectory is { } known)
            return Task.FromResult(known);

        try
        {
            var path = Path.Combine(AppData.Current.GetDefaultMusicDirectory(), nameof(HyPlayer));
            Directory.CreateDirectory(path);
            return Task.FromResult(_defaultDownloadDirectory = path);
        }
        catch
        {
            return Task.FromResult(AppData.Current.GetRootPath(AppDataArea.Cache));
        }
    }

    public async Task<string> GetDownloadDirectoryAsync()
    {
        if (CustomDownloadDirectory is { } custom && await FolderAccess.ProbeAsync(custom) &&
            FolderAccess.IsSamePath(custom, CustomDownloadDirectory))
            return custom;

        return await GetDefaultDownloadDirectoryAsync();
    }

    public string DownloadFileName
    {
        get => GetSettings(nameof(DownloadFileName), "{$SINGER} - {$SONGNAME}");
        set => SetSettings(nameof(DownloadFileName), value);
    }

    public string DownloadAudioRate
    {
        get => GetSettings(nameof(DownloadAudioRate), "hires");
        set => SetSettings(nameof(DownloadAudioRate), value);
    }

    public bool PreferDolbyAtmos
    {
        get => GetSettings(nameof(PreferDolbyAtmos), false);
        set => SetSettings(nameof(PreferDolbyAtmos), value);
    }

    public bool PreferDownloadedFile
    {
        get => GetSettings(nameof(PreferDownloadedFile), true);
        set => SetSettings(nameof(PreferDownloadedFile), value);
    }

    public int MaxDownloadCount
    {
        get => GetSettings(nameof(MaxDownloadCount), 1);
        set => SetSettings(nameof(MaxDownloadCount), value);
    }
}
