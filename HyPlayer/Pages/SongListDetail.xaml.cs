using System;
using AsyncAwaitBestPractices;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Classes;
using HyPlayer.Services.Abstractions;
using HyPlayer.ViewModels;

namespace HyPlayer.Pages;

/// <summary>
/// Displays a playlist and its songs inside the main navigation frame.
/// </summary>
public sealed partial class SongListDetail : UserControl
{
    private readonly INotificationService _notification =
        Ioc.Default.GetRequiredService<INotificationService>();
    private readonly IShareService _shareService =
        Ioc.Default.GetRequiredService<IShareService>();
    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();

    public SongListViewModel ViewModel { get; } =
        Ioc.Default.GetRequiredService<SongListViewModel>();
    public bool ListHeaderAcrylicBlur => _setting.listHeaderAcrylicBlur;
    public bool IsShareSupported => _shareService.IsSupported;

    public SongListDetail()
    {
        InitializeComponent();
        DataContext = ViewModel;
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        if (e.Parameter is NCPlayList playList)
        {
            ViewModel.PlayList = playList;
            ViewModel.LoadPageData(playList.PlaylistId, false).SafeFireAndForget();
        }
        else if (e.Parameter is not null)
        {
            ViewModel.LoadPageData(e.Parameter.ToString(), true).SafeFireAndForget();
        }
    }

    private void BtnShare_Clicked(object? sender, RoutedEventArgs e)
    {
        try
        {
            _shareService.ShowWebLink(
                new Uri("https://music.163.com/#/playlist?id=" + ViewModel.PlayList.PlaylistId),
                ViewModel.PlayList.Name);
        }
        catch (Exception ex)
        {
            _notification.ShowMessage("无法打开系统分享", ex.Message);
        }
    }
}
