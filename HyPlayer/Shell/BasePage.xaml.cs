using System;
using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Features.Settings.Services;
using HyPlayer.Platform.Runtime;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Platform.SystemServices;
using HyPlayer.Platform.Xaml;
using HyPlayer.Shell.Input;
using HyPlayer.Shell.Login;
using HyPlayer.Shell.Navigation;
using HyPlayer.Shell.Navigation.Services;
using HyPlayer.Shell.Playback;
using HyPlayer.Shell.Services;
using HyPlayer.UI.TeachingTips;

namespace HyPlayer.Shell;

/// <summary>
/// Root shell page: title bar, navigation frame, and global input.
/// Account, login, and search logic are delegated to shell components.
/// </summary>
public sealed partial class BasePage : UserControl
{
    private readonly ShellLoginService _loginService = Ioc.Default.GetRequiredService<ShellLoginService>();
    private readonly NavigationShellViewModel _navigationShell =
        Ioc.Default.GetRequiredService<NavigationShellViewModel>();
    private readonly IAppNavigator _navigator = Ioc.Default.GetRequiredService<IAppNavigator>();
    private readonly AppearanceCustomizer _appearance = Ioc.Default.GetRequiredService<AppearanceCustomizer>();
    private readonly IKeyboardShortcutService _keyboardShortcuts =
        Ioc.Default.GetRequiredService<IKeyboardShortcutService>();
    private readonly IMemoryGovernor _memoryGovernor = Ioc.Default.GetRequiredService<IMemoryGovernor>();
    private readonly IPlaybackControlService _playback = Ioc.Default.GetRequiredService<IPlaybackControlService>();
    private readonly UISettings _setting = Ioc.Default.GetRequiredService<UISettings>();
    private readonly IShellHostStateService _shellHost = Ioc.Default.GetRequiredService<IShellHostStateService>();
    private readonly PlaybackSurfaceStore _surfaceStore = Ioc.Default.GetRequiredService<PlaybackSurfaceStore>();
    private readonly IBackgroundTaskRunner _taskRunner = Ioc.Default.GetRequiredService<IBackgroundTaskRunner>();
    private readonly ITeachingTipService _teachingTip = Ioc.Default.GetRequiredService<ITeachingTipService>();

    private Window? _attachedWindow;
    private bool _startupInitialized;

    public BasePage()
    {
        InitializeComponent();
        DataContext = this;
        SizeChanged += OnBasePageSizeChanged;
    }

    public PlaybackSurfaceStore SurfaceStore => _surfaceStore;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);

        _shellHost.SearchBox = SearchBox;
        _teachingTip.Tip = TheTeachingTip;
        _navigator.AttachNavigationView(NavMain, BaseFrame, _navigationShell);
        _navigationShell.UpdateAccountStatus();

        _setting.PropertyChanged -= OnAppearanceSettingChanged;
        _setting.PropertyChanged += OnAppearanceSettingChanged;
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        _appearance.ApplyBackground(CustomBackgroundImage);
        UpdateResponsivePaneMode(Bounds.Width);

        if (TopLevel.GetTopLevel(this) is Window window && !ReferenceEquals(_attachedWindow, window))
        {
            DetachWindowHandlers();
            _attachedWindow = window;
            _keyboardShortcuts.Attach(window);
            window.PropertyChanged += OnAttachedWindowPropertyChanged;
            window.AddHandler(KeyDownEvent, Window_KeyDown, RoutingStrategies.Tunnel);
            window.AddHandler(PointerPressedEvent, Window_PointerPressed, RoutingStrategies.Tunnel);
        }

        ApplyWindowBackground();

        if (!_startupInitialized)
        {
            _startupInitialized = true;
            RunStartupTasks();
        }
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);

        _navigator.DetachNavigationView(NavMain);
        DetachWindowHandlers();
        _setting.PropertyChanged -= OnAppearanceSettingChanged;
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        _shellHost.ClearReference(SearchBox);
        if (ReferenceEquals(_teachingTip.Tip, TheTeachingTip))
            _teachingTip.Tip = null;
    }

    private void RunStartupTasks()
    {
        _taskRunner.Forget(_playback.InitializeAsync(), "initialize playback control");

        if (!_setting.DisablePopUp)
        {
            var dialog = new FAContentDialog
            {
                Title = "重要提示",
                Content = "本软件仅供学习交流使用，下载后请在 24 小时内删除。\r\n请勿使用此软件登录网易云音乐或进行违反网易云音乐用户协议的行为",
                CloseButtonText = "退出软件",
                PrimaryButtonText = "我已知晓",
                IsPrimaryButtonEnabled = true,
                DefaultButton = FAContentDialogButton.Primary
            };
            dialog.CloseButtonClick += (_, _) => (AvaloniaPlatformBridge.TryGetMainTopLevel() as Window)?.Close();
            dialog.PrimaryButtonClick += (_, _) => _setting.DisablePopUp = true;
            _ = dialog.ShowAsync();
        }

        _ = UpdateManager.PopupVersionCheck(true);
        _taskRunner.Forget(FolderAccessGuard.CheckSavedFoldersAsync(), "check saved folder access");
        _ = _loginService.TryLoadSavedLoginAsync();
    }

    private void DetachWindowHandlers()
    {
        if (_attachedWindow is null) return;
        _keyboardShortcuts.Detach(_attachedWindow);
        _attachedWindow.PropertyChanged -= OnAttachedWindowPropertyChanged;
        _attachedWindow.RemoveHandler(KeyDownEvent, Window_KeyDown);
        _attachedWindow.RemoveHandler(PointerPressedEvent, Window_PointerPressed);
        _attachedWindow = null;
    }

    private void OnAttachedWindowPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        if (e.Property == TopLevel.ActualTransparencyLevelProperty)
            ApplyWindowBackground();
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        ApplyWindowBackground();
    }

    private void OnBasePageSizeChanged(object? sender, SizeChangedEventArgs e)
    {
        UpdateResponsivePaneMode(e.NewSize.Width);
    }

    private void UpdateResponsivePaneMode(double width)
    {
        if (width <= 0) return;
        if (width >= 1008)
            NavMain.PaneDisplayMode = FANavigationViewPaneDisplayMode.Left;
        else if (width >= 641)
            NavMain.PaneDisplayMode = FANavigationViewPaneDisplayMode.LeftCompact;
        else
            NavMain.PaneDisplayMode = FANavigationViewPaneDisplayMode.LeftMinimal;
    }

    private void OnAppearanceSettingChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(UISettings.CustomUiFontFamily):
                _appearance.ApplyFont();
                break;
            case nameof(UISettings.AcrylicBackgroundStatus):
                ApplyWindowBackground();
                break;
            case nameof(UISettings.BackgroundImagePath):
            case nameof(UISettings.BackgroundImageOpacity):
            case nameof(UISettings.BackgroundImageBlur):
            case nameof(UISettings.BackgroundImageStretch):
                _appearance.ApplyBackground(CustomBackgroundImage);
                break;
        }
    }

    private void ApplyWindowBackground()
    {
        var hasBackdrop = _attachedWindow is { } window &&
                          (window.ActualTransparencyLevel == WindowTransparencyLevel.Mica ||
                              window.ActualTransparencyLevel == WindowTransparencyLevel.AcrylicBlur ||
                              window.ActualTransparencyLevel == WindowTransparencyLevel.Blur);
        if (!_setting.AcrylicBackgroundStatus || !hasBackdrop)
        {
            Background = null;
            return;
        }

        if (Avalonia.Application.Current?.TryFindResource("NormalWindowBackgroundAcrylic", ActualThemeVariant, out var res) == true &&
            res is IBrush brush)
        {
            Background = brush;
        }
        else
        {
            Background = null;
        }
    }

    private void Window_PointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (args.GetCurrentPoint(this).Properties.IsXButton1Pressed)
        {
            if (!CollapseExpandedPlayerIfNeeded())
                _navigator.NavigateBack();
        }
    }

    private void Window_KeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.Escape)
        {
            if (_surfaceStore.IsExpanded && _surfaceStore.RequestEscape()) return;
            CollapseExpandedPlayerIfNeeded();
        }
    }

    private bool CollapseExpandedPlayerIfNeeded()
    {
        var surfaceCoordinator = Ioc.Default.GetRequiredService<IPlaybackSurfaceCoordinator>();
        if (!surfaceCoordinator.IsExpanded) return false;
        surfaceCoordinator.Collapse();
        return true;
    }

    private void TheTeachingTip_OnActionButtonClick(FATeachingTip sender, EventArgs args)
    {
        _teachingTip.InvokeAction();
    }

    private void TheTeachingTip_OnCloseButtonClick(FATeachingTip sender, EventArgs args)
    {
        Ioc.Default.GetRequiredService<ITeachingTipService>().Clear();
    }

    private void BaseFrame_Navigated(object sender, FANavigationEventArgs e)
    {
        _navigator.SyncNavigationViewSelection(e.SourcePageType, e.Parameter);
        _memoryGovernor.ScheduleNavigationReclaim();
    }

    private void AppTitleBar_BackButtonClick(object? sender, RoutedEventArgs e)
    {
        _navigator.NavigateBack();
    }

    private void AppTitleBar_PaneButtonClick(object? sender, RoutedEventArgs e)
    {
        _navigator.ToggleNavigationPane();
    }
}
