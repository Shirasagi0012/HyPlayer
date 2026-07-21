#region

using AsyncAwaitBestPractices;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Classes;
using HyPlayer.Controls;
using HyPlayer.NeteaseApi.ApiContracts;
using HyPlayer.NeteaseApi.ApiContracts.Login;
using HyPlayer.NeteaseApi.ApiContracts.Playlist;
using HyPlayer.NeteaseApi.ApiContracts.Recommend;
using HyPlayer.NeteaseApi.ApiContracts.User;
using HyPlayer.NeteaseApi.ApiContracts.Utils;
using HyPlayer.NeteaseApi;
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.AppData;
using HyPlayer.Services.Playback;
using HyPlayer.Services.Playback.Messages;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using Microsoft.Toolkit.Uwp.UI;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading.Tasks;

#endregion


// https://go.microsoft.com/fwlink/?LinkId=402352&clcid=0x804 上介绍了“空白页”项模板

namespace HyPlayer.Pages;

/// <summary>
///     可用于自身或导航至 Frame 内部的空白页。
/// </summary>
public sealed partial class BasePage : UserControl
{
    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();
    private readonly NeteaseCloudMusicApiHandler _api = Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly INavigationService _navigation = Ioc.Default.GetRequiredService<INavigationService>();
    private readonly IAuthService _auth = Ioc.Default.GetRequiredService<IAuthService>();
    private readonly IBackgroundTaskRunner _taskRunner = Ioc.Default.GetRequiredService<IBackgroundTaskRunner>();

    private readonly IPlaybackControlService _playback;
    private readonly PlaybackStateService _state;
    private readonly IPlayer _player;
    private MainWindow? _mainWindow;
    private Bitmap? _navItemCover;
    private bool _synchronizingSelection;
    private Task<FAContentDialogResult>? _loginDialogTask;
    private Task<FAContentDialogResult>? _preLoginHintDialogTask;

    public BasePage()
    {
        _playback = Ioc.Default.GetRequiredService<IPlaybackControlService>();
        _state = Ioc.Default.GetRequiredService<PlaybackStateService>();
        _player = Ioc.Default.GetRequiredService<IPlayer>();
        InitializeComponent();
        Ioc.Default.GetRequiredService<IUIStateService>().PageBase = this;
        Ioc.Default.GetRequiredService<IUIStateService>().GlobalTip = TheTeachingTip;

        WeakReferenceMessenger.Default.Register<TrackChangedMessage>(this, (r, m) => ((BasePage)r).OnChangePlayItem(m.Item));
        WeakReferenceMessenger.Default.Register<CoverChangedMessage>(this, (r, m) => ((BasePage)r).HyPlayList_OnSongCoverChanged(m.Item));

        Ioc.Default.GetRequiredService<INavigationService>().RootFrame = BaseFrame;
        BaseFrame.IsNavigationStackEnabled = !_setting.forceMemoryGarbage;
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
    }

    private void OnLoaded(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is not MainWindow window)
            return;

        _mainWindow = window;
        _mainWindow.AttachNavigationFrame(BaseFrame);
        _mainWindow.PaneButtonClickRequested += OnPaneButtonClickRequested;
        _mainWindow.SearchSubmitted += OnSearchSubmitted;
        _mainWindow.KeyDown += OnWindowKeyDown;
        _mainWindow.PointerPressed += OnWindowPointerPressed;

        if (!_player.IsInitialized)
            _taskRunner.Forget(InitializePlaybackAsync(), "initialize desktop audio and media controls");
    }

    private async Task InitializePlaybackAsync()
    {
        try
        {
            await _playback.InitializeAsync();
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _notification.ShowMessage("音频初始化失败", ex.Message);
        }
    }

    private void OnUnloaded(object? sender, RoutedEventArgs e)
    {
        if (_mainWindow is not null)
        {
            _mainWindow.PaneButtonClickRequested -= OnPaneButtonClickRequested;
            _mainWindow.SearchSubmitted -= OnSearchSubmitted;
            _mainWindow.KeyDown -= OnWindowKeyDown;
            _mainWindow.PointerPressed -= OnWindowPointerPressed;
            _mainWindow = null;
        }
    }

    private void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        WeakReferenceMessenger.Default.UnregisterAll(this);
        var uiState = Ioc.Default.GetRequiredService<IUIStateService>();
        uiState.ClearReferences(this);
        uiState.ClearReferences(TheTeachingTip);
        _navItemCover?.Dispose();
        _navItemCover = null;
    }

    private async void HyPlayList_OnSongCoverChanged(HyPlayItem playItem)
    {
        await RefreshNavItemCover(playItem);
    }


    private void OnWindowPointerPressed(object? sender, PointerPressedEventArgs args)
    {
        if (args.GetCurrentPoint(this).Properties.IsXButton1Pressed)
            if (Ioc.Default.GetRequiredService<IUIStateService>().IsExpanded)
                (Ioc.Default.GetRequiredService<IUIStateService>().BarPlayBar as PlayBar).CollapseExpandedPlayer();
            else
                _navigation.NavigateBack();
    }

    private void OnWindowKeyDown(object? sender, KeyEventArgs args)
    {
        if (args.Key == Key.BrowserBack)
        {
            if (Ioc.Default.GetRequiredService<IUIStateService>().IsExpanded)
                (Ioc.Default.GetRequiredService<IUIStateService>().BarPlayBar as PlayBar).CollapseExpandedPlayer();
            else
                _navigation.NavigateBack();
            args.Handled = true;
        }

        if (args.Key == Key.MediaPlayPause)
            if (_playback.IsPlaying)
                _playback.Pause();
            else if (!_playback.IsPlaying)
                _playback.Play();

        if (args.Key == Key.Escape)
            if (Ioc.Default.GetRequiredService<IUIStateService>().IsExpanded)
                (Ioc.Default.GetRequiredService<IUIStateService>().BarPlayBar as PlayBar).CollapseExpandedPlayer();
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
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
            dialog.CloseButtonClick += (_, _) => _mainWindow?.Close();
            _ = dialog.ShowAsync();
        }

        // 不要阻塞页面加载
        _ = UpdateManager.PopupVersionCheck(true);
        // Fire and Forget
        _ = LoadLoginData();
        /*
        if (e.Parameter is string)
            LoginDone();
        */
    }

    private async Task LoadLoginData()
    {
        try
        {
            if (Setting.LoadCookies() || _api?.Option.AdditionalParameters.Cookies.Count is > 0)
            {
                try
                {
                    await LoginDone();
                }
                catch
                {
                    // ignored
                }
            }
            else
            {
                _navigation.Navigate(typeof(Welcome));
            }
        }
        catch
        {
            // ignored
        }
    }

    private async void ButtonLogin_OnClick(FAContentDialog? sender, FAContentDialogButtonClickEventArgs? args)
    {
        if (string.IsNullOrWhiteSpace(TextBoxAccount.Text) || string.IsNullOrWhiteSpace(TextBoxPassword.Text))
        {
            InfoBarLoginHint.IsOpen = true;
            InfoBarLoginHint.Message = "用户名或密码不能为空";
            return;
        }

        DialogLogin.IsPrimaryButtonEnabled = false;
        DialogLogin.PrimaryButtonText = "登录中......";
        try
        {
            var queries = new Dictionary<string, object>();
            var account = TextBoxAccount.Text;
            var isPhone = IsPhoneRegex().IsMatch(account);
            var contryCode = string.Empty;
            if (account.StartsWith('+'))
            {
                isPhone = true;
                // get the string between '+' and ' '
                contryCode = account[1..account.IndexOf(' ')];
                account = account[(account.IndexOf(' ') + 1)..];
            }
            if (isPhone)
            {

                var response = await _api.RequestAsync(NeteaseApis.LoginCellphoneApi,
                    new LoginCellphoneRequest() { Cellphone = account, CountryCode = string.IsNullOrEmpty(contryCode) ? null : contryCode, Password = TextBoxPassword.Text });
                if (response.IsError)
                {
                    InfoBarLoginHint.IsOpen = true;
                    InfoBarLoginHint.Title = "登录失败";
                    DialogLogin.PrimaryButtonText = "登录";
                    DialogLogin.IsPrimaryButtonEnabled = true;
                    InfoBarLoginHint.Severity = FAInfoBarSeverity.Warning;
                    InfoBarLoginHint.Message = "登录失败 " + response.Error.Message;
                }
                else
                {
                    await SimpleCacher.ClearCacheAsync(CacheType.Login);
                    await LoginDone();
                }
            }
            else
            {
                var response = await _api.RequestAsync(NeteaseApis.LoginEmailApi,
                    new LoginEmailRequest() { Email = account, Password = TextBoxPassword.Text });
                if (response.IsError)
                {
                    InfoBarLoginHint.IsOpen = true;
                    InfoBarLoginHint.Title = "登录失败";
                    DialogLogin.PrimaryButtonText = "登录";
                    DialogLogin.IsPrimaryButtonEnabled = true;
                    InfoBarLoginHint.Severity = FAInfoBarSeverity.Warning;
                    InfoBarLoginHint.Message = "登录失败 " + response.Error.Message;
                }
                else
                {
                    await SimpleCacher.ClearCacheAsync(CacheType.Login);
                    await LoginDone();
                }
            }
        }
        catch (Exception ex)
        {
            DialogLogin.IsPrimaryButtonEnabled = true;
            InfoBarLoginHint.IsOpen = true;
            InfoBarLoginHint.Severity = FAInfoBarSeverity.Error;
            InfoBarLoginHint.Message = "登录失败 " + ex;
        }
    }

    private void ButtonCloseLoginForm_Click(FAContentDialog sender, FAContentDialogButtonClickEventArgs args)
    {
        _navigation.NavigateBack();
    }

    public async Task<bool> LoginDone()
    {
        LoginStatusResponse LoginStatus;
        var result = await SimpleCacher.GetOrCreateCacheAsync(CacheType.Login, "userStatus", async () =>
        {
            var result = await _api.RequestAsync(NeteaseApis.LoginStatusApi);
            if (result.IsError)
            {
                _notification.ShowMessage("登录失败", result.Error?.Message);
                return null;
            }
            return result.Value;
        });

        if (result is null)
            return false;

        LoginStatus = result;

        if (LoginStatus.Account == null) return false;
        InfoBarLoginHint.IsOpen = true;
        InfoBarLoginHint.Title = "登录成功";
        //存储Cookie
        Setting.SaveCookies();
        if (LoginStatus.Profile != null)
            _auth.CurrentUser = LoginStatus.Profile.MapToNcUser();
        else
            _auth.CurrentUser = new NCUser
            {
                Avatar = "avares://HyPlayer/Assets/icon.png",
                Id = LoginStatus.Account.Id,
                Name = LoginStatus.Account.UserName,
                Signature = "此账号未进行手机号验证, 请使用网易云音乐客户端登录后再继续操作"
            };

        _auth.IsLoggedIn = true;
        NavItemLogin.Content = _auth.CurrentUser.Name;
        if (Uri.TryCreate(
                _auth.CurrentUser.Avatar + "?param=" + StaticSource.PICSIZE_NAVITEM_USERAVATAR,
                UriKind.Absolute,
                out var avatarUri))
        {
            var avatar = await ImageCache.Instance.GetFromCacheAsync(avatarUri);
            if (avatar is not null)
                NavItemLogin.IconSource = new FAImageIconSource { Source = avatar };
        }
        InfoBarLoginHint.Severity = FAInfoBarSeverity.Success;
        InfoBarLoginHint.Message = "欢迎 " + _auth.CurrentUser.Name;
        HideLoginDialogIfOpen();
        //加载我喜欢的歌
        _ = LoadMyLikelist();
        _ = LoadSongList();

        // 执行签到操作
        // DoDailySign();

        var authService = Ioc.Default.GetRequiredService<IAuthService>();
        authService.NotifyLoginCompleted();
        // PORT-TODO(Stage 1): Restore JumpList refresh through the unpackaged
        // desktop host after the Windows shell integration boundary is migrated.
        if (_setting.noImage)
        {
            _navigation.Navigate(typeof(Welcome));
        }
        else
        {
            NavMain.SelectedItem = NavItemLogin;
        }

        return true;
    }

    private static async Task LoadMyLikelist()
    {
        var api = Ioc.Default.GetRequiredService<NeteaseCloudMusicApiHandler>();
        var auth = Ioc.Default.GetRequiredService<IAuthService>();
        var notification = Ioc.Default.GetRequiredService<INotificationService>();
        var ids = await SimpleCacher.GetOrCreateCacheAsync(CacheType.Login, "likedSongs", async () =>
        {
            var js = await api.RequestAsync(NeteaseApis.LikelistApi, new LikelistRequest() { Uid = auth.CurrentUser!.Id });
            if (js.IsError)
            {
                notification.ShowMessage("获取喜欢列表失败", js.Error?.Message);
                return null;
            }

            return js.Value;
        });

        var likedSongs = ids?.TrackIds?.ToList() ?? [];
        auth.LikedSongs.Clear();
        auth.LikedSongs.AddRange(likedSongs);
    }

    public async Task LoadSongList()
    {
        //加载用户歌单
        var nowitem = NavItemsMyList;
        var jv = await SimpleCacher.GetOrCreateCacheAsync(CacheType.Login, "mySongList", async () =>
        {
            var json = await _api.RequestAsync(NeteaseApis.UserPlaylistApi,
                new UserPlaylistRequest() { Uid = _auth.CurrentUser!.Id });
            if (json.IsError)
            {
                _notification.ShowMessage("获取歌单失败", json.Error?.Message);
                return null;
            }

            return json.Value;
        });

        NavItemsLikeList.MenuItems.Clear();
        NavItemsMyList.MenuItems.Clear();
        NavItemsLikeList.IsVisible = true;
        NavItemsAddPlaylist.IsVisible = true;
        NavItemsMyList.IsVisible = true;
        NavItemsMyLovedPlaylist.IsVisible = true;
        _auth.MySongLists.Clear();
        var isliked = false;
        foreach (var jToken in jv?.Playlists ?? [])
            if (jToken.Subscribed)
            {
                var item = new FANavigationViewItem
                {
                    Content = jToken.Name,
                    Tag = "Playlist" + jToken.Id,
                    IconSource = new FAFontIconSource
                    {
                        Glyph = "\uE142"
                    }
                };
                NavItemsLikeList.MenuItems.Add(item);
            }
            else
            {
                _auth.MySongLists.Add(jToken.MapToNCPlayList());
                if (!isliked)
                {
                    isliked = true;
                    continue;
                }

                var item = new FANavigationViewItem
                {
                    IconSource = new FAFontIconSource
                    {
                        Glyph = jToken.Privacy == 0 ? "\uE142" : "\uE72E"
                    },
                    Content = jToken.Name,
                    Tag = "Playlist" + jToken.Id,
                };
                if (jToken.Privacy == 0)
                    item.IconSource.Foreground = new SolidColorBrush(Color.FromArgb(255, 211, 39, 100));

                NavItemsMyList.MenuItems.Add(item);
            }

    }

    private async void NavMain_OnSelectionChanged(object? sender,
                                                  FANavigationViewSelectionChangedEventArgs args)
    {
        if (_synchronizingSelection || Ioc.Default.GetRequiredService<INavigationService>().NavigatingBack) return;
        var nowitem = args.SelectedItemContainer as FANavigationViewItem;
        if (Ioc.Default.GetRequiredService<INavigationService>().NavigationHistory.Count > 1)
            NavMain.IsBackEnabled = true;
        if (nowitem.Tag is null) return;

        if (nowitem.Tag.ToString() == "PageMe" && !_auth.IsLoggedIn)
        {
            _api?.Option.Cookies.Clear();//清一遍Cookie防止出错
            await ShowPreLoginHintAsync();
            return;
        }

        if (nowitem.Tag.ToString() == "MusicCloud") _navigation.Navigate(typeof(MusicCloudPage));

        if (nowitem.Tag.ToString() == "DailyRcmd")
            _navigation.Navigate(typeof(SongListDetail), new NCPlayList
            {
                Cover = "avares://HyPlayer/Assets/icon.png",
                Creator = new NCUser
                {
                    Avatar = "https://p1.music.126.net/KxePid7qTvt6V2iYVy-rYQ==/109951165050882728.jpg",
                    Id = "1",
                    Name = "网易云音乐",
                    Signature = "网易云音乐官方账号 "
                },
                IsDailyRecommend = true,
                HasSubscribed = false,
                Name = "每日歌曲推荐",
                Description = "根据你的口味生成，每天6:00更新"
            });

        if (nowitem.Tag.ToString() == "SonglistMyLike")
        {
            _navigation.Navigate(typeof(SongListDetail), _auth.MySongLists[0].PlaylistId);
            return;
        }

        if (nowitem.Tag.ToString().StartsWith("Playlist"))
            _navigation.Navigate(typeof(SongListDetail), nowitem.Tag.ToString()[8..]);

        switch (nowitem.Tag.ToString())
        {
            case "PageMe":
                _navigation.Navigate(typeof(Me), null);
                break;
            case "PageSearch":
                _navigation.Navigate(typeof(Search), null);
                break;
            case "PageHome":
                _navigation.Navigate(typeof(HomePage), null);
                break;
            case "PageSettings":
                _navigation.Navigate(typeof(Settings), null);
                break;
            case "PageLocal":
                _navigation.Navigate(typeof(LocalMusicPage), null);
                break;
            case "PageHistory":
                _navigation.Navigate(typeof(History), null);
                break;
            case "PageFavorite":
                _navigation.Navigate(typeof(PageFavorite), null);
                break;
        }
    }

    // Invoked events of not-for-navigation items can be handled separately.
    // Meanwhile we set "SelectsOnInvoked" property of these items "False" to avoid the navigation pane indicator being set to them.
    private void NavMain_ItemInvoked(object? sender,
                                           FANavigationViewItemInvokedEventArgs args)
    {
        var invokedItemTag = (args.InvokedItemContainer as FANavigationViewItem)?.Tag?.ToString();
        if (invokedItemTag is null || invokedItemTag == string.Empty) return;
        switch (invokedItemTag)
        {
            case "SonglistCreate":
                {
                    _ = new CreateSonglistDialog().ShowAsync();
                    break;
                }
            case "HeartBeat":
                Api.EnterIntelligencePlay().SafeFireAndForget();
                break;
        }
    }

    private void TextBoxAccount_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter) TextBoxPassword.Focus();
    }

    private void TextBoxPassword_OnKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
            _ = BeginLoginFromKeyboardAsync();
    }

    private Task BeginLoginFromKeyboardAsync()
    {
        ButtonLogin_OnClick(null, null);
        return Task.CompletedTask;
    }

    private void NavigationViewItem_Tapped(object? sender, TappedEventArgs e)
    {
        NavMain.SelectedItem = sender;
    }

    private void OnSearchSubmitted(object? sender, string searchText)
    {
        _navigation.Navigate(typeof(Search), searchText);
    }

    private void ItemPublicPlayList_Click(object sender, RoutedEventArgs e)
    {
        /*
        try
        {
            var result = await _api.RequestAsync(NeteaseApis.PlaylistPrivacyApi,
                                             new PlaylistPrivacyRequest() { Id = nowplid });
            if (result.IsError)
            {
                _notification.ShowMessage("公开歌单失败", result.Error.Message);
                return;
            }

            _notification.ShowMessage("成功公开歌单");
            _ = LoadSongList();
        }
        catch (Exception ex)
        {
            _notification.ShowMessage("公开歌单失败", ex.Message);
        }
        */
    }

    private void ItemDelPlayList_Click(object sender, RoutedEventArgs e)
    {
        /*
        try
        {
            var json = await _api.RequestAsync(NeteaseApis.PlaylistDeleteApi,
                                             new PlaylistDeleteRequest() { Id = nowplid });
            if (json.IsError)
            {
                _notification.ShowMessage("删除失败", json.Error.Message);
                return;
            }
            _notification.ShowMessage("成功删除");
            _ = LoadSongList();
        }
        catch (Exception ex)
        {
            _notification.ShowMessage("删除失败", ex.Message);
        }
         */
    }


    private void TheTeachingTip_OnCloseButtonClick(FATeachingTip sender, EventArgs args)
    {
        Ioc.Default.GetRequiredService<IUIStateService>().TeachingTipList.Clear();
    }

    private void OnChangePlayItem(HyPlayItem item)
    {
        _ = _notification.InvokeOnUIThread(() =>
        {
            if (item != null)
            {
                NavItemSongName.Text = item.Name;
                NavItemArtist.Text = item.ArtistString;
            }
        });
    }

    public async Task RefreshNavItemCover(HyPlayItem playItem)
    {
        if (_state.CoverBytes is not { Length: > 0 } coverBytes) return;
        _ = _notification.InvokeOnUIThread(async () =>
        {
            if (!Ioc.Default.GetRequiredService<IUIStateService>().IsExpanded && !_setting.noImage)
            {
                try
                {
                    if (playItem != _state.NowPlayingItem) return;
                    using var managedStream = new MemoryStream(coverBytes, writable: false);
                    var cover = new Bitmap(managedStream);
                    var previousCover = _navItemCover;
                    _navItemCover = cover;
                    NavItemImage.Source = cover;
                    if (NavItemImageBackground.Fill is ImageBrush imageBrush)
                        imageBrush.Source = cover;
                    previousCover?.Dispose();
                }
                catch
                {
                }
            }
        });
    }

    private void BaseFrame_Navigated(object? sender, FANavigationEventArgs e)
    {
        SynchronizeNavigationSelection(e.SourcePageType, e.Parameter);
    }

    private void SynchronizeNavigationSelection(Type pageType, object? parameter)
    {
        FANavigationViewItem? selectedItem = pageType switch
        {
            var type when type == typeof(HomePage) => NavItemPageHome,
            var type when type == typeof(Me) => NavItemLogin,
            var type when type == typeof(Settings) => NavItemPageSettings,
            var type when type == typeof(LocalMusicPage) => NavItemPageLocal,
            var type when type == typeof(History) => PageHistory,
            var type when type == typeof(PageFavorite) => NavItemPageFavorite,
            var type when type == typeof(MusicCloudPage) => NavItemMusicCloud,
            var type when type == typeof(SongListDetail) => FindSongListNavigationItem(parameter),
            _ => null
        };

        NavMain.IsBackEnabled = BaseFrame.CanGoBack || _navigation.NavigationHistory.Count > 1;
        if (selectedItem is null || ReferenceEquals(NavMain.SelectedItem, selectedItem))
            return;

        _synchronizingSelection = true;
        try
        {
            NavMain.SelectedItem = selectedItem;
        }
        finally
        {
            _synchronizingSelection = false;
        }
    }

    private FANavigationViewItem? FindSongListNavigationItem(object? parameter)
    {
        var playlistId = parameter switch
        {
            string id => id,
            NCPlayList playlist => playlist.PlaylistId,
            _ => null
        };
        if (string.IsNullOrEmpty(playlistId))
            return null;

        if (_auth.MySongLists.FirstOrDefault()?.PlaylistId == playlistId)
            return NavItemsMyLovedPlaylist;

        return FindNavigationItemByTag(NavMain.MenuItems, "Playlist" + playlistId)
               ?? FindNavigationItemByTag(NavMain.FooterMenuItems, "Playlist" + playlistId);
    }

    private static FANavigationViewItem? FindNavigationItemByTag(
        IEnumerable<object> items,
        string tag)
    {
        foreach (var item in items.OfType<FANavigationViewItem>())
        {
            if (string.Equals(item.Tag?.ToString(), tag, StringComparison.Ordinal))
                return item;

            var child = FindNavigationItemByTag(item.MenuItems, tag);
            if (child is not null)
                return child;
        }

        return null;
    }

    private async void BtnApiAddParamClick(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.Launcher is not { } launcher ||
            !await launcher.LaunchUriAsync(new Uri("https://github.com/HyPlayer/HyPlayer/wiki/%E5%85%B3%E4%BA%8E-%60ApiAdditionalParameter%60")))
        {
            _notification.ShowMessage("无法打开链接", "当前平台未能启动默认浏览器");
        }
        _navigation.Navigate(typeof(TestPage));
    }

    private void ButtonPreLoginPrimary_Click(FAContentDialog sender, FAContentDialogButtonClickEventArgs args)
    {
        _taskRunner.Forget(ShowLoginAfterPreLoginHintAsync(), "open login dialog after pre-login notice");
    }
    private async void BtnCurrentDeviceIdClick(object? sender, RoutedEventArgs e)
    {
        try
        {
            // Use the stable per-installation identifier supplied by the desktop app-data service.
            var deviceId = AppData.Current.InstallationId;
            var androidId = deviceId.ToString("N")[..16];
            var imei = deviceId.ToString("N")[16..];
            var rst = await _api.RequestAsync(NeteaseApis.LoginAnnounceDeviceApi, new LoginAnnounceDeviceRequest
            {
                Imei = imei,
                AndroidId = androidId,
                LocalId = null,
                DeviceName = Environment.MachineName,
            });
            if (rst.IsError)
            {
                _notification.ShowMessage("设备ID注册失败, 请尝试其他方案", "获取失败: " + rst.Error.Message);
                return;
            }
            _notification.ShowMessage("设备ID注册成功", "临时用户 ID: " + rst.Value.Data?.Id);
            HidePreLoginHintIfOpen();
            _taskRunner.Forget(ShowLoginAfterPreLoginHintAsync(), "open login dialog after device registration");
        }
        catch (Exception ex)
        {
            _notification.ShowMessage("设备ID注册失败, 请尝试其他方案", "错误: " + ex.Message);
            return;
        }
    }
    private void OnPaneButtonClickRequested(object? sender, EventArgs e) =>
        NavMain.IsPaneOpen = !NavMain.IsPaneOpen;

    public async Task<FAContentDialogResult> ShowPreLoginHintAsync()
    {
        if (_preLoginHintDialogTask is { IsCompleted: false } activeTask)
            return await activeTask;

        var task = DialogPreLoginHint.ShowAsync(GetDialogHost());
        _preLoginHintDialogTask = task;
        try
        {
            return await task;
        }
        finally
        {
            if (ReferenceEquals(_preLoginHintDialogTask, task))
                _preLoginHintDialogTask = null;
        }
    }

    private async Task<FAContentDialogResult> ShowLoginDialogAsync()
    {
        if (_loginDialogTask is { IsCompleted: false } activeTask)
            return await activeTask;

        var task = DialogLogin.ShowAsync(GetDialogHost());
        _loginDialogTask = task;
        try
        {
            return await task;
        }
        finally
        {
            if (ReferenceEquals(_loginDialogTask, task))
                _loginDialogTask = null;
        }
    }

    private async Task ShowLoginAfterPreLoginHintAsync()
    {
        var preLoginTask = _preLoginHintDialogTask;
        if (preLoginTask is not null)
            await preLoginTask;

        await ShowLoginDialogAsync();
    }

    private void HideLoginDialogIfOpen()
    {
        if (_loginDialogTask is { IsCompleted: false })
            DialogLogin.Hide();
    }

    private void HidePreLoginHintIfOpen()
    {
        if (_preLoginHintDialogTask is { IsCompleted: false })
            DialogPreLoginHint.Hide();
    }

    private TopLevel GetDialogHost() =>
        _mainWindow ?? TopLevel.GetTopLevel(this) ??
        throw new InvalidOperationException("The BasePage dialog host is not attached to a TopLevel.");

    [GeneratedRegex("^[0-9]+$")]
    private static partial Regex IsPhoneRegex();
}
