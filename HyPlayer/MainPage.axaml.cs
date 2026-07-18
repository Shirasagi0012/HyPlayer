using AsyncAwaitBestPractices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Styling;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Classes;
using HyPlayer.Controls;
using HyPlayer.NeteaseApi;
using HyPlayer.Pages;
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.Playback;
using Microsoft.Extensions.DependencyInjection;
using System;
using System.Threading.Tasks;

namespace HyPlayer;

/// <summary>
/// Main application shell containing the primary navigation frame, expanded
/// player frame, and PlayBar overlay.
/// </summary>
public sealed partial class MainPage : UserControl
{
    private bool _isPlaybarOnShow = true;
    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();

    public MainPage()
    {
        InitializeComponent();
        DataContext = this;
        Ioc.Default.GetRequiredService<IUIStateService>().PageMain = this;

        var api = Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
        api.Option.XRealIP = Setting.GetSettings<string>("xRealIp", null);
        api.Option.DegradeHttp = Setting.GetSettings("UseHttp", false);

        ActualThemeVariantChanged += MainPage_ActualThemeVariantChanged;
        Unloaded += MainPage_Unloaded;
        UpdateBrushBrightness();

        if (_setting.displayMaintain)
            Ioc.Default.GetRequiredService<IUIStateService>().DisplayRequest.RequestActive();

        MainFrame.Navigate(typeof(BasePage));
        // PORT-TODO(Stage 1): ExpandedPlayer is intentionally activated only
        // when its existing page is migrated; no replacement page is created.
    }

    public Setting Setting => _setting;

    public bool IsExpandedPlayerInitialized { get; set; }

    private void MainPage_ActualThemeVariantChanged(object? sender, EventArgs e)
    {
        _setting.OnPropertyChanged("acrylicBackgroundStatus");
        _setting.OnPropertyChanged("playbarBackgroundAcrylic");
        UpdateBrushBrightness();
    }

    private void UpdateBrushBrightness()
    {
        var uiState = Ioc.Default.GetRequiredService<IUIStateService>();
        if (!uiState.IsExpanded)
            uiState.BrushManagement.IsBright = ActualThemeVariant == ThemeVariant.Light;
    }

    private void MainPage_Unloaded(object? sender, RoutedEventArgs e)
    {
        ActualThemeVariantChanged -= MainPage_ActualThemeVariantChanged;
        Ioc.Default.GetRequiredService<IUIStateService>().ClearReferences(this);
    }

    public void HandleActivationParameter(object? parameter)
    {
        if (TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.FullScreen } window)
            window.WindowState = WindowState.Normal;

        var navigation = Ioc.Default.GetRequiredService<INavigationService>();
        switch (parameter)
        {
            case "search":
                navigation.Navigate(typeof(Search));
                break;
            case "account":
                navigation.Navigate(typeof(Me));
                break;
            case "likedsongs":
                navigation.Navigate(
                    typeof(SongListDetail),
                    Ioc.Default.GetRequiredService<IAuthService>().MySongLists[0].PlaylistId);
                break;
            case "local":
                navigation.Navigate(typeof(LocalMusicPage));
                break;
        }
    }

    internal void OnPlaybarVisibilityChanged(bool isActivated)
    {
        if (!_setting.AutoHidePlaybar)
            return;

        _ = Ioc.Default.GetRequiredService<INotificationService>().InvokeOnUIThread(() =>
        {
            if (isActivated)
                ShowBar();
            else
                CollapseBar().SafeFireAndForget();
        });
    }

    private void ShowBar()
    {
        if (Ioc.Default.GetRequiredService<IUIStateService>().PageBase is BasePage basePage)
        {
            basePage.NavItemBlank.IsEnabled = false;
            basePage.NavItemBlank.Opacity = 0;
        }

        if (!_isPlaybarOnShow &&
            Ioc.Default.GetRequiredService<IUIStateService>().BarPlayBar is PlayBar playBar)
        {
            playBar.RefreshPlayBarCover(
                Ioc.Default.GetRequiredService<PlaybackStateService>().NowPlayingItem);
        }

        GridPlayBar.Opacity = 1;
        GridPlayBarMarginBlur.Opacity = 1;
        if (GridPlayBar.RenderTransform is TranslateTransform playBarTransform)
            playBarTransform.Y = 0;
        _isPlaybarOnShow = true;
    }

    private async Task CollapseBar()
    {
        _isPlaybarOnShow = false;
        GridPlayBar.Opacity = 0;
        GridPlayBarMarginBlur.Opacity = 0;
        if (GridPlayBar.RenderTransform is TranslateTransform playBarTransform)
            playBarTransform.Y = 20;

        if (Ioc.Default.GetRequiredService<IUIStateService>().PageBase is not BasePage basePage)
            return;

        basePage.NavItemBlank.IsEnabled = true;
        basePage.NavItemBlank.Opacity = 1;
        await basePage.RefreshNavItemCover(
            Ioc.Default.GetRequiredService<PlaybackStateService>().NowPlayingItem);
    }

    public void ResetExpandedPlayerPosition()
    {
        if (ExpandedPlayer.RenderTransform is TranslateTransform expandedPlayerTransform)
        {
            expandedPlayerTransform.X = 0;
            expandedPlayerTransform.Y = 0;
        }
    }

    private void MainPage_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var showPlayBar = e.NewSize.Height >= 300;
        GridPlayBar.IsVisible = showPlayBar;
        GridPlayBarMarginBlur.IsVisible = showPlayBar;
    }

    private void Page_PointerMoved(object? sender, PointerEventArgs e)
    {
        var uiState = Ioc.Default.GetRequiredService<IUIStateService>();
        uiState.PlaybarSecondCounter = 0;
        if (uiState.PlaybarIsVisible)
            return;

        uiState.InvokePlaybarVisibilityChanged(true);
        uiState.PlaybarIsVisible = true;
    }
}
