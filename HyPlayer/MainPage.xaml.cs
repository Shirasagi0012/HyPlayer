using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Application.Notifications;
using HyPlayer.Application.State;
using HyPlayer.Domain.Navigation;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Platform.Runtime;
using HyPlayer.Platform.SystemServices;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.Shell;
using HyPlayer.Shell.Navigation.Services;
using HyPlayer.Shell.Playback;
using HyPlayer.UI.Playback.PlayBar;

namespace HyPlayer;

/// <summary>
/// Root Avalonia shell host containing the main navigation frame, expanded player overlay,
/// and floating PlayBar.
/// </summary>
public sealed partial class MainPage : UserControl
{
    private readonly IPlayBarAutoHideService _playBarAutoHide =
        Ioc.Default.GetRequiredService<IPlayBarAutoHideService>();
    private readonly ApiSettings _apiSettings = Ioc.Default.GetRequiredService<ApiSettings>();
    private readonly PlaybackSurfaceStore _surfaceStore = Ioc.Default.GetRequiredService<PlaybackSurfaceStore>();
    private readonly PlaybackStateService _playbackState = Ioc.Default.GetRequiredService<PlaybackStateService>();
    private readonly IMemoryGovernor _memoryGovernor = Ioc.Default.GetRequiredService<IMemoryGovernor>();

    private bool _listenersAttached;
    private bool _isPlaybarOnShow = true;
    private bool _playbarHidden;
    private bool _playbarHiddenWhenIdle;
    private bool _expandedPlayerReclaimHeld;
    private DispatcherTimer? _idleHideTimer;

    private TranslateTransform? ExpandedPlayerPositionOffset => ExpandedPlayer.RenderTransform as TranslateTransform;
    private TranslateTransform? PlayBarHostOffset => PlayBarHost.RenderTransform as TranslateTransform;
    private TranslateTransform? PlayBarTrans => GridPlayBar.RenderTransform as TranslateTransform;

    public UISettings UISettings { get; } = Ioc.Default.GetRequiredService<UISettings>();

    public MainPage()
    {
        Ioc.Default.GetRequiredService<IProviderNetworkConfigurationProvidable>()
            .ConfigureClientNetwork(_apiSettings.RealIp, _apiSettings.UseHttp);

        InitializeComponent();
        DataContext = this;
        MainFrame.Navigate(typeof(BasePage));
        ApplyCompactPlayBarBackground();
        UpdateProgressiveBlurState();

        if (UISettings.DisplayMaintain)
            Ioc.Default.GetRequiredService<IDisplayKeepAwakeService>().RequestActive();
    }

    public void HandleActivationParameter(string parameter)
    {
        var navigator = Ioc.Default.GetRequiredService<IAppNavigator>();
        switch (parameter)
        {
            case "search":
                _ = navigator.NavigateAsync(new AppRoute.Search());
                break;
            case "account":
                _ = navigator.NavigateAsync(new AppRoute.Me());
                break;
            case "likedsongs":
                _ = navigator.NavigateAsync(new AppRoute.LikedSongs());
                break;
            case "local":
                _ = navigator.NavigateAsync(new AppRoute.LocalMusic());
                break;
        }
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        AttachListeners();
        UpdateHomePlaybar();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        DetachListeners();
        _idleHideTimer?.Stop();
        if (!_surfaceStore.IsExpanded)
        {
            ExpandedPlayer.Content = null;
            ExpandedPlayer.IsVisible = false;
            ReleaseExpandedPlayerReclaimHold();
        }
    }

    private void AttachListeners()
    {
        if (_listenersAttached) return;
        _listenersAttached = true;

        _playBarAutoHide.VisibilityChanged += PlayBarAutoHide_VisibilityChanged;
        _surfaceStore.PropertyChanged += OnSurfaceStorePropertyChanged;
        _playbackState.PropertyChanged += OnPlaybackStatePropertyChanged;
        UISettings.PropertyChanged += OnUISettingsPropertyChanged;
        ActualThemeVariantChanged += OnActualThemeVariantChanged;

        ApplyPlaybarVisibility(false);
        ApplySurfaceMode(_surfaceStore.SurfaceMode);
    }

    private void DetachListeners()
    {
        if (!_listenersAttached) return;
        _listenersAttached = false;

        _playBarAutoHide.VisibilityChanged -= PlayBarAutoHide_VisibilityChanged;
        _surfaceStore.PropertyChanged -= OnSurfaceStorePropertyChanged;
        _playbackState.PropertyChanged -= OnPlaybackStatePropertyChanged;
        UISettings.PropertyChanged -= OnUISettingsPropertyChanged;
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        if (!_surfaceStore.IsExpanded)
            ApplyCompactPlayBarBackground();
    }

    private void OnPlaybackStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PlaybackStateService.IsPlaying)) return;
        Dispatcher.UIThread.Post(OnPlaybackStateChanged);
    }

    private void OnUISettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UISettings.HidePlaybarOnHome))
            Dispatcher.UIThread.Post(UpdateHomePlaybar);
        if (e.PropertyName is nameof(UISettings.PlaybarBackgroundAcrylic)
                or nameof(UISettings.AcrylicBackgroundStatus) &&
            !_surfaceStore.IsExpanded)
            Dispatcher.UIThread.Post(ApplyCompactPlayBarBackground);
        if (e.PropertyName is nameof(UISettings.PlaybarProgressiveBlur)
                or nameof(UISettings.PlayBarMargin) &&
            !_surfaceStore.IsExpanded)
            Dispatcher.UIThread.Post(UpdateProgressiveBlurState);
    }

    private void OnPlaybackStateChanged()
    {
        _idleHideTimer?.Stop();
        if (_playbackState.IsPlaying)
        {
            UpdateHomePlaybar();
            return;
        }

        if (_idleHideTimer is null)
        {
            _idleHideTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(1500) };
            _idleHideTimer.Tick += (_, _) =>
            {
                _idleHideTimer.Stop();
                UpdateHomePlaybar();
            };
        }

        _idleHideTimer.Start();
    }

    private void UpdateHomePlaybar()
    {
        var hidden = UISettings.HidePlaybarOnHome && !_surfaceStore.IsExpanded && !_playbackState.IsPlaying;
        if (hidden == _playbarHiddenWhenIdle) return;
        _playbarHiddenWhenIdle = hidden;
        ApplyPlaybarVisibility(true);
    }

    private void OnSurfaceStorePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        Dispatcher.UIThread.Post(() =>
        {
            switch (e.PropertyName)
            {
                case nameof(PlaybackSurfaceStore.SurfaceMode):
                    ApplySurfaceMode(_surfaceStore.SurfaceMode);
                    UpdateHomePlaybar();
                    if (_surfaceStore.IsExpanded)
                    {
                        _expandedPlayerReclaimHeld = true;
                        _memoryGovernor.OnExpandedPlayerVisibilityChanged(true);
                    }
                    break;
                case nameof(PlaybackSurfaceStore.ExpandedFrameOffsetY):
                    if (ExpandedPlayerPositionOffset is { } expandedOffset)
                        expandedOffset.Y = _surfaceStore.ExpandedFrameOffsetY;
                    break;
                case nameof(PlaybackSurfaceStore.ExpandedFrameResetRequestId):
                    if (ExpandedPlayerPositionOffset is { } resetOffset)
                    {
                        resetOffset.X = 0;
                        resetOffset.Y = 0;
                    }
                    break;
                case nameof(PlaybackSurfaceStore.IsPlayBarSuppressed):
                    if (!_surfaceStore.IsExpanded && ExpandedPlayer.Content is not null) break;
                    ApplyPlaybarVisibility(false);
                    if (!_surfaceStore.IsPlayBarSuppressed) RestorePlaybar();
                    break;
            }
        });
    }

    private void ApplySurfaceMode(PlaybackSurfaceMode mode)
    {
        if (mode == PlaybackSurfaceMode.Expanded)
            PresentExpandedSurface();
        else
            RestoreCompactSurface();
    }

    private void PresentExpandedSurface()
    {
        if (ExpandedPlayer.Content is not Shell.ExpandedPlayer.ExpandedPlayer)
        {
            ExpandedPlayer.Content = new Shell.ExpandedPlayer.ExpandedPlayer();
        }

        if (ExpandedPlayerPositionOffset is { } expandedOffset)
        {
            expandedOffset.X = 0;
            expandedOffset.Y = 0;
        }

        ExpandedPlayer.IsVisible = true;
        ExpandedPlayer.IsHitTestVisible = true;
        MainFrame.IsVisible = false;
        GridPlayBarMarginBlur.IsVisible = false;
        PlayBarAcrylicLayer.IsAcrylicEnabled = false;
        GridPlayBar.BorderThickness = new Thickness(0);
        GridPlayBar.Background = Brushes.Transparent;
        ApplyPlaybarVisibility(false);
    }

    private void RestoreCompactSurface()
    {
        ExpandedPlayer.IsHitTestVisible = false;
        ExpandedPlayer.IsVisible = false;
        ExpandedPlayer.Content = null;
        if (ExpandedPlayerPositionOffset is { } expandedOffset)
        {
            expandedOffset.X = 0;
            expandedOffset.Y = 0;
        }
        MainFrame.IsVisible = true;
        UpdateProgressiveBlurState();
        GridPlayBar.BorderThickness = new Thickness(1);
        ApplyCompactPlayBarBackground();
        ApplyPlaybarVisibility(false);
        RestorePlaybar();
        ReleaseExpandedPlayerReclaimHold();
    }

    private void ReleaseExpandedPlayerReclaimHold()
    {
        if (!_expandedPlayerReclaimHeld) return;
        _expandedPlayerReclaimHeld = false;
        _memoryGovernor.OnExpandedPlayerVisibilityChanged(false);
    }

    private void ApplyCompactPlayBarBackground()
    {
        if (UISettings.PlaybarBackgroundAcrylic)
        {
            PlayBarAcrylicLayer.IsAcrylicEnabled = false;
            GridPlayBar.Background = Brushes.Transparent;
            return;
        }

        // Match WinUI SystemControlAcrylicElementMediumHighBrush from AcrylicBrush_themeresources.xaml
        var isLight = ActualThemeVariant == ThemeVariant.Light;
        PlayBarAcrylicLayer.TintColor = isLight
            ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0xFF, 0x1C, 0x1C, 0x1C);
        PlayBarAcrylicLayer.FallbackColor = isLight
            ? Color.FromArgb(0xFF, 0xE6, 0xE6, 0xE6)
            : Color.FromArgb(0xFF, 0x1F, 0x1F, 0x1F);
        PlayBarAcrylicLayer.TintOpacity = 0.7;
        PlayBarAcrylicLayer.TintLuminosityOpacity = null;
        PlayBarAcrylicLayer.IsAcrylicEnabled = true;
        GridPlayBar.Background = Brushes.Transparent;
    }

    private void UpdateProgressiveBlurState()
    {
        var showMarginBlur = !_surfaceStore.IsExpanded && !_playbarHiddenWhenIdle && UISettings.PlayBarMargin;
        GridPlayBarMarginBlur.IsVisible = showMarginBlur;
        PlayBarMarginBackground.IsBlurEnabled = showMarginBlur && UISettings.PlaybarProgressiveBlur;
    }

    private void ApplyPlaybarVisibility(bool slide)
    {
        var hidden = _surfaceStore.IsPlayBarSuppressed || _playbarHiddenWhenIdle;
        if (_playbarHidden == hidden) return;
        _playbarHidden = hidden;

        if (!hidden)
        {
            PlayBarHost.IsHitTestVisible = true;
            PlayBarHost.IsVisible = true;
            UpdateProgressiveBlurState();
            _surfaceStore.IsPlayBarSpaceReserved = true;
            PlayBarHost.Opacity = 1;
            if (PlayBarHostOffset is { } showHostOffset) showHostOffset.Y = 0;
            PlayBarMarginBackground.EffectOpacity = 1;
            return;
        }

        PlayBarHost.IsHitTestVisible = false;
        PlayBarHost.Opacity = 0;
        if (slide)
        {
            if (PlayBarHostOffset is { } hideHostOffset) hideHostOffset.Y = 80;
            PlayBarMarginBackground.EffectOpacity = 0;
        }

        PlayBarHost.IsVisible = false;
        if (slide && _playbarHiddenWhenIdle)
        {
            GridPlayBarMarginBlur.IsVisible = false;
            _surfaceStore.IsPlayBarSpaceReserved = false;
        }
    }

    private void RestorePlaybar()
    {
        _playBarAutoHide.SecondCounter = 0;
        _playBarAutoHide.IsVisible = true;
        ShowBar();
    }

    private void PlayBarAutoHide_VisibilityChanged(object? sender, PlayBarVisibilityChangedEventArgs e)
    {
        if (!e.IsActivated && !_playBarAutoHide.IsActive) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (e.IsActivated)
                ShowBar();
            else
                CollapseBar();
        });
    }

    private void ShowBar()
    {
        if (_isPlaybarOnShow) return;
        _isPlaybarOnShow = true;
        GridPlayBar.Opacity = 1;
        PlayBarMarginBackground.EffectOpacity = 1;
        if (PlayBarTrans is { } trans) trans.Y = 0;
    }

    private void CollapseBar()
    {
        _isPlaybarOnShow = false;
        GridPlayBar.Opacity = 0;
        PlayBarMarginBackground.EffectOpacity = 0;
        if (PlayBarTrans is { } trans) trans.Y = 20;
    }

    private void Page_PointerMoved(object? sender, PointerEventArgs e)
    {
        _playBarAutoHide.Show();
    }

    private void MainPage_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        GridPlayBar.IsVisible = e.NewSize.Height >= 300;
    }
}
