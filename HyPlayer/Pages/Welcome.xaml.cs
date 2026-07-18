using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Services.Abstractions;
using System;

// The Blank Page item template is documented at https://go.microsoft.com/fwlink/?LinkId=234238

namespace HyPlayer.Pages;

/// <summary>
///     An empty page that can be used on its own or navigated to within a Frame.
/// </summary>
public sealed partial class Welcome : UserControl
{
    private readonly IAuthService _auth = Ioc.Default.GetRequiredService<IAuthService>();
    private readonly IUIStateService _uiState = Ioc.Default.GetRequiredService<IUIStateService>();

    public Welcome()
    {
        InitializeComponent();
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        if (_auth.IsLoggedIn)
            TBHINT.Text = "点击侧边按钮开始吧~";
    }

    private void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        ImageE.Source = null;
    }

    private async void LoginBtn_Click(object? sender, RoutedEventArgs e)
    {
        if (_uiState.PageBase is not BasePage content)
            throw new InvalidOperationException("The welcome page requires an active BasePage host.");

        await content.DialogPreLoginHint.ShowAsync();
    }
}
