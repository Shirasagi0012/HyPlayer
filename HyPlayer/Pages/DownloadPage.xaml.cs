#region

using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using System;
using Windows.System;

#endregion

// https://go.microsoft.com/fwlink/?LinkId=234238 上介绍了“空白页”项模板

namespace HyPlayer.Pages;

/// <summary>
///     可用于自身或导航至 Frame 内部的空白页。
/// </summary>
public sealed partial class DownloadPage : UserControl
{
    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();

    public DownloadPage()
    {
        InitializeComponent();
    }

    private async void OpenDownloadFolder_Click(object? sender, RoutedEventArgs e)
    {
        await Launcher.LaunchFolderPathAsync(_setting.downloadDir);
    }

}
