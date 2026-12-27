using System;
using System.ComponentModel;
using System.IO;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using HyPlayer.Application.Notifications;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Platform.SystemServices;
using HyPlayer.PlayCore.Abstraction.Models;
using HyPlayer.UI.Lists;
using QRCoder;

namespace HyPlayer.Features.ListenTogether;

public sealed partial class ListenTogetherPage : UserControl
{
    private readonly IBackgroundTaskRunner _taskRunner = Ioc.Default.GetRequiredService<IBackgroundTaskRunner>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private int _qrVersion;

    public ListenTogetherPage()
    {
        InitializeComponent();
        DataContext = this;
        SizeChanged += OnPageSizeChanged;
    }

    public IListenTogetherService Service { get; } = Ioc.Default.GetRequiredService<IListenTogetherService>();

    private void OnPageSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var narrow = e.NewSize.Width < 900;
        Grid.SetColumnSpan(DualCard, narrow ? 2 : 1);
        Grid.SetColumn(MultiCard, narrow ? 0 : 1);
        Grid.SetRow(MultiCard, narrow ? 1 : 0);
        Grid.SetColumnSpan(MultiCard, narrow ? 2 : 1);
        Grid.SetRow(JoinCard, narrow ? 2 : 1);
        Grid.SetColumnSpan(RoomCard, narrow ? 2 : 1);
        Grid.SetColumn(InviteCard, narrow ? 0 : 1);
        Grid.SetRow(InviteCard, narrow ? 1 : 0);
        Grid.SetColumnSpan(InviteCard, narrow ? 2 : 1);
    }

    private void Page_Loaded(object? sender, RoutedEventArgs e)
    {
        Service.PropertyChanged += Service_PropertyChanged;
        UpdateRoomLabels();
        RefreshQr();
        if (Service.IsIdle)
            _taskRunner.Forget(Service.RefreshExistingRoomAsync(), "check existing listen together room");
    }

    private void Page_Unloaded(object? sender, RoutedEventArgs e)
    {
        Service.PropertyChanged -= Service_PropertyChanged;
        _qrVersion++;
    }

    private void Service_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (e.PropertyName is nameof(IListenTogetherService.IsMulti) or nameof(IListenTogetherService.IsHost))
                UpdateRoomLabels();
            if (e.PropertyName == nameof(IListenTogetherService.ShareLink))
                RefreshQr();
        });
    }

    private void UpdateRoomLabels()
    {
        ModeTitleText.Text = Service.IsMulti ? "多人一起听" : "双人一起听";
        RoleTextBlock.Text = Service.IsHost ? "你的身份：房主" : "你的身份：成员";
        EndRoomButton.Content = Service.IsMulti ? "退出房间" : "结束一起听";
    }

    private void RefreshQr()
    {
        var version = ++_qrVersion;
        var link = Service.ShareLink;
        if (string.IsNullOrEmpty(link))
        {
            QrImage.Source = null;
            return;
        }

        _taskRunner.Forget(ShowQrAsync(link, version), "render listen together qr code");
    }

    private async Task ShowQrAsync(string link, int version)
    {
        var bytes = await Task.Run(() =>
        {
            using var generator = new QRCodeGenerator();
            using var data = generator.CreateQrCode(link, QRCodeGenerator.ECCLevel.M);
            return new PngByteQRCode(data).GetGraphic(8);
        });
        if (version != _qrVersion) return;

        using var ms = new MemoryStream(bytes);
        var bitmap = new Bitmap(ms);
        await Dispatcher.UIThread.InvokeAsync(() =>
        {
            if (version == _qrVersion)
                QrImage.Source = bitmap;
        });
    }

    private void MultiQueueItem_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsRightButtonPressed) return;
        if (sender is Control control && control.DataContext is ProviderMultiListenTogetherQueueItem item)
        {
            SongPlaylistMenu.ForId(item.ItemId)?.ShowAt(control);
            e.Handled = true;
        }
    }

    private void CreateRoom_Click(object? sender, RoutedEventArgs e)
    {
        _taskRunner.Forget(Service.CreateRoomAsync(), "create listen together room");
    }

    private void CreateMultiRoom_Click(object? sender, RoutedEventArgs e)
    {
        _taskRunner.Forget(Service.CreateMultiRoomAsync(), "create multi listen together room");
    }

    private void RequestSkip_Click(object? sender, RoutedEventArgs e)
    {
        _taskRunner.Forget(Service.RequestSkipAsync(), "request skip in multi listen together room");
    }

    private void JoinRoom_Click(object? sender, RoutedEventArgs e)
    {
        InviteError.IsVisible = false;
        _taskRunner.Forget(JoinAsync(InviteBox.Text ?? string.Empty), "join listen together room");
    }

    private async Task JoinAsync(string text)
    {
        if (await Service.ResolveInvitationAsync(text) is not { } invitation)
        {
            await Dispatcher.UIThread.InvokeAsync(() => InviteError.IsVisible = true);
            return;
        }

        await Service.JoinRoomAsync(invitation);
    }

    private void TakeOver_Click(object? sender, RoutedEventArgs e)
    {
        _taskRunner.Forget(Service.TakeOverAsync(), "take over listen together room");
    }

    private void EndExisting_Click(object? sender, RoutedEventArgs e)
    {
        _taskRunner.Forget(ConfirmEndAsync(Service.EndExistingRoomAsync), "end existing listen together room");
    }

    private void Reconnect_Click(object? sender, RoutedEventArgs e)
    {
        _taskRunner.Forget(Service.ReconnectAsync(), "reconnect listen together room");
    }

    private async void CopyLink_Click(object? sender, RoutedEventArgs e)
    {
        if (string.IsNullOrEmpty(Service.ShareLink)) return;
        if (await AvaloniaPlatformBridge.TryCopyTextAsync(Service.ShareLink))
            _notification.ShowMessage("已复制邀请链接");
    }

    private void EndRoom_Click(object? sender, RoutedEventArgs e)
    {
        _taskRunner.Forget(Service.IsMulti
            ? ConfirmEndAsync(Service.EndRoomAsync, "退出多人一起听？", "退出后房间里的其他人可以继续听。", "退出")
            : ConfirmEndAsync(Service.EndRoomAsync), "end listen together room");
    }

    private static async Task ConfirmEndAsync(Func<Task> end, string title = "结束一起听？",
        string content = "结束后房间内所有成员都会退出。", string primary = "结束")
    {
        var dialog = new FAContentDialog
        {
            Title = title,
            Content = content,
            PrimaryButtonText = primary,
            CloseButtonText = "取消",
            DefaultButton = FAContentDialogButton.Close
        };
        if (await dialog.ShowAsync() == FAContentDialogResult.Primary) await end();
    }
}
