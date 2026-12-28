using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input.Platform;
using Avalonia.Platform.Storage;

namespace HyPlayer.Platform.SystemServices;

/// <summary>
/// Cross-platform Avalonia TopLevel bridge for clipboard, URI launching, and file/folder pickers.
/// </summary>
public static class AvaloniaPlatformBridge
{
    private static WeakReference<Control>? _activityView;

    internal static void TrackActivityView(Control view)
    {
        view.AttachedToVisualTree += (_, _) => _activityView = new(view);
        view.DetachedFromVisualTree += (_, _) =>
        {
            if (_activityView?.TryGetTarget(out var current) == true && ReferenceEquals(current, view))
                _activityView = null;
        };
    }

    public static TopLevel? TryGetMainTopLevel()
    {
        if (Avalonia.Application.Current?.ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = desktop.Windows.FirstOrDefault(w => w.IsActive) ?? desktop.MainWindow;
            if (window is not null)
                return TopLevel.GetTopLevel(window);
        }

        return _activityView?.TryGetTarget(out var view) == true ? TopLevel.GetTopLevel(view) : null;
    }

    public static async Task<bool> TryCopyTextAsync(string text)
    {
        var clipboard = TryGetMainTopLevel()?.Clipboard;
        if (clipboard is null)
            return false;

        await clipboard.SetTextAsync(text);
        return true;
    }

    public static async Task<bool> TryLaunchUriAsync(Uri uri)
    {
        var launcher = TryGetMainTopLevel()?.Launcher;
        if (launcher is null)
            return false;

        return await launcher.LaunchUriAsync(uri);
    }

    public static async Task<bool> TryLaunchFolderPathAsync(string folderPath)
    {
        if (string.IsNullOrWhiteSpace(folderPath))
            return false;

        try
        {
            System.IO.Directory.CreateDirectory(folderPath);
            var topLevel = TryGetMainTopLevel();
            if (topLevel is null)
                return false;

            return await topLevel.Launcher.LaunchDirectoryInfoAsync(new System.IO.DirectoryInfo(folderPath));
        }
        catch
        {
            return false;
        }
    }

    public static async Task<bool> TryLaunchFilePathAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !System.IO.File.Exists(filePath))
            return false;

        try
        {
            var topLevel = TryGetMainTopLevel();
            if (topLevel is null)
                return false;

            return await topLevel.Launcher.LaunchFileInfoAsync(new System.IO.FileInfo(filePath));
        }
        catch
        {
            return false;
        }
    }

    public static async Task<IReadOnlyList<string>> PickLocalAudioFilesAsync()
    {
        var storageProvider = TryGetMainTopLevel()?.StorageProvider;
        if (storageProvider is null || !storageProvider.CanOpen)
            return [];

        var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = "选择本地音频文件",
            AllowMultiple = true,
            FileTypeFilter =
            [
                new FilePickerFileType("音频文件")
                {
                    Patterns = ["*.flac", "*.mp3", "*.ncm", "*.ape", "*.m4a", "*.wav", "*.ogg", "*.opus", "*.aac"]
                }
            ]
        });

        return files
            .Select(f => f.TryGetLocalPath())
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Select(p => p!)
            .ToList();
    }

    public static async Task<string?> PickFolderAsync(string title = "选择文件夹")
    {
        var storageProvider = TryGetMainTopLevel()?.StorageProvider;
        if (storageProvider is null || !storageProvider.CanPickFolder)
            return null;

        var folders = await storageProvider.OpenFolderPickerAsync(new FolderPickerOpenOptions
        {
            Title = title,
            AllowMultiple = false
        });

        return folders.FirstOrDefault()?.TryGetLocalPath();
    }

    public static async Task<string?> PickFileAsync(string title, string filterName, IReadOnlyList<string> patterns)
    {
        var storageProvider = TryGetMainTopLevel()?.StorageProvider;
        if (storageProvider is null || !storageProvider.CanOpen)
            return null;

        var files = await storageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
        {
            Title = title,
            AllowMultiple = false,
            FileTypeFilter =
            [
                new FilePickerFileType(filterName)
                {
                    Patterns = patterns
                }
            ]
        });

        return files.FirstOrDefault()?.TryGetLocalPath();
    }
}
