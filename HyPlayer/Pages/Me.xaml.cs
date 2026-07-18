using System;
using AsyncAwaitBestPractices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Classes;
using HyPlayer.NeteaseApi;
using HyPlayer.Services.Abstractions;
using HyPlayer.ViewModels;
using Windows.Storage;

namespace HyPlayer.Pages;

/// <summary>
/// Displays a Netease user profile and its owned and subscribed playlists.
/// </summary>
public sealed partial class Me : UserControl
{
    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();
    private readonly NeteaseCloudMusicApiHandler _api =
        Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
    private readonly INotificationService _notification =
        Ioc.Default.GetRequiredService<INotificationService>();
    private readonly IAuthService _auth = Ioc.Default.GetRequiredService<IAuthService>();
    private readonly INavigationService _navigation = Ioc.Default.GetRequiredService<INavigationService>();
    private readonly IBackgroundTaskRunner _taskRunner =
        Ioc.Default.GetRequiredService<IBackgroundTaskRunner>();

    public MeViewModel ViewModel => (MeViewModel)DataContext!;
    public bool ListHeaderAcrylicBlur => _setting.listHeaderAcrylicBlur;
    public bool ItemBackgroundAcrylicBlur => _setting.itemOfListBackgroundAcrylicBlur;

    public Me()
    {
        DataContext = Ioc.Default.GetRequiredService<MeViewModel>();
        InitializeComponent();
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        if (e.Parameter is string userId)
        {
            ViewModel.InitializeUserInfo(userId).SafeFireAndForget();
            ButtonLogout.IsVisible = false;
        }
        else
        {
            ViewModel.InitializeUserInfo(_auth.CurrentUser.Id).SafeFireAndForget();
            ButtonLogout.IsVisible = true;
        }
    }

    private void Logout_OnClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            _auth.IsLoggedIn = false;
            _auth.CurrentUser = new NCUser();
            if (ApplicationData.Current.LocalSettings.Containers.TryGetValue("Cookies", out var container))
                container.Values.Clear();

            _api.Option.Cookies.Clear();
            Setting.SaveCookies();
            if (Ioc.Default.GetRequiredService<IUIStateService>().PageMain is MainPage pageMain)
                pageMain.MainFrame.Navigate(typeof(BasePage));

            SimpleCacher.ClearCacheAsync(CacheType.Login).SafeFireAndForget();
            // PORT-TODO(Stage 1): Refresh the Windows JumpList after the desktop host adapter is restored.
        }
        catch (Exception ex)
        {
            _notification.ShowMessage("退出登录失败", ex.Message);
        }
    }

    private void SonglistItem_Tapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Control { Tag: string target } || string.IsNullOrEmpty(target))
            return;

        _taskRunner.Forget(
            _navigation.NavigateToResourceAsync(target),
            "navigate to user songlist resource");
    }

    private void Me_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var isWide = e.NewSize.Width >= 1024;
        MainGrid.ColumnDefinitions[1].Width = isWide
            ? new GridLength(1, GridUnitType.Star)
            : GridLength.Auto;
        MainGrid.ColumnSpacing = isWide ? 50 : 0;
        Grid.SetColumn(SecondGrid, isWide ? 1 : 0);
        Grid.SetRow(SecondGrid, isWide ? 0 : 1);
        FirstGrid.Margin = isWide
            ? new Avalonia.Thickness(0, 10, -15, 0)
            : new Avalonia.Thickness(0);
        SecondGrid.Margin = isWide
            ? new Avalonia.Thickness(-15, 10, 0, 0)
            : new Avalonia.Thickness(0);
        UserAvatar.Width = isWide ? 120 : 100;
        UserAvatar.Height = isWide ? 120 : 100;
        TextBoxSignature.IsVisible = isWide;
    }
}
