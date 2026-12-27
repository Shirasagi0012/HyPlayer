using System.Collections.Specialized;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Application.Loading;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Downloads.Services;
using HyPlayer.Platform.SystemServices;
using HyPlayer.UI.Lists;
using ObservableCollections;

namespace HyPlayer.Features.Downloads;

public sealed partial class DownloadPage : UserControl
{
    private readonly IDownloadService _downloadService = Ioc.Default.GetRequiredService<IDownloadService>();
    private readonly DownloadSettings _setting = Ioc.Default.GetRequiredService<DownloadSettings>();
    private readonly LoadState _load = new("下载任务") { EmptyText = "还没有下载任务" };

    public DownloadPage()
    {
        InitializeComponent();
        DataContext = this;
        EmptyState.State = _load;
        Loaded += DownloadPage_Loaded;
        Unloaded += DownloadPage_Unloaded;
    }

    public NotifyCollectionChangedSynchronizedViewList<DownloadObject> Downloads => DownloadManager.DownloadListsView;

    private void DownloadPage_Loaded(object? sender, RoutedEventArgs e)
    {
        ((INotifyCollectionChanged)DownloadManager.DownloadListsView).CollectionChanged += Downloads_CollectionChanged;
        RefreshEmptyState();
    }

    private void DownloadPage_Unloaded(object? sender, RoutedEventArgs e)
    {
        ((INotifyCollectionChanged)DownloadManager.DownloadListsView).CollectionChanged -= Downloads_CollectionChanged;
    }

    private void Downloads_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (Dispatcher.UIThread.CheckAccess())
            RefreshEmptyState();
        else
            Dispatcher.UIThread.Post(RefreshEmptyState);
    }

    private void RefreshEmptyState()
    {
        var isEmpty = DownloadManager.DownloadLists.Count == 0;
        if (isEmpty == _load.IsEmpty && (isEmpty || _load.IsLoaded))
            return;

        if (isEmpty)
            _load.ShowEmpty();
        else
            _load.ShowLoaded();
    }

    private void DownloadItem_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsRightButtonPressed) return;
        if (sender is Control control && control.DataContext is DownloadObject downloadObject)
        {
            SongPlaylistMenu.ForSong(downloadObject.ProviderSong)?.ShowAt(control);
            e.Handled = true;
        }
    }

    private async void OpenDownloadFolder_Click(object? sender, RoutedEventArgs e)
    {
        await AvaloniaPlatformBridge.TryLaunchFolderPathAsync(_setting.DownloadDirectory);
    }

    private void Button_CleanAll_Click(object? sender, RoutedEventArgs e)
    {
        _downloadService.ClearCompleted();
    }

    private void PauseBtn_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is not DownloadObject downloadObject) return;
        switch (downloadObject.Status)
        {
            case DownloadObject.DownloadStatus.Downloading or DownloadObject.DownloadStatus.Queueing:
                _downloadService.Pause(downloadObject);
                break;
            case DownloadObject.DownloadStatus.Paused:
                _downloadService.Resume(downloadObject);
                break;
            case DownloadObject.DownloadStatus.Error:
                _downloadService.Retry(downloadObject);
                break;
        }
    }

    private void RemoveBtn_Click(object? sender, RoutedEventArgs e)
    {
        if ((sender as Button)?.DataContext is not DownloadObject downloadObject) return;
        _downloadService.Remove(downloadObject);
    }

    private void PauseAllBtn_Click(object? sender, RoutedEventArgs e)
    {
        _downloadService.PauseAll();
    }

    private void Resume_All(object? sender, RoutedEventArgs e)
    {
        _downloadService.ResumeAll();
    }
}
