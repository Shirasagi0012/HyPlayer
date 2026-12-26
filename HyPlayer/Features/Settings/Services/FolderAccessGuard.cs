#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Media;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using HyPlayer.Application.Navigation;
using HyPlayer.Application.Threading;
using HyPlayer.Domain.Navigation;
using HyPlayer.Domain.Settings;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Platform.Storage;

namespace HyPlayer.Features.Settings.Services;

public static class FolderAccessGuard
{
    private static readonly TimeSpan DialogRetryDelay = TimeSpan.FromSeconds(3);
    private static int _watching;
    private static int _checking;

    public static void RefreshPath(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return;
        Ioc.Default.GetRequiredService<IBackgroundTaskRunner>().Forget(
            RefreshPathAsync(path), "refresh folder access");
    }

    public static async Task RefreshPathAsync(string path)
    {
        await FolderAccess.ProbeAsync(path).ConfigureAwait(false);
        await Ioc.Default.GetRequiredService<IUIThreadDispatcher>().TryRunAsync(() =>
        {
            var download = Ioc.Default.GetRequiredService<DownloadSettings>();
            var library = Ioc.Default.GetRequiredService<LocalLibrarySettings>();
            var playback = Ioc.Default.GetRequiredService<PlaybackSettings>();
            if (FolderAccess.IsSamePath(path, download.CustomDownloadDirectory))
            {
                download.NotifyDirectoryAccessChanged();
                library.NotifyDownloadDirectoryChanged();
            }
            if (FolderAccess.IsSamePath(path, library.CustomSearchDirectory))
                library.NotifyDirectoryAccessChanged();
            if (FolderAccess.IsSamePath(path, playback.CustomCacheDirectory))
                playback.NotifyDirectoryAccessChanged();
        }).ConfigureAwait(false);
    }

    public static async Task<bool> EnsureWritableAsync(string folderPath, string what)
    {
        if (await CanWriteAsync(folderPath)) return true;
        var dialog = new FAContentDialog
        {
            Title = "无法写入所选文件夹",
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = $"HyPlayer 没有「{folderPath}」的写入权限，{what}将无法保存到这里。\n\n" +
                       "请换一个具有写入权限的文件夹，或检查该目录的文件系统权限后再试。"
            },
            PrimaryButtonText = "重新选择",
            CloseButtonText = "取消",
            DefaultButton = FAContentDialogButton.Primary
        };
        await dialog.ShowAsync();
        return false;
    }

    public static async Task CheckSavedFoldersAsync()
    {
        if (Interlocked.Exchange(ref _watching, 1) == 0)
            FolderAccess.AccessLost += OnAccessLost;
        if (Interlocked.Exchange(ref _checking, 1) == 1) return;
        try
        {
            await Ioc.Default.GetRequiredService<DownloadSettings>().EnsureDefaultDownloadDirectoryAsync();
            await PromptLostFoldersAsync();
        }
        finally
        {
            Volatile.Write(ref _checking, 0);
        }
    }

    private static void OnAccessLost(string path)
    {
        Ioc.Default.GetRequiredService<IBackgroundTaskRunner>().Forget(
            Ioc.Default.GetRequiredService<IUIThreadDispatcher>().TryRunAsync(CheckSavedFoldersAsync),
            "check saved folder access");
    }

    private static async Task PromptLostFoldersAsync()
    {
        var lost = new List<string>();
        await AddIfLostAsync(lost, "缓存目录",
            Ioc.Default.GetRequiredService<PlaybackSettings>().CustomCacheDirectory);
        await AddIfLostAsync(lost, "下载目录",
            Ioc.Default.GetRequiredService<DownloadSettings>().CustomDownloadDirectory);
        await AddIfLostAsync(lost, "本地音乐搜索目录",
            Ioc.Default.GetRequiredService<LocalLibrarySettings>().CustomSearchDirectory);
        if (lost.Count == 0) return;

        await Task.Delay(DialogRetryDelay);
        var dialog = new FAContentDialog
        {
            Title = "部分文件夹无法访问",
            Content = new TextBlock
            {
                TextWrapping = TextWrapping.Wrap,
                Text = "以下自定义文件夹已失去访问权限，暂时改用默认位置：\n\n" + string.Join("\n", lost) +
                       "\n\n在 设置 → 存储设置 中重新选择一次这些文件夹即可恢复。"
            },
            PrimaryButtonText = "去设置",
            CloseButtonText = "稍后",
            DefaultButton = FAContentDialogButton.Primary
        };
        for (var attempt = 0; attempt < 40; attempt++)
        {
            FAContentDialogResult result;
            try
            {
                result = await dialog.ShowAsync();
            }
            catch
            {
                await Task.Delay(DialogRetryDelay);
                continue;
            }

            if (result == FAContentDialogResult.Primary &&
                Ioc.Default.GetService<IAppRouteNavigator>() is { } navigator)
                await navigator.NavigateAsync(new AppRoute.Settings());
            return;
        }
    }

    private static Task<bool> CanWriteAsync(string folderPath)
    {
        return Task.Run(() =>
        {
            try
            {
                if (string.IsNullOrWhiteSpace(folderPath)) return false;
                Directory.CreateDirectory(folderPath);
                var probePath = Path.Combine(folderPath, $".hyplayer_access_{Guid.NewGuid():N}.tmp");
                using (File.Create(probePath)) { }
                File.Delete(probePath);
                return true;
            }
            catch
            {
                return false;
            }
        });
    }

    private static async Task AddIfLostAsync(List<string> lost, string name, string? customPath)
    {
        if (customPath is null) return;
        await RefreshPathAsync(customPath);
        if (FolderAccess.IsUsable(customPath)) return;
        lost.Add($"• {name}：{customPath}");
    }
}
