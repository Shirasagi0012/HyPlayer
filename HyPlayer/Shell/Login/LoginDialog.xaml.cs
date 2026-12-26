using System.Threading.Tasks;
using Windows.System;
using Windows.UI.Xaml;
using Windows.UI.Xaml.Controls;
using Windows.UI.Xaml.Input;
using InfoBarSeverity = Microsoft.UI.Xaml.Controls.InfoBarSeverity;

namespace HyPlayer.Shell.Login;

public sealed partial class LoginDialog : ContentDialog
{
    private readonly ShellLoginService _loginService;
    private bool _isPasswordLoginRunning;

    public LoginDialog(ShellLoginService loginService)
    {
        _loginService = loginService;
        InitializeComponent();

        PrimaryButtonClick += OnPrimaryButtonClick;
        Closed += OnDialogClosed;
    }

    private async void OnPrimaryButtonClick(ContentDialog sender, ContentDialogButtonClickEventArgs args)
    {
        var deferral = args.GetDeferral();
        args.Cancel = true;
        try
        {
            await SubmitPasswordLoginAsync();
        }
        finally
        {
            deferral.Complete();
        }
    }

    private void OnDialogClosed(ContentDialog sender, ContentDialogClosedEventArgs args)
    {
        PrimaryButtonClick -= OnPrimaryButtonClick;
        Closed -= OnDialogClosed;
    }

    private void TextBoxAccount_OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) TextBoxPassword.Focus(FocusState.Keyboard);
    }

    private void TextBoxPassword_OnKeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == VirtualKey.Enter) _ = SubmitPasswordLoginAsync();
    }

    private async Task SubmitPasswordLoginAsync()
    {
        if (_isPasswordLoginRunning) return;

        _isPasswordLoginRunning = true;
        IsPrimaryButtonEnabled = false;
        PrimaryButtonText = "登录中......";
        try
        {
            var result = await _loginService.LoginWithPasswordAsync(TextBoxAccount.Text, TextBoxPassword.Password);
            if (result.IsSuccess) return;

            InfoBarLoginHint.IsOpen = true;
            InfoBarLoginHint.Title = "登录失败";
            InfoBarLoginHint.Severity = InfoBarSeverity.Warning;
            InfoBarLoginHint.Message = result.ErrorMessage is null
                ? "登录失败"
                : "登录失败 " + result.ErrorMessage;
        }
        finally
        {
            _isPasswordLoginRunning = false;
            PrimaryButtonText = "登录";
            IsPrimaryButtonEnabled = true;
        }
    }
}
