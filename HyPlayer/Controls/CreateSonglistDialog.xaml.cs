using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using HyPlayer.NeteaseApi;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Playlist;
using HyPlayer.Pages;
using HyPlayer.Services.Abstractions;

namespace HyPlayer.Controls;

public sealed partial class CreateSonglistDialog : FAContentDialog
{
    protected override System.Type StyleKeyOverride => typeof(FAContentDialog);

    public CreateSonglistDialog()
    {
        InitializeComponent();
    }

    private async void ContentDialog_PrimaryButtonClick(
        FAContentDialog sender,
        FAContentDialogButtonClickEventArgs args)
    {
        var api = Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
        var realIpBackup = api.Option.XRealIP;
        // This request would return with a 250 error without RealIP set.
        api.Option.XRealIP = "118.88.88.88";

        var result = await api.RequestAsync(
            NeteaseApis.PlaylistCreateApi,
            new PlaylistCreateRequest
            {
                Name = SonglistTitle.Text,
                Privacy = PrivateCheckBox.IsChecked == true ? 10 : 0
            });
        if (result.IsError)
            Ioc.Default.GetRequiredService<INotificationService>()
                .ShowMessage("创建失败", result.Error.Message);

        Ioc.Default.GetRequiredService<INotificationService>().ShowMessage("创建成功");
        _ = ((BasePage)Ioc.Default.GetRequiredService<IUIStateService>().PageBase!).LoadSongList();
        api.Option.XRealIP = realIpBackup;
    }

    private void ContentDialog_SecondaryButtonClick(
        FAContentDialog sender,
        FAContentDialogButtonClickEventArgs args)
    {
        Hide();
    }
}
