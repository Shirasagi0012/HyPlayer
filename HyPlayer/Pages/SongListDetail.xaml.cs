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
using Windows.ApplicationModel.DataTransfer;

namespace HyPlayer.Pages;

/// <summary>
/// Displays a playlist and its songs inside the main navigation frame.
/// </summary>
public sealed partial class SongListDetail : UserControl
{
    private readonly INotificationService _notification =
        Ioc.Default.GetRequiredService<INotificationService>();
    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();
    private DataTransferManager? _dataTransferManager;

    public SongListViewModel ViewModel => (SongListViewModel)DataContext!;
    public bool ListHeaderAcrylicBlur => _setting.listHeaderAcrylicBlur;

    public SongListDetail()
    {
        InitializeComponent();
        DataContext = Ioc.Default.GetRequiredService<SongListViewModel>();
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    private void DataTransferManagerOnDataRequested(DataTransferManager sender, DataRequestedEventArgs args)
    {
        var data = new DataPackage();
        data.Properties.Title = ViewModel.PlayList.Name;
        data.SetWebLink(new Uri("https://music.163.com/#/playlist?id=" + ViewModel.PlayList.PlaylistId));
        args.Request.Data = data;
    }

    private void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        if (_dataTransferManager is null)
            return;

        _dataTransferManager.DataRequested -= DataTransferManagerOnDataRequested;
        _dataTransferManager = null;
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
            if (_dataTransferManager is null)
            {
                // PORT-TODO(Stage 1): GetForCurrentView depends on a CoreWindow. If it is
                // unavailable in the unpackaged Avalonia host, adapt this call through
                // IDataTransferManagerInterop using MainWindow's HWND.
                _dataTransferManager = DataTransferManager.GetForCurrentView();
                _dataTransferManager.DataRequested += DataTransferManagerOnDataRequested;
            }

            DataTransferManager.ShowShareUI();
        }
        catch (Exception ex)
        {
            _notification.ShowMessage("无法打开系统分享", ex.Message);
        }
    }
}
