using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Features.Account.Services;
using HyPlayer.Shell.Login;
using HyPlayer.Shell.Navigation;

namespace HyPlayer.Features.Welcome;

public sealed partial class Welcome : UserControl
{
    private readonly IAuthService _auth = Ioc.Default.GetRequiredService<IAuthService>();
    private readonly ShellLoginService _loginService = Ioc.Default.GetRequiredService<ShellLoginService>();
    private readonly NavigationShellViewModel _navigationShell =
        Ioc.Default.GetRequiredService<NavigationShellViewModel>();

    public Welcome()
    {
        InitializeComponent();
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        _auth.LoginCompleted += Auth_LoginCompleted;
        _navigationShell.PropertyChanged += NavigationShell_PropertyChanged;
        ApplyLoginState();
    }

    private void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        _auth.LoginCompleted -= Auth_LoginCompleted;
        _navigationShell.PropertyChanged -= NavigationShell_PropertyChanged;
        LoginPendingRing.IsActive = false;
    }

    private void Auth_LoginCompleted(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(ApplyLoginState);
    }

    private void NavigationShell_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(NavigationShellViewModel.AutoLoginState))
            Dispatcher.UIThread.Post(ApplyLoginState);
    }

    private void ApplyLoginState()
    {
        var state = _navigationShell.AutoLoginState;
        var isLoggedIn = _auth.IsLoggedIn;
        TBHINT.Text = isLoggedIn ? "点击侧边按钮开始吧~" : "欢迎使用 HyPlayer!";
        TBSettingsHint.Text = state switch
        {
            _ when isLoggedIn => "推荐您进入设置进行个性化",
            AutoLoginState.Pending => "正在连接至网易云，网络较慢时可能需要一些时间，请稍候",
            AutoLoginState.Unreachable => "自动登录未完成，可能是网络较慢或登录已失效。网络恢复后会自动重试，也可以点击「重试」",
            _ => "推荐您在登录后进入设置进行个性化"
        };
        LoginBtn.IsVisible = !isLoggedIn && state == AutoLoginState.None;
        LoginPendingRing.IsActive = state == AutoLoginState.Pending;
        LoginPendingPanel.IsVisible = state == AutoLoginState.Pending;
        LoginRetryPanel.IsVisible = state == AutoLoginState.Unreachable;
    }

    private async void LoginBtn_Click(object? sender, RoutedEventArgs e)
    {
        await _loginService.ShowLoginRequiredDialogAsync();
    }

    private async void RetryBtn_Click(object? sender, RoutedEventArgs e)
    {
        await _loginService.RetrySavedLoginAsync();
    }

    private async void ReloginBtn_Click(object? sender, RoutedEventArgs e)
    {
        await _loginService.ShowReloginDialogAsync();
    }
}
