using System;
using System.Threading.Tasks;
using Avalonia.Input;
using FluentAvalonia.UI.Controls;

namespace HyPlayer.Shell.Login;

public sealed partial class LoginDialog : FAContentDialog
{
    private readonly ShellLoginService? _loginService;
    private bool _isPasswordLoginRunning;

    protected override Type StyleKeyOverride => typeof(FAContentDialog);

    public LoginDialog()
    {
        InitializeComponent();
    }

    public LoginDialog(ShellLoginService loginService)
    {
        _loginService = loginService;
        InitializeComponent();

        PrimaryButtonClick += OnPrimaryButtonClick;
        Closed += OnDialogClosed;
    }

    private async void OnPrimaryButtonClick(FAContentDialog sender, FAContentDialogButtonClickEventArgs args)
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

    private void OnDialogClosed(FAContentDialog sender, FAContentDialogClosedEventArgs args)
    {
        PrimaryButtonClick -= OnPrimaryButtonClick;
        Closed -= OnDialogClosed;
    }

    private void TextBoxAccount_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) TextBoxPassword.Focus();
    }

    private void TextBoxPassword_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) _ = SubmitPasswordLoginAsync();
    }

    private async Task SubmitPasswordLoginAsync()
    {
        if (_isPasswordLoginRunning || _loginService is null) return;

        _isPasswordLoginRunning = true;
        IsPrimaryButtonEnabled = false;
        PrimaryButtonText = "登录中......";
        try
        {
            var result = await _loginService.LoginWithPasswordAsync(
                TextBoxAccount.Text ?? string.Empty,
                TextBoxPassword.Text ?? string.Empty);
            if (result.IsSuccess) return;

            InfoBarLoginHint.IsOpen = true;
            InfoBarLoginHint.Title = "登录失败";
            InfoBarLoginHint.Severity = FAInfoBarSeverity.Warning;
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
