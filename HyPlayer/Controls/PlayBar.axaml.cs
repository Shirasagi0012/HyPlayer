#region

using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using FluentAvalonia.UI.Media.Animation;
using HyPlayer.Classes;
using HyPlayer.HyPlayControl;
using HyPlayer.NeteaseApi;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.Pages;
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.Playback;
using HyPlayer.Services.Playback.Messages;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using HyPlayer.ViewModels;
using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

#endregion

//https://go.microsoft.com/fwlink/?LinkId=234236 上介绍了"用户控件"项模板

namespace HyPlayer.Controls;

public sealed partial class PlayBar : UserControl
{
    // ---------------------------------------------------------------
    //  ViewModel (resolved from DI; holds all business logic)
    // ---------------------------------------------------------------
    public PlayBarViewModel ViewModel { get; } = Ioc.Default.GetRequiredService<PlayBarViewModel>();

    // ---------------------------------------------------------------
    //  UI-only fields (kept in code-behind)
    // ---------------------------------------------------------------
    private readonly IPlayer _player = Ioc.Default.GetRequiredService<IPlayer>();
    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();
    private readonly NeteaseCloudMusicApiHandler _api = Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
    private readonly IPlaylistService _playlist = Ioc.Default.GetRequiredService<IPlaylistService>();
    private readonly IPlaybackControlService _control = Ioc.Default.GetRequiredService<IPlaybackControlService>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly IUIStateService _uiState = Ioc.Default.GetRequiredService<IUIStateService>();
    private readonly INavigationService _navigation = Ioc.Default.GetRequiredService<INavigationService>();
    private readonly PlaybackStateService _state = Ioc.Default.GetRequiredService<PlaybackStateService>();
    private readonly IAuthService _auth = Ioc.Default.GetRequiredService<IAuthService>();
    private readonly IBackgroundTaskRunner _taskRunner = Ioc.Default.GetRequiredService<IBackgroundTaskRunner>();
    private readonly IShareService _shareService = Ioc.Default.GetRequiredService<IShareService>();

    private SolidColorBrush BackgroundElayBrush = new(Colors.Transparent);
    private bool _isSliding = false;
    private TimeSpan StartingTimeSpan = TimeSpan.Zero;
    private TimeSpan? _pendingSeekPosition;
    private const double SeekConfirmationToleranceMilliseconds = 1000d;
    public ObservableCollection<HyPlayItem> PlayItems => ViewModel.PlaylistItems;
    private Bitmap? _albumCover;

    public PlayBar()
    {
        _uiState.BarPlayBar = this;
        InitializeComponent();
        DataContext = this;
        SliderProgress.AddHandler(
            PointerPressedEvent,
            SliderProgress_PointerPressed,
            RoutingStrategies.Tunnel,
            handledEventsToo: true);
        SliderProgress.AddHandler(
            PointerReleasedEvent,
            SliderProgress_PointerReleased,
            RoutingStrategies.Tunnel,
            handledEventsToo: true);
        SliderProgress.AddHandler(
            PointerCaptureLostEvent,
            SliderProgress_PointerCaptureLost,
            RoutingStrategies.Tunnel | RoutingStrategies.Bubble,
            handledEventsToo: true);
        _player.OnGlobalPlaybackStatusChanged += Player_OnGlobalPlaybackStatusChanged;
        SizeChanged += PlayBar_SizeChanged;
    }

    public Setting Setting => _setting;

    public BrushManagement BrushManagement => _uiState.BrushManagement;

    private void Player_OnGlobalPlaybackStatusChanged(PlaybackStatus status)
    {
        RunOnUIThread(() =>
        {
            if (status == PlaybackStatus.Playing)
            {
                if (_setting.playbarBackgroundBreath)
                    PlayBarBackground.Opacity = 0.7;
            }
            else
            {
                PlayBarBackground.Opacity = 1;
            }
        });
    }

    private void HyPlayListOnOnSongRemoveAll()
    {
        RunOnUIThread(() =>
        {
            PlayItems.Clear();
            PlayListTitle.Text = "播放列表";
        });
    }

    public void OnPlayPositionChange(TimeSpan ts)
    {
        RunOnUIThread(() =>
        {
            try
            {
                if (!_isSliding && ShouldApplyPlaybackPosition(ts))
                    SliderProgress.Value = ts.TotalMilliseconds;
                if (ViewModel.NowPlayingItem?.PlayItem == null) return;
                var _lyricIsOnShowTimespan = ts;
                // Text values are provided by PlayBarViewModel bindings.
            }
            catch
            {
                //ignore
            }
        });
    }

    public void SetPlayBarIdleBackground(SolidColorBrush colorBrush)
    {
        var color = colorBrush.Color;
        BackgroundElayBrush = new SolidColorBrush(Color.FromArgb(80, color.R, color.G, color.B));
    }

    public void LoadPlayingFile(HyPlayItem mpi)
    {
        if (ViewModel.NowPlayingItem == null) return;
        RunOnUIThread(() =>
        {
            if (TopLevel.GetTopLevel(this) is Window window)
                window.Title = $"{ViewModel.NowPlayingItem.Name} - {ViewModel.NowPlayingItem.ArtistString}";
        });

        //SliderAudioRate.Value = ViewModel.Volume * 100;

        RunOnUIThread(() =>
        {
            RefreshPlayModeDisplay();

            // 恢复播放音量
            if (ViewModel.NowPlayingItem == null)
            {
                if (TopLevel.GetTopLevel(this) is Window window)
                    window.Title = "HyPlayer";
                return;
            }

            if (ViewModel.NowPlayingItem?.PlayItem == null) return;

            if (_isSliding)
            {
                _isSliding = false;
            }

            _pendingSeekPosition = null;

            SliderProgress.Minimum = 0;
            // Maximum and text values are provided by PlayBarViewModel bindings.

        });
        var isLiked = _auth.LikedSongs.Contains(mpi.Id);
        if (mpi.ItemType != HyPlayItemType.Local && mpi.ItemType != HyPlayItemType.LocalProgressive)
        {
            RunOnUIThread(() =>
            {
                IconLiked.IsVisible = isLiked;
                FlyoutLiked.Foreground = isLiked
                    ? new SolidColorBrush(Colors.Red)
                    : GetBrushResource("TextFillColorPrimaryBrush", Brushes.White);
                FlyoutLiked.Glyph = isLiked
                    ? "\uE00B"
                    : "\uE006";
                //BtnFlyoutLike.IsChecked = Ioc.Default.GetRequiredService<IAuthService>().LikedSongs.Contains(ViewModel.NowPlayingItem.Id);
            });
            HistoryManagement.AddNCSongHistory(mpi.Id);
        }

        /*
        verticalAnimation.To = TbSongName.ActualWidth - TbSongName.Tb.ActualWidth;
        verticalAnimation.SpeedRatio = 0.1;
        TbSongNameScrollStoryBoard.Stop();
        TbSongNameScrollStoryBoard.Children.Clear();
        TbSongNameScrollStoryBoard.Children.Add(verticalAnimation);
        TbSongNameScrollStoryBoard.Begin();
        */
    }

    private void RefreshPlayModeDisplay()
    {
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
                IconPlayType.Glyph = "\uE169";
                FlyoutPlayRollType.Header = "顺序播放";
                break;
        }
    }

    public void RefreshSongList()
    {
        ViewModel.RefreshPlaylistItems();
        PlayListTitle.Text = ViewModel.GetPlaylistTitle();

        var targetingIndex = ViewModel.GetTargetingIndex();
        if (targetingIndex == -1 || targetingIndex >= PlayItems.Count) return;
        ListBoxPlayList.ScrollIntoView(PlayItems[targetingIndex]);
    }

    private async void BtnPlayStateChange_OnClick(object sender, RoutedEventArgs e)
    {
        if (!_player.IsInitialized || ViewModel.NowPlayingItem == null) return;

        if (_player.PrimaryPlaybackSource == null)
        {
            await _control.LoadAndPlayAsync(ViewModel.NowPlayingItem, setAsPrimary: true, autoPlay: true, removeCurrentSongs: true);
            return;
        }

        ViewModel.TogglePlayPauseCommand.Execute(null);
    }

    private void SliderAudioRate_ValueChanged(object sender, RangeBaseValueChangedEventArgs e)
    {
        ViewModel.SetVolumeCommand.Execute(e.NewValue);
    }

    private void BtnMute_OnCllick(object sender, RoutedEventArgs e)
    {
        _player.IsMuted = !_player.IsMuted;
        BtnMuteIcon.Glyph = _player.IsMuted ? "\uE198" : "\uE15D";
        FlyoutBtnMuteIcon.Glyph = _player.IsMuted ? "\uE198" : "\uE15D";
        BtnVolIcon.Glyph = _player.IsMuted ? "\uE198" : "\uE15D";
    }

    private void BtnPreviousSong_OnClick(object sender, RoutedEventArgs e)
    {
        ViewModel.MovePreviousCommand.Execute(null);
    }

    private void BtnNextSong_OnClick(object sender, RoutedEventArgs e)
    {
        ViewModel.MoveNextCommand.Execute(null);
    }

    private void ListBoxPlayList_OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (ListBoxPlayList.SelectedItem != null && ListBoxPlayList.SelectedItem != ViewModel.NowPlayingItem)
        {
            ViewModel.MoveToItemCommand.Execute(ListBoxPlayList.SelectedItem as HyPlayItem);
        }
    }

    public void ShowExpandedPlayer()
    {
        if (!_player.IsInitialized || ViewModel.NowPlayingItem?.PlayItem?.PlaybackSource == null) return;
        ButtonExpand.IsVisible = false;
        ButtonCollapse.IsVisible = true;
        PlayBarBackground.Opacity = 0;
        PlayBarAcrylic.Opacity = 0;
        (_uiState.PageMain as MainPage).ExpandedPlayer.IsVisible = true;
        (_uiState.PageMain as MainPage).ExpandedPlayer.Navigate(typeof(ExpandedPlayer), null,
            new FAEntranceNavigationTransitionInfo());
        (_uiState.PageMain as MainPage).GridPlayBar.BorderThickness = new Thickness(0);
        (_uiState.PageMain as MainPage).MainFrame.IsVisible = false;
        (_uiState.PageMain as MainPage).GridPlayBarMarginBlur.IsVisible = false;
        // PORT-TODO(Stage 1 visual parity): restore the UWP connected-animation
        // handoff after the basic Avalonia expanded-player path is stabilized.

        if (_setting.forceMemoryGarbage)
            _navigation.Navigate(typeof(BlankPage));
        _uiState.IsExpanded = true;
        GridSongInfo.IsVisible = false;
        GridSongAdvancedOperation.IsVisible = true;
    }

    private void ButtonExpand_OnClick(object sender, RoutedEventArgs e)
    {
        ShowExpandedPlayer();
    }

    public void ButtonCollapse_OnClick(object sender, RoutedEventArgs e)
    {
        CollapseExpandedPlayer();
    }

    public void CollapseExpandedPlayer()
    {
        (_uiState.PageMain as MainPage).IsExpandedPlayerInitialized = false;
        if (_uiState.PageExpandedPlayer == null) return;
        (_uiState.PageExpandedPlayer as ExpandedPlayer).StartCollapseAnimation();
        GridSongAdvancedOperation.IsVisible = false;
        GridSongInfo.IsVisible = true;
        PlayBarBackground.Opacity = 1;
        PlayBarAcrylic.Opacity = 1;
        _uiState.BrushManagement.AccentBrush = null;

        if (_setting.forceMemoryGarbage)
            _navigation.NavigateBack();
        ButtonExpand.IsVisible = true;
        ButtonCollapse.IsVisible = false;
        (_uiState.PageMain as MainPage).GridPlayBarMarginBlur.IsVisible = true;
        (_uiState.PageMain as MainPage).ExpandedPlayer.Navigate(typeof(BlankPage));
        (_uiState.PageMain as MainPage).GridPlayBar.BorderThickness = new Thickness(1);
        (_uiState.PageMain as MainPage).MainFrame.IsVisible = true;
        (_uiState.PageMain as MainPage).ExpandedPlayer.IsVisible = false;
        _uiState.IsExpanded = false;
        RefreshPlayBarCover(ViewModel.NowPlayingItem);
    }

    private void ButtonCleanAll_OnClick(object sender, RoutedEventArgs e)
    {
        ViewModel.RemoveAllCommand.Execute(null);
    }

    private void ButtonAddLocal_OnClick(object sender, RoutedEventArgs e)
    {
        _taskRunner.Forget(() => _playlist.PickLocalFileAsync(), "pick local file from play bar");
    }

    private void PlayListRemove_OnClick(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn)
        {
            var item = btn.DataContext as HyPlayItem;
            ViewModel.RemoveItemCommand.Execute(item);
            RefreshSongList();
        }
    }

    private void BtnPlayRollType_OnClick(object sender, RoutedEventArgs e)
    {
        ViewModel.ChangePlayModeCommand.Execute(null);
        RefreshPlayModeDisplay();
        RefreshSongList();
        ViewModel.SyncFromState();
    }

    private void BtnLike_OnClick(object sender, RoutedEventArgs e)
    {
        _auth.LikeSong();
    }

    private async void TbSingerName_OnTapped(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ViewModel.NowPlayingItem.ItemType == HyPlayItemType.Netease)
            {
                if (ViewModel.NowPlayingItem.Artist[0].Type == HyPlayItemType.Radio)
                {
                    _navigation.Navigate(typeof(Me), ViewModel.NowPlayingItem.Artist[0].Id);
                }
                else
                {
                    if (ViewModel.NowPlayingItem.Artist.Count > 1)
                        await new ArtistSelectDialog(ViewModel.NowPlayingItem.Artist).ShowAsync();
                    else
                        _navigation.Navigate(typeof(ArtistPage),
                            ViewModel.NowPlayingItem.Artist[0].Id);
                }

                //CollapseExpandedPlayer();
            }
        }
        catch
        {
        }
    }

    private void TbAlbumName_OnTapped(object sender, RoutedEventArgs e)
    {
        try
        {
            if (ViewModel.NowPlayingItem.ItemType == HyPlayItemType.Netease)
            {
                if (ViewModel.NowPlayingItem.Artist[0].Type == HyPlayItemType.Radio)
                {
                    _navigation.Navigate(typeof(Me), ViewModel.NowPlayingItem.Artist[0].Id);
                }
                else
                {
                    if (ViewModel.NowPlayingItem.Album.Id != "0")
                        _navigation.Navigate(typeof(AlbumPage),
                            ViewModel.NowPlayingItem.Album.Id);
                }
            }
        }
        catch
        {
        }
    }

    private async void Btn_Sub_OnClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.NowPlayingItem.ItemType == HyPlayItemType.Netease)
            await new SongListSelect(ViewModel.NowPlayingItem.Id).ShowAsync();
    }

    private void Btn_Down_OnClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.NowPlayingItem.ItemType is HyPlayItemType.Netease or HyPlayItemType.Radio)
        {
            DownloadManager.AddDownload(ViewModel.NowPlayingItem.ToNCSong());
        }
    }

    private void Btn_Comment_OnClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.NowPlayingItem.ItemType == HyPlayItemType.Netease)
            _navigation.Navigate(typeof(Comments), "sg" + ViewModel.NowPlayingItem.Id);
        else
            _navigation.Navigate(typeof(Comments), "fm" + ViewModel.NowPlayingItem.Album.Alias);
        if (_setting.forceMemoryGarbage)
            _navigation.Navigate(typeof(BlankPage));
        CollapseExpandedPlayer();
    }

    private void Btn_Share_OnClick(object sender, RoutedEventArgs e)
    {
        // NOTE: 分享电台节目功能尚未实现
        if (ViewModel.NowPlayingItem.ItemType != HyPlayItemType.Netease) return;

        try
        {
            _shareService.ShowWebLink(
                new Uri("https://music.163.com/#/song?id=" + ViewModel.NowPlayingItem.Id),
                ViewModel.NowPlayingItem.Name,
                "歌手: " + string.Join(';', ViewModel.NowPlayingItem.Artist.Select(t => t.Name)));
        }
        catch (Exception exception)
        {
            _notification.ShowMessage("无法打开系统分享", exception.Message);
        }
    }

    private void BtnPlayStateChange_KeyUp(object sender, KeyEventArgs e)
    {
        //BtnPlayStateChange_OnClick(sender, e);
    }

    private void ImageContainer_Tapped(object sender, TappedEventArgs e)
    {
        ButtonExpand_OnClick(sender, e);
    }

    private void ButtonPlayList_OnClick(object sender, RoutedEventArgs e)
    {
        if (ViewModel.NowPlayingIndex >= 0 && ViewModel.NowPlayingIndex < PlayItems.Count)
        {
            ListBoxPlayList.ScrollIntoView(PlayItems[ViewModel.GetTargetingIndex()]);
        }
    }

    private void ImageContainer_OnPointerEntered(object sender, PointerEventArgs e)
    {
        AlbumImageHover.IsVisible = true;
    }

    private void ImageContainer_OnPointerExited(object sender, PointerEventArgs e)
    {
        AlbumImageHover.IsVisible = false;
    }

    private void FlyoutBtnVolume_OnClick(object sender, RoutedEventArgs e)
    {
        FlyoutBtnVolume.ContextFlyout?.ShowAt(BtnMore);
    }

    private void FlyoutBtnPlayList_OnClick(object sender, RoutedEventArgs e)
    {
        FlyoutBtnPlayList.ContextFlyout?.ShowAt(BtnMore);
        ButtonPlayList_OnClick(sender, e);
    }

    internal void OnEnteringForeground()
    {
        LoadPlayingFile(ViewModel.NowPlayingItem);
        RefreshPlayBarCover(ViewModel.NowPlayingItem);
    }

    private async void UserControl_Loaded(object sender, RoutedEventArgs e)
    {
        GridSongInfo.Opacity = 1;
        MainControlGrid.Opacity = 1;
        Btns.Opacity = 1;
        ButtonExpand.Opacity = 1;
        PlayBarBackground.Opacity = 1;
        PlayBarAcrylic.Opacity = 1;
        ViewModel.SetVolumeCommand.Execute((double)_setting.Volume);
        SliderAudioRate.Value = (double)_setting.Volume;
        ViewModel.SyncFromState();
        SliderProgress.Value = ViewModel.ProgressMilliseconds;
        RefreshPlayModeDisplay();

        // --- Messenger-based event subscriptions ---
        var messenger = WeakReferenceMessenger.Default;
        messenger.Register<TrackChangedMessage>(this, (_, m) => LoadPlayingFile(m.Item));
        messenger.Register<PlaylistChangedMessage>(this, (_, m) =>
        {
            if (ViewModel.Items.Count == 0)
                HyPlayListOnOnSongRemoveAll();
        });
        messenger.Register<SongLikeStatusChangedMessage>(this, (_, m) => HyPlayList_OnSongLikeStatusChange(m.IsLiked));
        messenger.Register<CoverChangedMessage>(this, (_, m) => RefreshPlayBarCover(m.Item));
        messenger.Register<LoginCompletedMessage>(this, (_, _) => HyPlayListOnOnLoginDone());

        // Position updates now use Messenger too
        messenger.Register<PositionTickMessage>(this, (_, m) => OnPlayPositionChange(m.Position));

        if (_setting.playbarButtonsTransparent)
        {
            BtnPlayRollType.Background = new SolidColorBrush(Colors.Transparent);
            BtnPreviousSong.Background = new SolidColorBrush(Colors.Transparent);
            BtnPlayStateChange.Background = new SolidColorBrush(Colors.Transparent);
            BtnNextSong.Background = new SolidColorBrush(Colors.Transparent);
            BtnLike.Background = new SolidColorBrush(Colors.Transparent);
        }

        if (_setting.playButtonAccentColor)
        {
            BtnPlayStateChange.Background = GetBrushResource("SolidPlayButtonColor", Brushes.Transparent);
            PlayStateIcon.Foreground = GetBrushResource("SolidPlayButtonIconColor", Brushes.White);
        }

        _uiState.Logs.Add("Now PlaySource is " + ViewModel.PlaySourceId);

        if (_uiState.IsExpanded)
            (_uiState.BarPlayBar as PlayBar).ShowExpandedPlayer();
        if (_setting.playbarBackgroundElay)
        {
            PointerEntered += (o, args) =>
            {
                if (_uiState.IsExpanded && _setting.playbarBackgroundElay)
                    GridThis.Background = BackgroundElayBrush;
            };
            PointerExited += (o, args) => { GridThis.Background = new SolidColorBrush(Colors.Transparent); };
        }
    }

    public async void RefreshPlayBarCover(HyPlayItem playItem)
    {
        if (ViewModel.CoverBytes is not { Length: > 0 } coverBytes) return;
        _taskRunner.Forget(_notification.InvokeOnUIThread(async () =>
        {
            if (GridSongInfo.IsVisible && Opacity != 0)
            {
                try
                {
                    if (playItem != ViewModel.NowPlayingItem) return;
                    using var managedStream = new MemoryStream(coverBytes, writable: false);
                    var cover = new Bitmap(managedStream);
                    var previousCover = _albumCover;
                    _albumCover = cover;
                    AlbumImage.Source = cover;
                    previousCover?.Dispose();
                }
                catch
                {
                    //Ignore
                }
            }
        }), "refresh play bar cover");
    }

    private void HyPlayList_OnSongLikeStatusChange(bool isLiked)
    {
        IconLiked.IsVisible = isLiked;
        FlyoutLiked.Foreground = isLiked
            ? new SolidColorBrush(Colors.Red)
            : GetBrushResource("TextFillColorPrimaryBrush", Brushes.White);
        FlyoutLiked.Glyph = isLiked
            ? "\uE00B"
            : "\uE006";
    }

    private async void HyPlayListOnOnLoginDone()
    {
        if (ViewModel.PlaySourceId == "local") return;
        try
        {
            var state = await HistoryManagement.GetCurPlayingListHistoryStateAsync();
            if (state.Songs.Count > 0)
            {
                _playlist.AppendNcSongs(state.Songs);
                var restoreIndex = state.CurrentIndex;
                if (restoreIndex < 0 || restoreIndex >= _playlist.Items.Count)
                    restoreIndex = _playlist.Items.Count > 0 ? 0 : -1;

                if (restoreIndex >= 0)
                {
                    var nowItem = _playlist.Items[restoreIndex];
                    await _control.LoadAndPlayAsync(nowItem, setAsPrimary: true, autoPlay: false, removeCurrentSongs: true);
                    _playlist.RestoreNowPlayingIndex(restoreIndex);
                    RunOnUIThread(() =>
                    {
                        var targetingIndex = ViewModel.GetTargetingIndex();
                        if (targetingIndex >= 0 && targetingIndex < PlayItems.Count)
                        {
                            ListBoxPlayList.ScrollIntoView(PlayItems[targetingIndex]);
                        }
        });
    }

            }
        }
        catch
        {
            // ignored
        }
    }

    private void SliderProgress_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (!_isSliding || e.InitialPressMouseButton != MouseButton.Left)
            return;

        var value = TimeSpan.FromMilliseconds(SliderProgress.Value);
        _isSliding = false;
        if (Math.Abs((value - StartingTimeSpan).TotalMilliseconds) > 250d)
        {
            _pendingSeekPosition = value;
            ViewModel.SeekCommand.Execute(value);
        }
        else
        {
            _pendingSeekPosition = null;
            SliderProgress.Value = ViewModel.ProgressMilliseconds;
        }
    }

    private void SliderProgress_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        if (!e.GetCurrentPoint(SliderProgress).Properties.IsLeftButtonPressed)
            return;

        StartingTimeSpan = TimeSpan.FromMilliseconds(SliderProgress.Value);
        _isSliding = true;
    }

    private void SliderProgress_PointerCaptureLost(object? sender, PointerCaptureLostEventArgs e)
    {
        if (!_isSliding)
            return;

        _isSliding = false;
        _pendingSeekPosition = null;
        SliderProgress.Value = ViewModel.ProgressMilliseconds;
    }

    private bool ShouldApplyPlaybackPosition(TimeSpan position)
    {
        if (_pendingSeekPosition is not { } pendingPosition)
            return true;

        if (Math.Abs((position - pendingPosition).TotalMilliseconds) > SeekConfirmationToleranceMilliseconds)
            return false;

        _pendingSeekPosition = null;
        return true;
    }

    private async void CopySongDetailFlyoutItem_Click(object sender, RoutedEventArgs e)
    {
        string? text = (sender as MenuItem)?.Name switch
        {
            "CopySongNameFlyoutItem" => TbSongName.Text,
            "CopySingerNameFlyoutItem" => TbSingerName.Content?.ToString(),
            "CopyAlbumNameFlyoutItem" => TbAlbumName.Content?.ToString(),
            _ => null
        };

        if (!string.IsNullOrEmpty(text) && TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(text);
    }

    private void BtnReverse_Click(object sender, RoutedEventArgs e)
    {
        _playlist.ReverseList();
        ViewModel.NotifyAppendDone();
    }

    private void UserControl_Unloaded(object sender, RoutedEventArgs e)
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);
        _player.OnGlobalPlaybackStatusChanged -= Player_OnGlobalPlaybackStatusChanged;
        SizeChanged -= PlayBar_SizeChanged;
        _albumCover?.Dispose();
        _albumCover = null;
        _uiState.ClearReferences(this);
    }

    private void PlayBar_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        var isWide = e.NewSize.Width >= 859;
        var isVeryWide = e.NewSize.Width >= 1000;
        // MainPage already hides the whole PlayBar when the window is shorter than 300.
        // The UWP adaptive trigger checked the window height, not this fixed-height control.
        GridSongInfoContainer.IsVisible = true;
        Btns.IsVisible = isWide;
        SongInfoText.IsVisible = isWide;
        BtnLike.IsVisible = isVeryWide;
        BtnPlayRollType.IsVisible = isVeryWide;
        MainControlGrid.Margin = isVeryWide ? new Thickness(-200, 0) : new Thickness(0);
        PlayProgress.Margin = isVeryWide
            ? new Thickness(70, -5, 10, 0)
            : new Thickness(90, -5, 30, 0);
    }

    private IBrush GetBrushResource(object key, IBrush fallback) =>
        this.TryFindResource(key, out var resource) && resource is IBrush brush
            ? brush
            : fallback;

    private void RunOnUIThread(Action action)
    {
        _taskRunner.Forget(_notification.InvokeOnUIThread(action), "PlayBar UI update");
    }
}
