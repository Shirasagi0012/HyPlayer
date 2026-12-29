using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Application.Diagnostics;
using HyPlayer.Application.Navigation;
using HyPlayer.Application.Notifications;
using HyPlayer.Application.State;
using HyPlayer.Domain.Comments;
using HyPlayer.Domain.Navigation;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Account.Services;
using HyPlayer.Features.Downloads.Services;
using HyPlayer.Features.History.Services;
using HyPlayer.Features.Netease.Legacy;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Platform.Playback.MediaSources;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.Platform.Storage;
using HyPlayer.Platform.SystemServices;
using HyPlayer.Platform.Xaml;
using HyPlayer.PlayCore.Abstraction;
using HyPlayer.PlayCore.Abstraction.Interfaces.Provider;
using HyPlayer.PlayCore.Abstraction.Models.Containers;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;
using HyPlayer.Shell.Input;
using HyPlayer.Shell.Playback;
using HyPlayer.UI.Dialogs;
using HyPlayer.UI.Lists;
using HyPlayer.Playback.Abstractions.Interfaces;
using ObservableCollections;

namespace HyPlayer.UI.Playback.PlayBar;

public sealed partial class PlayBar : UserControl
{
    public PlayBarViewModel ViewModel { get; } = Ioc.Default.GetRequiredService<PlayBarViewModel>();
    public UISettings UISettings { get; } = Ioc.Default.GetRequiredService<UISettings>();
    public NotifyCollectionChangedSynchronizedViewList<PlayBarQueueItem> PlayItems { get; }

    private readonly IPlayer _player = Ioc.Default.GetRequiredService<IPlayer>();
    private readonly PlaybackSettings _playbackSettings = Ioc.Default.GetRequiredService<PlaybackSettings>();
    private readonly PlayCoreBase _playCore = Ioc.Default.GetRequiredService<PlayCoreBase>();
    private readonly IPlaybackControlService _control = Ioc.Default.GetRequiredService<IPlaybackControlService>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly IDiagnosticsStateService _diagnostics = Ioc.Default.GetRequiredService<IDiagnosticsStateService>();
    private readonly PlaybackStateService _state = Ioc.Default.GetRequiredService<PlaybackStateService>();
    private readonly IAuthService _auth = Ioc.Default.GetRequiredService<IAuthService>();
    private readonly IBackgroundTaskRunner _taskRunner = Ioc.Default.GetRequiredService<IBackgroundTaskRunner>();
    private readonly IHistoryService _history = Ioc.Default.GetRequiredService<IHistoryService>();
    private readonly IPlaybackMemoryService _playbackMemory = Ioc.Default.GetRequiredService<IPlaybackMemoryService>();
    private readonly ILocalFileImportService _localFileImport = Ioc.Default.GetRequiredService<ILocalFileImportService>();
    private readonly IPersonalRadioProvidable _personalRadioProvider = Ioc.Default.GetRequiredService<IPersonalRadioProvidable>();
    private readonly IPlaybackSurfaceCoordinator _surfaceCoordinator = Ioc.Default.GetRequiredService<IPlaybackSurfaceCoordinator>();
    private readonly PlaybackSurfaceStore _surfaceStore = Ioc.Default.GetRequiredService<PlaybackSurfaceStore>();
    private readonly IAppLifecycleStateService _lifecycle = Ioc.Default.GetRequiredService<IAppLifecycleStateService>();
    private readonly IDesktopLyricService _desktopLyrics =
        Ioc.Default.GetService<IDesktopLyricService>() ?? new UnsupportedDesktopLyricService();

    public bool SupportsDesktopLyrics => _desktopLyrics.IsSupported;

    private const double AdvancedOperationsMinWindowWidth = 1000;
    private const double ListenTogetherButtonMinWindowWidth = 1000;
    private const double CompactWindowWidth = 860;

    private SolidColorBrush _backgroundElayBrush = new(Colors.Transparent);
    private bool _isSliding;
    private bool _playBarStyleApplied;
    private bool _syncingVolume;
    private Bitmap? _coverBitmap;
    private IKeyboardShortcutService? _keyboardShortcuts;

    public PlayBar()
    {
        PlayItems = ViewModel.PlaylistItems.ToNotifyCollectionChanged();
        InitializeComponent();

        SizeChanged += (_, _) =>
        {
            ApplyResponsiveControls();
            UpdateAdvancedOperationsVisibility();
        };

        SliderProgress.AddHandler(PointerPressedEvent, SliderProgress_PointerPressed, RoutingStrategies.Tunnel);
        SliderProgress.AddHandler(PointerReleasedEvent, SliderProgress_PointerReleased, RoutingStrategies.Tunnel);
        SliderProgress.AddHandler(PointerCaptureLostEvent, SliderProgress_PointerCaptureLost, RoutingStrategies.Tunnel);
    }

    private void ApplyResponsiveControls()
    {
        var width = TopLevel.GetTopLevel(this)?.Bounds.Width ?? Bounds.Width;
        if (width <= 0) return;

        BtnListenTogether.IsVisible = width >= ListenTogetherButtonMinWindowWidth;
        var visibleCols = (SupportsDesktopLyrics ? 1 : 0) + (BtnListenTogether.IsVisible ? 1 : 0) + 2;
        Btns.Columns = visibleCols;
        var wide = width >= CompactWindowWidth;
        Btns.IsVisible = wide;
        BtnPlayRollType.IsVisible = wide;
        MainControlGrid.Margin = wide ? new Thickness(-120, 0, -120, 0) : new Thickness(0);
    }

    private void UpdateAdvancedOperationsVisibility()
    {
        var width = TopLevel.GetTopLevel(this)?.Bounds.Width ?? Bounds.Width;
        GridSongAdvancedOperation.IsVisible =
            _surfaceStore.PlayBarProjection.ShowAdvancedOperations && width >= AdvancedOperationsMinWindowWidth;
    }

    private void OnActualThemeVariantChanged(object? sender, EventArgs e)
    {
        UpdateCoverAcrylicTheme();
        if (!_surfaceStore.IsExpanded)
            ApplyCompactPlaybackTheme();
    }

    private void UpdateCoverAcrylicTheme()
    {
        // Match WinUI SystemControlAltMediumLowAcrylicElementMediumBrush
        var showCoverAcrylic = !_surfaceStore.IsExpanded && UISettings.PlaybarBackgroundAcrylic;
        var isLight = ActualThemeVariant == ThemeVariant.Light;
        PlayBarBackground.IsVisible = showCoverAcrylic;
        PlayBarAcrylic.IsVisible = showCoverAcrylic;
        PlayBarAcrylic.TintColor = isLight
            ? Color.FromArgb(0xFF, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0xFF, 0x1C, 0x1C, 0x1C);
        PlayBarAcrylic.FallbackColor = isLight
            ? Color.FromArgb(0x99, 0xFF, 0xFF, 0xFF)
            : Color.FromArgb(0x99, 0x00, 0x00, 0x00);
        PlayBarAcrylic.IsAcrylicEnabled = showCoverAcrylic;
    }

    private void OnUISettingsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(UISettings.PlaybarBackgroundAcrylic))
            RunOnUIThread(UpdateCoverAcrylicTheme);
    }

    private void OnPlaybackStatePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(PlaybackStateService.NowPlayingProviderItem):
            case nameof(PlaybackStateService.NowPlayingSnapshot):
                RunOnUIThread(LoadPlayingFile);
                break;
            case nameof(PlaybackStateService.CoverBytes):
                RefreshPlayBarCover(_state.NowPlayingProviderItem);
                break;
            case nameof(PlaybackStateService.Position):
                RunOnUIThread(SyncProgressSlider);
                break;
            case nameof(PlaybackStateService.Volume):
                RunOnUIThread(SyncVolumeSlider);
                break;
            case nameof(PlaybackStateService.IsInFm):
            case nameof(PlaybackStateService.ActiveStrategyId):
                RunOnUIThread(() =>
                {
                    ViewModel.SyncFromState();
                    RefreshPlayModeDisplay();
                });
                break;
            case nameof(PlaybackStateService.IsTransitioning):
                RunOnUIThread(RefreshTransitionTag);
                break;
        }
    }

    private void RefreshTransitionTag()
    {
        var transitioning = _state.IsTransitioning;
        TbTransitionTag.IsVisible = transitioning;
        TbSongTag.IsVisible = !transitioning;
        SongInfoTag.BorderBrush = transitioning ? ViewModel.PlaybackAccentBrush : Brushes.Red;
    }

    private void SyncProgressSlider()
    {
        if (_isSliding) return;
        SliderProgress.Value = ViewModel.ProgressMilliseconds;
    }

    private void ApplyPlayBarStyle()
    {
        if (_playBarStyleApplied) return;
        _playBarStyleApplied = true;
        if (!UISettings.PlaybarButtonsTransparent)
        {
            var tint = new SolidColorBrush(Color.FromArgb(0x22, 255, 255, 255));
            BtnPlayRollType.Background = tint;
            BtnPreviousSong.Background = tint;
            BtnPlayStateChange.Background = tint;
            BtnNextSong.Background = tint;
            BtnLike.Background = tint;
        }

        if (UISettings.PlayButtonAccentColor &&
            Resources.TryGetValue("SolidPlayButtonColor", out var bg) && bg is IBrush bgBrush &&
            Resources.TryGetValue("SolidPlayButtonIconColor", out var fg) && fg is IBrush fgBrush)
        {
            BtnPlayStateChange.Background = bgBrush;
            PlayStateIcon.Foreground = fgBrush;
        }

        if (!UISettings.PlaybarBackgroundElay) return;
        PointerEntered += (_, _) =>
        {
            if (_surfaceStore.IsExpanded && UISettings.PlaybarBackgroundElay)
                GridThis.Background = _backgroundElayBrush;
        };
        PointerExited += (_, _) => GridThis.Background = Brushes.Transparent;
    }

    private void OnSurfaceCommandRequested(object? sender, PlaybackSurfaceCommandRequestedEventArgs args)
    {
        switch (args.Command)
        {
            case PlaybackSurfaceCommand.TogglePlayback:
                BtnPlayStateChange_OnClick(this, new RoutedEventArgs());
                break;
            case PlaybackSurfaceCommand.MovePrevious:
                BtnPreviousSong_OnClick(this, new RoutedEventArgs());
                break;
            case PlaybackSurfaceCommand.MoveNext:
                BtnNextSong_OnClick(this, new RoutedEventArgs());
                break;
            case PlaybackSurfaceCommand.ChangePlayMode:
                BtnPlayRollType_OnClick(this, new RoutedEventArgs());
                break;
            case PlaybackSurfaceCommand.ToggleLike:
                BtnLike_OnClick(this, new RoutedEventArgs());
                break;
            case PlaybackSurfaceCommand.ShowQueue:
                if (args.Anchor is Control anchor)
                {
                    ButtonPlayList.Flyout?.ShowAt(anchor);
                    ButtonPlayList_OnClick(this, new RoutedEventArgs());
                }
                break;
            case PlaybackSurfaceCommand.OpenDesktopLyrics:
                ToggleDesktopLyrics();
                break;
            case PlaybackSurfaceCommand.AddToSongList:
                Btn_Sub_OnClick(this, new RoutedEventArgs());
                break;
            case PlaybackSurfaceCommand.Download:
                Btn_Down_OnClick(this, new RoutedEventArgs());
                break;
            case PlaybackSurfaceCommand.OpenComments:
                Btn_Comment_OnClick(this, new RoutedEventArgs());
                break;
            case PlaybackSurfaceCommand.Share:
                Btn_Share_OnClick(this, new RoutedEventArgs());
                break;
            case PlaybackSurfaceCommand.OpenListenTogether:
                BtnListenTogether_Click(this, new RoutedEventArgs());
                break;
        }
    }

    private void OnSurfaceStorePropertyChanged(object? sender, PropertyChangedEventArgs args)
    {
        switch (args.PropertyName)
        {
            case nameof(PlaybackSurfaceStore.SurfaceMode):
                OnPlaybackSurfaceModeChanged(_surfaceStore.SurfaceMode);
                break;
            case nameof(PlaybackSurfaceStore.Theme):
                if (_surfaceStore.IsExpanded)
                {
                    ApplyPlaybackTheme(_surfaceStore.Theme);
                    if (UISettings.PlaybarBackgroundElay)
                        SetPlayBarIdleBackground(_surfaceStore.Theme.IdleBrush);
                }
                else
                {
                    ApplyCompactPlaybackTheme();
                }
                break;
        }
    }

    private void OnPlaybackSurfaceModeChanged(PlaybackSurfaceMode mode)
    {
        var projection = _surfaceStore.PlayBarProjection;
        var isExpanded = mode == PlaybackSurfaceMode.Expanded;

        RunOnUIThread(() =>
        {
            ButtonExpand.IsVisible = projection.ShowExpandButton;
            ButtonCollapse.IsVisible = projection.ShowCollapseButton;
            GridSongInfo.IsVisible = projection.ShowSongInfo;
            UpdateCoverAcrylicTheme();
            ApplyResponsiveControls();
            UpdateAdvancedOperationsVisibility();

            if (!isExpanded)
            {
                ApplyCompactPlaybackTheme();
                RefreshPlayBarCover(ViewModel.NowPlayingProviderItem);
            }
        });
    }

    private void ApplyPlaybackTheme(PlaybackThemeSnapshot theme) =>
        ViewModel.DisplayedTheme = theme;

    private void ApplyCompactPlaybackTheme()
    {
        var isLight = ActualThemeVariant == ThemeVariant.Light;
        var accentColor = isLight ? Colors.Black : Colors.White;
        var idleColor = isLight
            ? Color.FromArgb(114, 0, 0, 0)
            : Color.FromArgb(66, 255, 255, 255);
        ApplyPlaybackTheme(new PlaybackThemeSnapshot(
            new SolidColorBrush(accentColor),
            new SolidColorBrush(idleColor),
            accentColor,
            isLight));
    }

    public void SetPlayBarIdleBackground(SolidColorBrush colorBrush)
    {
        var color = colorBrush.Color;
        _backgroundElayBrush = new SolidColorBrush(Color.FromArgb(80, color.R, color.G, color.B));
    }

    public void LoadPlayingFile()
    {
        var providerItem = ViewModel.NowPlayingProviderItem;
        var snapshot = ViewModel.NowPlayingSnapshot;
        if (providerItem is null) return;

        RunOnUIThread(() =>
        {
            if (TopLevel.GetTopLevel(this) is Window window)
                window.Title = string.IsNullOrWhiteSpace(ViewModel.SongName)
                    ? "HyPlayer"
                    : $"{ViewModel.SongName} - {ViewModel.ArtistName} | HyPlayer";

            RefreshPlayModeDisplay();
            _isSliding = false;
            SliderProgress.Minimum = 0;
            SliderProgress.Value = ViewModel.ProgressMilliseconds;
        });

        var songId = NeteaseTrack.IdOf(providerItem);
        var isLiked = !string.IsNullOrEmpty(songId) && _auth.LikedSongs.Contains(songId);
        if (snapshot?.IsLocal != true)
        {
            RunOnUIThread(() => UpdateLikeStatusVisuals(isLiked));
            if (!string.IsNullOrEmpty(songId))
            {
                _history.AddNCSongHistory(songId);
                _taskRunner.Forget(_history.RememberSongAsync(songId, providerItem), "remember played song");
            }
        }

        RunOnUIThread(TryExpandPendingSurface);
    }

    private void TryExpandPendingSurface()
    {
        if (_surfaceStore.HasPendingExpandedIntent)
            _surfaceCoordinator.Expand();
    }

    private void RefreshPlayModeDisplay()
    {
        var inFm = _state.IsInFm;
        ToolTip.SetTip(BtnPreviousSong, inFm ? "退出私人 FM" : "上一首");
        if (inFm)
        {
            IconPrevious.Glyph = "\uE7E8";
            IconPlayType.Glyph = "\uE107";
            FlyoutPlayRollType.Header = "我不喜欢";
            return;
        }

        IconPrevious.Glyph = "\uF8AC";
        switch (ViewModel.ActiveStrategyId)
        {
            case "shn":
                IconPlayType.Glyph = "\uE14B";
                FlyoutPlayRollType.Header = "随机播放";
                break;
            case "sgl":
                IconPlayType.Glyph = "\uE1CC";
                FlyoutPlayRollType.Header = "单曲循环";
                break;
            default:
                IconPlayType.Glyph = "\uE14C";
                FlyoutPlayRollType.Header = "顺序播放";
                break;
        }
    }

    private async void BtnPlayStateChange_OnClick(object? sender, RoutedEventArgs e)
    {
        var providerItem = ViewModel.NowPlayingProviderItem;
        if (providerItem is null) return;

        if (!_player.IsInitialized || _player.PrimaryPlaybackSource is null)
        {
            await _control.LoadAndPlayAsync(providerItem);
            return;
        }

        ViewModel.TogglePlayPauseCommand.Execute(null);
    }

    private void SliderAudioRate_ValueChanged(object? sender, RangeBaseValueChangedEventArgs e)
    {
        if (_syncingVolume) return;
        ViewModel.SetVolumeCommand.Execute(e.NewValue);
    }

    private void BtnMute_OnClick(object? sender, RoutedEventArgs e)
    {
        _player.IsMuted = !_player.IsMuted;
        RefreshMuteGlyphs();
    }

    private void SyncVolumeSlider()
    {
        var value = Math.Round(_state.Volume * 100);
        if (Math.Abs(SliderAudioRate.Value - value) < 1) return;
        _syncingVolume = true;
        try
        {
            SliderAudioRate.Value = value;
        }
        finally
        {
            _syncingVolume = false;
        }
    }

    private void RefreshMuteGlyphs()
    {
        var glyph = _player.IsMuted ? "\uE198" : "\uE15D";
        BtnMuteIcon.Glyph = glyph;
        BtnVolIcon.Glyph = glyph;
    }

    private void BtnPreviousSong_OnClick(object? sender, RoutedEventArgs e) =>
        ViewModel.MovePreviousCommand.Execute(null);

    private void BtnNextSong_OnClick(object? sender, RoutedEventArgs e) =>
        ViewModel.MoveNextCommand.Execute(null);

    private void QueueList_Tapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is not Visual visual) return;
        foreach (var ancestor in visual.GetSelfAndVisualAncestors())
        {
            if (ancestor is Button) return;
            if (ancestor is Control { DataContext: PlayBarQueueItem item })
            {
                if (!item.IsCurrent)
                    ViewModel.MoveToItemCommand.Execute(item);
                return;
            }
        }
    }

    private void QueueItem_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(this).Properties.IsRightButtonPressed) return;
        if (_state.IsInFm || _state.ActiveStrategyId == "pfm") return;
        if (sender is Control { DataContext: PlayBarQueueItem row } anchor &&
            SongPlaylistMenu.ForSong(row.ProviderItem) is { } menu)
        {
            e.Handled = true;
            menu.ShowAt(anchor);
        }
    }

    private void RequestExpandedPlayer()
    {
        if (!_player.IsInitialized || _player.PrimaryPlaybackSource is null) return;
        _surfaceCoordinator.Expand();
    }

    private void ButtonExpand_OnClick(object? sender, RoutedEventArgs e) => RequestExpandedPlayer();

    private void ButtonCollapse_OnClick(object? sender, RoutedEventArgs e) => _surfaceCoordinator.Collapse();

    private void ButtonDesktopLyrics_Click(object? sender, RoutedEventArgs e) => ToggleDesktopLyrics();

    private void ToggleDesktopLyrics()
    {
        if (!_desktopLyrics.IsSupported)
        {
            _notification.ShowMessage("桌面歌词", "当前平台不支持系统通知桌面歌词");
            return;
        }

        _desktopLyrics.Toggle();
    }

    private void BtnListenTogether_Click(object? sender, RoutedEventArgs e)
    {
        if (_surfaceStore.IsExpanded) _surfaceCoordinator.Collapse();
        if (Ioc.Default.GetService<IAppRouteNavigator>() is { } navigator)
            _taskRunner.Forget(navigator.NavigateAsync(new AppRoute.ListenTogether()), "open listen together page");
    }

    private void ButtonCleanAll_OnClick(object? sender, RoutedEventArgs e) =>
        ViewModel.RemoveAllCommand.Execute(null);

    private void ButtonAddLocal_OnClick(object? sender, RoutedEventArgs e) =>
        _taskRunner.Forget(PickAndAppendLocalFilesAsync, "pick local file from play bar");

    private async Task PickAndAppendLocalFilesAsync()
    {
        if (!Ioc.Default.GetRequiredService<PlaybackRestriction>().Allows(PlaybackRequest.PlayLocal)) return;
        var items = await _localFileImport.PickLocalFilesAsync();
        if (items.Count == 0) return;

        await _playCore.InsertSongRangeAsync(items.Cast<SingleSongBase>().ToList());
        await _playCore.MovePointerToAsync(items[^1]);
        if (_playCore.CurrentSong is { } song)
            await _control.LoadAndPlayAsync(song, removeCurrentSongs: false);
    }

    private void PlayListRemove_OnClick(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { DataContext: PlayBarQueueItem item })
            ViewModel.RemoveItemCommand.Execute(item);
    }

    private void BtnPlayRollType_OnClick(object? sender, RoutedEventArgs e)
    {
        if (!_state.IsInFm)
        {
            ViewModel.ChangePlayModeCommand.Execute(null);
            RefreshPlayModeDisplay();
        }
        else
        {
            var songId = ViewModel.NowPlayingProviderItem?.ActualId;
            if (!string.IsNullOrEmpty(songId))
                _taskRunner.Forget(_personalRadioProvider.MovePersonalRadioItemToTrashAsync(songId),
                    "trash personal radio item");
            PersonalFM.LoadNextFMStatic();
        }

        ViewModel.SyncFromState();
    }

    private void BtnLike_OnClick(object? sender, RoutedEventArgs e) => _auth.LikeSong();

    private async void TbSingerName_OnTapped(object? sender, RoutedEventArgs e)
    {
        try
        {
            var providerItem = ViewModel.NowPlayingProviderItem;
            if (providerItem is null) return;

            var creators = await providerItem.GetCreatorsAsync();
            if (creators is { Count: > 1 })
            {
                await new ArtistSelectDialog(creators).ShowAsync();
            }
            else if (creators is { Count: 1 } &&
                     creators[0].ActualId is { Length: > 0 } id &&
                     Ioc.Default.GetService<IAppRouteNavigator>() is { } navigator)
            {
                AppRoute route = creators[0] is ArtistBase ? new AppRoute.Artist(id) : new AppRoute.Me(id);
                await navigator.NavigateAsync(route);
            }
        }
        catch
        {
        }
    }

    private async void TbAlbumName_OnTapped(object? sender, RoutedEventArgs e)
    {
        try
        {
            var providerItem = ViewModel.NowPlayingProviderItem;
            if (Ioc.Default.GetService<IAppRouteNavigator>() is not { } navigator) return;
            if (providerItem?.Album is { ActualId: { Length: > 0 } albumId } && albumId != "0")
            {
                await navigator.NavigateAsync(new AppRoute.Album(albumId));
                return;
            }

            var creators = providerItem is null ? null : await providerItem.GetCreatorsAsync();
            if (creators is { Count: 1 } && creators[0].ActualId is { Length: > 0 } userId)
                await navigator.NavigateAsync(new AppRoute.Me(userId));
        }
        catch
        {
        }
    }

    private async void Btn_Sub_OnClick(object? sender, RoutedEventArgs e)
    {
        var songId = NeteaseTrack.IdOf(ViewModel.NowPlayingProviderItem);
        if (!string.IsNullOrEmpty(songId))
            await new SongListSelect(songId).ShowAsync();
    }

    private void Btn_Down_OnClick(object? sender, RoutedEventArgs e)
    {
        var providerItem = ViewModel.NowPlayingProviderItem;
        if (providerItem is not null) DownloadManager.AddDownload(providerItem);
    }

    private void Btn_Comment_OnClick(object? sender, RoutedEventArgs e)
    {
        var providerItem = ViewModel.NowPlayingProviderItem;
        if (!string.IsNullOrEmpty(providerItem?.ActualId) &&
            Ioc.Default.GetService<IAppRouteNavigator>() is { } navigator)
            _ = navigator.NavigateAsync(new AppRoute.Comments(new CommentTarget(providerItem.TypeId, providerItem.ActualId)));
        _surfaceCoordinator.Collapse();
    }

    private async void Btn_Share_OnClick(object? sender, RoutedEventArgs e)
    {
        var songId = NeteaseTrack.IdOf(ViewModel.NowPlayingProviderItem);
        if (string.IsNullOrEmpty(songId)) return;
        var link = $"https://music.163.com/#/song?id={songId}";
        if (await AvaloniaPlatformBridge.TryCopyTextAsync(link))
            _notification.ShowMessage("已复制分享链接", link);
    }

    private void ImageContainer_Tapped(object? sender, TappedEventArgs e) => RequestExpandedPlayer();

    private void ButtonPlayList_OnClick(object? sender, RoutedEventArgs e)
    {
        var targetingIndex = ViewModel.GetTargetingIndex();
        if (targetingIndex >= 0 && targetingIndex < PlayItems.Count)
            ListBoxPlayList.ScrollIntoView(PlayItems[targetingIndex]);
    }

    private void ImageContainer_OnPointerEntered(object? sender, PointerEventArgs e) =>
        AlbumImageHover.IsVisible = true;

    private void ImageContainer_OnPointerExited(object? sender, PointerEventArgs e) =>
        AlbumImageHover.IsVisible = false;

    internal void OnEnteringForeground()
    {
        ViewModel.SyncFromState();
        LoadPlayingFile();
        RefreshPlayBarCover(ViewModel.NowPlayingProviderItem);
    }

    private void UserControl_Loaded(object? sender, RoutedEventArgs e)
    {
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        ActualThemeVariantChanged += OnActualThemeVariantChanged;
        UISettings.PropertyChanged -= OnUISettingsPropertyChanged;
        UISettings.PropertyChanged += OnUISettingsPropertyChanged;
        ApplyPlayBarStyle();
        UpdateCoverAcrylicTheme();
        if (!_surfaceStore.IsExpanded)
            ApplyCompactPlaybackTheme();

        ViewModel.SetVolumeCommand.Execute(_playbackSettings.Volume);
        SyncVolumeSlider();
        ViewModel.SyncFromState();
        RefreshPlayModeDisplay();
        RefreshTransitionTag();

        _lifecycle.EnteredForeground += OnLifecycleEnteredForeground;
        _state.PropertyChanged += OnPlaybackStatePropertyChanged;
        _surfaceStore.PropertyChanged += OnSurfaceStorePropertyChanged;
        _surfaceStore.CommandRequested += OnSurfaceCommandRequested;
        _auth.SongLikeStatusChanged += OnSongLikeStatusChanged;
        _auth.LoginCompleted += OnLoginCompleted;

        _keyboardShortcuts = Ioc.Default.GetService<IKeyboardShortcutService>();
        if (_keyboardShortcuts is not null)
            _keyboardShortcuts.MuteChanged += OnShortcutMuteChanged;

        if (_surfaceStore.HasPendingExpandedIntent)
            TryExpandPendingSurface();
        else if (_surfaceCoordinator.IsExpanded)
            OnPlaybackSurfaceModeChanged(PlaybackSurfaceMode.Expanded);

        _diagnostics.AddLog("Now PlaySource is " + ViewModel.PlaySourceId);
        RefreshPlayBarCover(ViewModel.NowPlayingProviderItem);
    }

    private void OnLifecycleEnteredForeground(object? sender, EventArgs e) => OnEnteringForeground();
    private void OnSongLikeStatusChanged(object? sender, SongLikeStatusChangedEventArgs e) =>
        RunOnUIThread(() => UpdateLikeStatusVisuals(e.IsLiked));
    private void OnShortcutMuteChanged(object? sender, EventArgs e) => RunOnUIThread(RefreshMuteGlyphs);

    private void UpdateLikeStatusVisuals(bool isLiked)
    {
        IconLiked.IsVisible = isLiked;
        FlyoutLiked.Foreground = isLiked ? Brushes.Red : null;
        FlyoutLiked.Glyph = isLiked ? "\uEB52" : "\uEB51";
    }

    public void RefreshPlayBarCover(SingleSongBase? providerItem)
    {
        var bytes = ViewModel.CoverBytes;
        if (bytes is null || bytes.Length == 0) return;

        _taskRunner.Forget(this.RunOnUIThreadAsync(() =>
        {
            if (!GridSongInfo.IsVisible || Opacity == 0) return;
            if (!ReferenceEquals(providerItem, ViewModel.NowPlayingProviderItem)) return;
            try
            {
                using var ms = new MemoryStream(bytes, writable: false);
                var nextBitmap = new Bitmap(ms);
                var previous = _coverBitmap;
                _coverBitmap = nextBitmap;
                AlbumImage.Source = nextBitmap;
                previous?.Dispose();
            }
            catch
            {
            }
        }), "refresh play bar cover");
    }

    private async void OnLoginCompleted(object? sender, EventArgs e)
    {
        if (ViewModel.PlaySourceId == "local") return;
        try
        {
            if ((await _playCore.GetPlaylistAsync()).Count == 0)
                await _playbackMemory.RestoreAsync();
        }
        catch
        {
        }
    }

    private void SliderProgress_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        _isSliding = true;
    }

    private void SliderProgress_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        CommitSliderSeek();
    }

    private void SliderProgress_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        CommitSliderSeek();
    }

    private void CommitSliderSeek()
    {
        if (!_isSliding) return;
        _isSliding = false;
        ViewModel.SeekCommand.Execute(TimeSpan.FromMilliseconds(SliderProgress.Value));
    }

    private async void CopySongDetailFlyoutItem_Click(object? sender, RoutedEventArgs e)
    {
        var text = (sender as MenuItem)?.Name switch
        {
            "CopySongNameFlyoutItem" => TbSongName.Text,
            "CopySingerNameFlyoutItem" => TbSingerName.Content?.ToString(),
            "CopyAlbumNameFlyoutItem" => TbAlbumName.Content?.ToString(),
            _ => null
        };
        if (!string.IsNullOrWhiteSpace(text))
            await AvaloniaPlatformBridge.TryCopyTextAsync(text);
    }

    private void BtnReverse_Click(object? sender, RoutedEventArgs e) =>
        _taskRunner.Forget(_playCore.ReversePlaylistAsync(), "reverse PlayCore queue");

    private void UserControl_Unloaded(object? sender, RoutedEventArgs e)
    {
        ActualThemeVariantChanged -= OnActualThemeVariantChanged;
        UISettings.PropertyChanged -= OnUISettingsPropertyChanged;
        _lifecycle.EnteredForeground -= OnLifecycleEnteredForeground;
        _state.PropertyChanged -= OnPlaybackStatePropertyChanged;
        _surfaceStore.PropertyChanged -= OnSurfaceStorePropertyChanged;
        _surfaceStore.CommandRequested -= OnSurfaceCommandRequested;
        _auth.SongLikeStatusChanged -= OnSongLikeStatusChanged;
        _auth.LoginCompleted -= OnLoginCompleted;
        if (_keyboardShortcuts is not null)
            _keyboardShortcuts.MuteChanged -= OnShortcutMuteChanged;
    }

    private void RunOnUIThread(Action action) =>
        _taskRunner.Forget(this.RunOnUIThreadAsync(action), "PlayBar UI update");
}
