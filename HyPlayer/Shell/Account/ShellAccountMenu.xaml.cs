using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using HyPlayer.Domain.Navigation;
using HyPlayer.Features.Account.Services;
using HyPlayer.Shell.Login;
using HyPlayer.Shell.Navigation;
using HyPlayer.Shell.Navigation.Services;

namespace HyPlayer.Shell.Account;

public sealed partial class ShellAccountMenu : UserControl
{
    private readonly IAuthService _auth = Ioc.Default.GetRequiredService<IAuthService>();
    private readonly ShellLoginService _loginService = Ioc.Default.GetRequiredService<ShellLoginService>();
    private readonly IAppNavigator _navigator = Ioc.Default.GetRequiredService<IAppNavigator>();

    public NavigationShellViewModel NavigationShell { get; } =
        Ioc.Default.GetRequiredService<NavigationShellViewModel>();

    public ShellAccountMenu()
    {
        InitializeComponent();
    }

    private async void OpenProfile_Click(object? sender, RoutedEventArgs e)
    {
        if (!_auth.IsLoggedIn)
        {
            await _loginService.ShowLoginRequiredDialogAsync();
            return;
        }

        await _navigator.NavigateAsync(new AppRoute.Me());
    }

    private async void Relogin_Click(object? sender, RoutedEventArgs e) =>
        await _loginService.ShowReloginDialogAsync();

    private async void OpenSettings_Click(object? sender, RoutedEventArgs e) =>
        await _navigator.NavigateAsync(new AppRoute.Settings());

    private async void SignOut_Click(object? sender, RoutedEventArgs e)
    {
        var dialog = new FAContentDialog
        {
            Title = "退出登录",
            Content = "确定要退出当前账号吗？",
            PrimaryButtonText = "退出登录",
            CloseButtonText = "取消",
            DefaultButton = FAContentDialogButton.Close
        };
        try
        {
            if (await dialog.ShowAsync() != FAContentDialogResult.Primary) return;
        }
        catch
        {
            return;
        }

        await _loginService.LogoutAsync();
    }
}
