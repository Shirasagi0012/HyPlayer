#region

using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using HyPlayer.Services.Abstractions;
using System;
using System.IO;

#endregion

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace HyPlayer.Pages;

/// <summary>
///     可用于自身或导航至 Frame 内部的空白页。
/// </summary>
public sealed partial class DownloadPage : UserControl
{
    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();

    public DownloadPage()
    {
        InitializeComponent();
    }

    private async void OpenDownloadFolder_Click(object? sender, RoutedEventArgs e)
    {
        var launcher = TopLevel.GetTopLevel(this)?.Launcher;
        if (string.IsNullOrWhiteSpace(_setting.downloadDir) ||
            launcher is null ||
            !await launcher.LaunchDirectoryInfoAsync(new DirectoryInfo(_setting.downloadDir)))
        {
            _notification.ShowMessage("无法打开下载目录", "请确认下载目录存在且当前平台支持文件管理器");
        }
    }

}
