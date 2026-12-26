using System;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using HyPlayer.Application.Loading;
using HyPlayer.Application.Notifications;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;

namespace HyPlayer.UI.Dialogs;

public sealed partial class CreateSonglistDialog : FAContentDialog
{
    protected override Type StyleKeyOverride => typeof(FAContentDialog);

    public CreateSonglistDialog()
    {
        InitializeComponent();
    }

    private async void ContentDialog_PrimaryButtonClick(FAContentDialog sender,
        FAContentDialogButtonClickEventArgs args)
    {
        try
        {
            await Ioc.Default.GetRequiredService<IContainerManagementProvidable>()
                .CreateContainerAsync(SonglistTitle.Text ?? string.Empty, PrivateCheckBox.IsChecked is true);
            Ioc.Default.GetRequiredService<INotificationService>().ShowMessage("创建成功");
            Ioc.Default.GetRequiredService<IPlaylistCollectionChangeNotifier>().NotifyChanged();
        }
        catch (Exception ex)
        {
            Ioc.Default.GetRequiredService<INotificationService>().ShowFailure("创建失败", ex);
        }
    }

    private void ContentDialog_SecondaryButtonClick(FAContentDialog sender, FAContentDialogButtonClickEventArgs args)
    {
        Hide();
    }
}
