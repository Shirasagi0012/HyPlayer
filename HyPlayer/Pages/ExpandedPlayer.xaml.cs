using ALRC.Abstraction;
using ALRC.Converters;
using ALRC.Converters.Enhancers;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using FluentAvalonia.UI.Controls;
using FluentAvalonia.UI.Navigation;
using HyPlayer.Classes;
using HyPlayer.Classes.LyricParser.Abstraction;
using HyPlayer.Controls;
using HyPlayer.HyPlayControl;
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.Playback;
using HyPlayer.Services.Playback.Messages;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using HyPlayer.ViewModels;
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading.Tasks;

namespace HyPlayer.Pages;

/// <summary>
/// Displays the current cover, song information and the Stage 1 basic lyric view.
/// </summary>
public sealed partial class ExpandedPlayer : UserControl
{
    public static readonly StyledProperty<string> NowPlaybackSpeedProperty =
        AvaloniaProperty.Register<ExpandedPlayer, string>(nameof(NowPlaybackSpeed), "x1");

    public static readonly StyledProperty<bool> ShowTranslationProperty =
        AvaloniaProperty.Register<ExpandedPlayer, bool>(nameof(ShowTranslation));

    public static readonly StyledProperty<bool> ShowRomajiProperty =
        AvaloniaProperty.Register<ExpandedPlayer, bool>(nameof(ShowRomaji));

    private const double ResponsiveBreakpointWidth = 800;
    private static Window? s_compactPlayerWindow;
    private readonly AudioGraphPlayer _player = Ioc.Default.GetRequiredService<AudioGraphPlayer>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly INavigationService _navigation = Ioc.Default.GetRequiredService<INavigationService>();
    private readonly IBackgroundTaskRunner _taskRunner = Ioc.Default.GetRequiredService<IBackgroundTaskRunner>();
    private readonly IUIStateService _uiState = Ioc.Default.GetRequiredService<IUIStateService>();
    private ExpandedWindowMode _windowMode = ExpandedWindowMode.Both;
    private WindowState _windowStateBeforeFullScreen = WindowState.Normal;
    private bool _isManualChangeMode;
    private bool _isCleanedUp;

    private IPlaylistService Playlist => ViewModel.Playlist;
    private IPlaybackControlService PlaybackControl => ViewModel.Control;
    private PlaybackStateService PlaybackState => ViewModel.State;

    // These public members are retained for callers and diagnostics that used the
    // original ExpandedPlayer surface.
    public bool jumpedLyrics;
    public double lastChangedLyricWidth;
    public HyPlayItem? _lastSong;
    public Color? albumMainColor;
    public int _stopwatch = 3;
    public List<SongLyric> _lyricList = [];

    public ExpandedPlayerViewModel ViewModel { get; }
    public Setting Setting => ViewModel.Settings;
    public BrushManagement BrushManagement => _uiState.BrushManagement;

    public double LyricShowSize { get; set; }
    public double LyricWidth { get; set; }
    public double LyricFontSize => Setting.lyricSize > 0 ? Setting.lyricSize : 34;
    public double TranslationFontSize => Setting.translationSize > 0 ? Setting.translationSize : LyricFontSize / 2;
    public double RomajiFontSize => Setting.romajiSize > 0 ? Setting.romajiSize : LyricFontSize / 2;

    public string NowPlaybackSpeed
    {
        get => GetValue(NowPlaybackSpeedProperty);
        set => SetValue(NowPlaybackSpeedProperty, value);
    }

    public bool ShowTranslation
    {
        get => GetValue(ShowTranslationProperty);
        set => SetValue(ShowTranslationProperty, value);
    }

    public bool ShowRomaji
    {
        get => GetValue(ShowRomajiProperty);
        set => SetValue(ShowRomajiProperty, value);
    }

    public ExpandedPlayer()
    {
        ViewModel = Ioc.Default.GetRequiredService<ExpandedPlayerViewModel>();
        DataContext = this;
        InitializeComponent();

        ViewModel.PropertyChanged += ViewModel_PropertyChanged;
        ActualThemeVariantChanged += ExpandedPlayer_ActualThemeVariantChanged;
        AddHandler(FAFrame.NavigatedToEvent, OnNavigatedTo);
        AddHandler(FAFrame.NavigatedFromEvent, OnNavigatedFrom);
    }

    private void OnNavigatedTo(object? sender, FANavigationEventArgs e)
    {
        _uiState.IsInBackground = false;
        _uiState.PageExpandedPlayer = this;
        ViewModel.SyncFromState();
        OnSongChange(PlaybackState.NowPlayingItem);
        RefreshAlbumCover(PlaybackState.NowPlayingItem);
        ChangeWindowMode();
        StartExpandAnimation();
    }

    private void OnNavigatedFrom(object? sender, FANavigationEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window { WindowState: WindowState.FullScreen } window)
            window.WindowState = _windowStateBeforeFullScreen;

        CleanupPageReferences();
    }

    private void Page_Loaded(object? sender, RoutedEventArgs e)
    {
        _uiState.PageExpandedPlayer = this;
        if (_uiState.PageMain is MainPage mainPage)
            mainPage.IsExpandedPlayerInitialized = true;

        ShowTranslation = _uiState.ShowLyricTrans;
        ShowRomaji = _uiState.ShowLyricSound;
        ToggleButtonTranslation.IsChecked = ShowTranslation;
        ToggleButtonSound.IsChecked = ShowRomaji;
        BtnToggleTinyMode.IsChecked = s_compactPlayerWindow is not null;
        if (TopLevel.GetTopLevel(this) is Window window)
            BtnToggleFullScreen.IsChecked = window.WindowState == WindowState.FullScreen;

        ImageAlbum.CornerRadius = Setting.albumRound ? new CornerRadius(300) : new CornerRadius(16);
        ShadowTarget.CornerRadius = ImageAlbum.CornerRadius;
        ImageAlbum.BorderThickness = new Thickness(Setting.albumBorderLength);

        ViewModel.SyncFromState();
        LoadLyricsBox();
        RefreshAlbumCover(PlaybackState.NowPlayingItem);
        ChangeWindowMode();
        UpdatePlaybackSpeedText();
    }

    private void Page_Unloaded(object? sender, RoutedEventArgs e) => CleanupPageReferences();

    private void CleanupPageReferences()
    {
        if (_isCleanedUp)
            return;

        _isCleanedUp = true;
        ViewModel.PropertyChanged -= ViewModel_PropertyChanged;
        ViewModel.IsActive = false;
        ActualThemeVariantChanged -= ExpandedPlayer_ActualThemeVariantChanged;
        _uiState.ClearReferences(this);
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(ExpandedPlayerViewModel.LyricInfo))
        {
            _lyricList = ViewModel.LyricInfo?.Lyrics ?? [];
            Dispatcher.UIThread.Post(() => LyricList.ItemsSource = _lyricList, DispatcherPriority.Background);
        }

        if (e.PropertyName is nameof(ExpandedPlayerViewModel.LyricInfo) or nameof(ExpandedPlayerViewModel.LyricIndex))
            Dispatcher.UIThread.Post(ScrollToCurrentLyric, DispatcherPriority.Background);
    }

    private void ExpandedPlayer_ActualThemeVariantChanged(object? sender, EventArgs e)
    {
        ApplyStaticBackground();
        BrushManagement.IsBright = ActualThemeVariant == ThemeVariant.Light;
    }

    private void ExpandedPlayer_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        LyricWidth = Math.Max((_windowMode == ExpandedWindowMode.Both ? e.NewSize.Width / 2 : e.NewSize.Width) - 56, 0);
        LyricShowSize = LyricFontSize;

        var panelWidth = _windowMode == ExpandedWindowMode.Both ? e.NewSize.Width / 2 : e.NewSize.Width;
        var coverSize = Math.Clamp(Math.Min(panelWidth - 88, e.NewSize.Height - 250), 160, 620);
        ShadowTarget.Width = coverSize;
        ShadowTarget.Height = coverSize;

        if (_isManualChangeMode)
            return;

        var nextMode = e.NewSize.Width <= ResponsiveBreakpointWidth
            ? ExpandedWindowMode.CoverOnly
            : ExpandedWindowMode.Both;
        if (_windowMode != nextMode)
        {
            _windowMode = nextMode;
            ChangeWindowMode();
        }
    }

    public void SingleViewModeToggle()
    {
        if (_windowMode == ExpandedWindowMode.Both)
            return;

        _isManualChangeMode = true;
        _windowMode = _windowMode == ExpandedWindowMode.LyricOnly
            ? ExpandedWindowMode.CoverOnly
            : ExpandedWindowMode.LyricOnly;
        ChangeWindowMode();
    }

    private void ChangeWindowMode()
    {
        BtnToggleAlbum.IsChecked = _windowMode is ExpandedWindowMode.Both or ExpandedWindowMode.CoverOnly;
        BtnToggleLyric.IsChecked = _windowMode is ExpandedWindowMode.Both or ExpandedWindowMode.LyricOnly;

        LeftPanel.IsVisible = BtnToggleAlbum.IsChecked;
        RightPanel.IsVisible = BtnToggleLyric.IsChecked;
        ContentGrid.ColumnDefinitions[0].Width = LeftPanel.IsVisible
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);
        ContentGrid.ColumnDefinitions[1].Width = RightPanel.IsVisible
            ? new GridLength(1, GridUnitType.Star)
            : new GridLength(0);
    }

    private void BtnToggleWindowsMode_Checked(object? sender, RoutedEventArgs e)
    {
        _isManualChangeMode = true;
        Dispatcher.UIThread.Post(() =>
        {
            if (!BtnToggleAlbum.IsChecked && !BtnToggleLyric.IsChecked)
            {
                if (ReferenceEquals(sender, BtnToggleAlbum))
                    BtnToggleLyric.IsChecked = true;
                else
                    BtnToggleAlbum.IsChecked = true;
            }

            _windowMode = (BtnToggleAlbum.IsChecked, BtnToggleLyric.IsChecked) switch
            {
                (true, true) => ExpandedWindowMode.Both,
                (true, false) => ExpandedWindowMode.CoverOnly,
                _ => ExpandedWindowMode.LyricOnly
            };
            ChangeWindowMode();
        }, DispatcherPriority.Background);
    }

    private void LeftPanel_Tapped(object? sender, TappedEventArgs e)
    {
        if (e.Source is HyperlinkButton)
            return;

        SingleViewModeToggle();
    }

    public void LoadLyricsBox()
    {
        _lyricList = PlaybackState.LyricInfo?.Lyrics ?? [];
        LyricList.ItemsSource = _lyricList;
        ScrollToCurrentLyric();
    }

    private void ScrollToCurrentLyric()
    {
        var index = ViewModel.LyricIndex;
        if (index >= 0 && index < _lyricList.Count)
            LyricList.ScrollIntoView(_lyricList[index]);
    }

    private void LyricLine_Tapped(object? sender, TappedEventArgs e)
    {
        if (sender is not Border { DataContext: SongLyric line })
            return;

        jumpedLyrics = true;
        _taskRunner.Forget(
            PlaybackControl.SeekAsync(line.LyricLine.StartTime + ViewModel.LyricService.LyricOffset),
            "seek from expanded lyric line");
    }

    private void ToggleButtonTranslation_OnClick(object? sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            ShowTranslation = ToggleButtonTranslation.IsChecked;
            _uiState.ShowLyricTrans = ShowTranslation;
        }, DispatcherPriority.Background);

    private void ToggleButtonSound_OnClick(object? sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            ShowRomaji = ToggleButtonSound.IsChecked;
            _uiState.ShowLyricSound = ShowRomaji;
        }, DispatcherPriority.Background);

    private void AlbumHyperlinkBtn_OnTapped(object? sender, RoutedEventArgs e)
    {
        var item = PlaybackState.NowPlayingItem;
        if (item is null)
            return;

        var navigated = false;
        if (item.ItemType == HyPlayItemType.Netease && item.Album?.Id is not null and not "0")
        {
            _navigation.Navigate(typeof(AlbumPage), item.Album.Id);
            navigated = true;
        }
        else if (item.Artist?.FirstOrDefault()?.Type == HyPlayItemType.Radio)
        {
            _navigation.Navigate(typeof(RadioPage), item.Album?.Id);
            navigated = true;
        }

        if (navigated && _uiState.BarPlayBar is PlayBar playBar)
            playBar.CollapseExpandedPlayer();
    }

    private async void TextBlockSinger_OnTapped(object? sender, RoutedEventArgs e)
    {
        var item = PlaybackState.NowPlayingItem;
        if (item?.Artist is not { Count: > 0 } artists)
            return;

        if (item.ItemType == HyPlayItemType.Netease && artists.Count > 1)
        {
            await new ArtistSelectDialog(artists).ShowAsync();
            return;
        }

        var navigated = false;
        if (item.ItemType == HyPlayItemType.Netease)
        {
            _navigation.Navigate(typeof(ArtistPage), artists[0].Id);
            navigated = true;
        }
        else if (artists[0].Type == HyPlayItemType.Radio)
        {
            _navigation.Navigate(typeof(Me), artists[0].Id);
            navigated = true;
        }

        if (navigated && _uiState.BarPlayBar is PlayBar playBar)
            playBar.CollapseExpandedPlayer();
    }

    private async void CopySongName_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this)?.Clipboard is { } clipboard)
            await clipboard.SetTextAsync(ViewModel.SongName ?? string.Empty);
    }

    private async void SaveAlbumImage_Click(object? sender, RoutedEventArgs e)
    {
        try
        {
            var topLevel = TopLevel.GetTopLevel(this);
            var item = PlaybackState.NowPlayingItem;
            if (topLevel is null || item is null)
                return;

            var file = await topLevel.StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions
            {
                Title = "保存专辑封面",
                SuggestedFileName = $"{item.Name}-Cover.jpg",
                FileTypeChoices =
                [
                    new FilePickerFileType("图片文件")
                    {
                        Patterns = ["*.jpg", "*.jpeg", "*.png"]
                    }
                ]
            });
            if (file is null)
                return;

            await using var output = await file.OpenWriteAsync();
            output.SetLength(0);

            if (Uri.TryCreate(item.Album?.Cover, UriKind.Absolute, out var coverUri) &&
                coverUri.Scheme is "http" or "https")
            {
                using var response = await Ioc.Default.GetRequiredService<HttpClient>().GetAsync(coverUri);
                response.EnsureSuccessStatusCode();
                await response.Content.CopyToAsync(output);
            }
            else if (PlaybackState.CoverStream is not null)
            {
                using var cover = PlaybackState.CoverStream.CloneStream();
                using var input = cover.AsStreamForRead();
                await input.CopyToAsync(output);
            }
            else
            {
                throw new InvalidOperationException("当前歌曲没有可保存的专辑封面。");
            }
        }
        catch (Exception ex)
        {
            _notification.ShowMessage("专辑封面保存失败", ex.Message);
        }
    }

    private async void BtnLoadLocalLyric(object? sender, RoutedEventArgs e)
    {
        try
        {
            var topLevel = TopLevel.GetTopLevel(this);
            if (topLevel is null)
                return;

            var files = await topLevel.StorageProvider.OpenFilePickerAsync(new FilePickerOpenOptions
            {
                Title = "加载本地歌词",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("歌词文件")
                    {
                        Patterns = ["*.qrc", "*.lrc", "*.yrc", "*.alrc", "*.ttml", "*.lys"]
                    }
                ]
            });
            var file = files.FirstOrDefault();
            if (file is null)
                return;

            await using var stream = await file.OpenReadAsync();
            using var reader = new StreamReader(stream);
            var content = await reader.ReadToEndAsync();
            var extension = Path.GetExtension(file.Name).ToLowerInvariant();
            ILyricConverter<string> converter = extension switch
            {
                ".qrc" => new QQLyricConverter(),
                ".yrc" => new NeteaseYrcConverter(),
                ".lrc" => new ALRC.Converters.LrcConverter(),
                ".alrc" => new ALRCConverter(),
                ".ttml" => new AppleSyllableConverter(),
                ".lys" => new LyricifySyllableConverter(),
                _ => throw new NotSupportedException($"不支持的歌词格式：{extension}")
            };

            var alrc = converter.Convert(content);
            var lrc = new ALRC.Converters.LrcConverter().ConvertBack(alrc);
            var translation = new LrcTranslationEnhancer().Extract(alrc);
            var lyricSource = new HyALRCLyricInfo
            {
                PureLyrics = lrc,
                TrLyrics = translation,
                ALRC = alrc,
                LyricMetadata =
                [
                    new LyricInfoMetadata
                    {
                        Key = "lyric_source",
                        Value = "本地歌词",
                        DisplayName = "歌词来源",
                        ActionUri = file.Path.LocalPath
                    }
                ],
                SongMetadata = []
            };

            var lyricInfo = new HyLyricInfo
            {
                LyricMetadata = lyricSource.LyricMetadata,
                PureLyricInfo = lyricSource,
                SongMetadata = lyricSource.SongMetadata,
                Lyrics = Utils.ConvertPureLyric(lyricSource.PureLyrics)
            };
            Utils.ConvertTranslation(lyricSource.TrLyrics, lyricInfo.Lyrics);
            PlaybackState.LyricInfo = lyricInfo;
            PlaybackState.LyricIndex = 0;
            WeakReferenceMessenger.Default.Send(new LyricLoadedMessage(lyricInfo));

            if (PlaybackState.NowPlayingItem is { ItemType: HyPlayItemType.Netease, Id: { Length: > 0 } id })
            {
                _taskRunner.Forget(
                    SimpleCacher.GetOrCreateCacheAsync(
                        CacheType.HyLyricInfo,
                        id,
                        () => Task.FromResult(lyricInfo),
                        forceRefresh: true),
                    "cache manually loaded lyric");
            }
        }
        catch (Exception ex)
        {
            _notification.ShowMessage("歌词加载失败", ex.Message);
        }
    }

    private void BtnSpeedMinusClick(object? sender, RoutedEventArgs e) => ChangePlaybackSpeed(-0.1);

    private void BtnSpeedPlusClick(object? sender, RoutedEventArgs e) => ChangePlaybackSpeed(0.1);

    private void ChangePlaybackSpeed(double delta)
    {
        var source = PlaybackState.NowPlayingItem?.PlayItem?.AudioGraphPlaybackSource;
        if (source is null)
            return;

        var speed = Math.Clamp(_player.GetPlaybackSourceSpeed(source) + delta, 0.5, 2.0);
        _player.SetPlaybackSourceSpeed(speed, source);
        NowPlaybackSpeed = $"x{speed:0.0}";
    }

    private void TbNowSpeed_OnTapped(object? sender, RoutedEventArgs e)
    {
        var source = PlaybackState.NowPlayingItem?.PlayItem?.AudioGraphPlaybackSource;
        if (source is null)
            return;

        _player.SetPlaybackSourceSpeed(1, source);
        NowPlaybackSpeed = "x1";
    }

    private void UpdatePlaybackSpeedText()
    {
        var source = PlaybackState.NowPlayingItem?.PlayItem?.AudioGraphPlaybackSource;
        NowPlaybackSpeed = source is null ? "x1" : $"x{_player.GetPlaybackSourceSpeed(source):0.0}";
    }

    private void BtnToggleFullScreen_Checked(object? sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (TopLevel.GetTopLevel(this) is not Window window)
                return;

            if (BtnToggleFullScreen.IsChecked)
            {
                _windowStateBeforeFullScreen = window.WindowState;
                window.WindowState = WindowState.FullScreen;
            }
            else if (window.WindowState == WindowState.FullScreen)
            {
                window.WindowState = _windowStateBeforeFullScreen;
            }
        }, DispatcherPriority.Background);

    private void BtnToggleTinyModeClick(object? sender, RoutedEventArgs e) =>
        Dispatcher.UIThread.Post(() =>
        {
            if (BtnToggleTinyMode.IsChecked)
                ShowCompactPlayerWindow();
            else
                s_compactPlayerWindow?.Close();
        }, DispatcherPriority.Background);

    private void ShowCompactPlayerWindow()
    {
        if (s_compactPlayerWindow is not null)
        {
            s_compactPlayerWindow.Activate();
            return;
        }

        var window = new Window
        {
            Title = "HyPlayer 小窗模式",
            Width = 600,
            Height = 350,
            MinWidth = 320,
            MinHeight = 160,
            CanResize = true,
            Topmost = true,
            WindowDecorations = WindowDecorations.BorderOnly,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Brushes.Black,
            Content = new CompactPlayerPage()
        };
        window.Closed += CompactPlayerWindow_Closed;
        s_compactPlayerWindow = window;

        if (TopLevel.GetTopLevel(this) is Window owner)
            window.Show(owner);
        else
            window.Show();
    }

    private static void CompactPlayerWindow_Closed(object? sender, EventArgs e)
    {
        if (sender is Window window)
            window.Closed -= CompactPlayerWindow_Closed;

        s_compactPlayerWindow = null;
        if (Ioc.Default.GetRequiredService<IUIStateService>().PageExpandedPlayer is ExpandedPlayer expandedPlayer)
            expandedPlayer.BtnToggleTinyMode.IsChecked = false;
    }

    public void OnSongChange(HyPlayItem? item)
    {
        _lastSong = item;
        ViewModel.SyncFromState();
        UpdatePlaybackSpeedText();
        if (item?.PlayItem is null)
        {
            _lyricList = [];
            LyricList.ItemsSource = _lyricList;
        }
    }

    public void RefreshAlbumCover(HyPlayItem? playItem)
    {
        if (playItem is not null && playItem != PlaybackState.NowPlayingItem)
            return;

        ViewModel.SyncFromState();
        ApplyStaticBackground();
    }

    private void ApplyStaticBackground()
    {
        var isLight = ActualThemeVariant == ThemeVariant.Light;
        BrushManagement.IsBright = isLight;
        var fallback = new SolidColorBrush(isLight ? Color.Parse("#FFF3F3F3") : Color.Parse("#FF171717"));
        PageContainer.Background = GetBrushResource("ExpandedPlayerMask", fallback);

        switch (Setting.expandedPlayerBackgroundType)
        {
            case BackgroundType.CoverBlur:
                BackgroundCover.IsVisible = true;
                BackgroundCover.Opacity = 0.34;
                AcrylicCover.Opacity = 0.72;
                break;
            case BackgroundType.CoverTheme:
                BackgroundCover.IsVisible = false;
                AcrylicCover.Opacity = 1;
                break;
            case BackgroundType.DesktopAcrylic:
                BackgroundCover.IsVisible = false;
                AcrylicCover.Opacity = 0.82;
                break;
            case BackgroundType.Animated:
            case BackgroundType.Isolation:
                BackgroundCover.IsVisible = true;
                BackgroundCover.Opacity = 0.2;
                AcrylicCover.Opacity = 0.8;
                break;
        }

        // PORT-TODO(Stage 3): restore palette sampling, Win2D Isolation/luminous
        // rendering, live blur, BPM animation and advanced cover gestures.
    }

    private IBrush GetBrushResource(object key, IBrush fallback) =>
        this.TryFindResource(key, out var resource) && resource is IBrush brush ? brush : fallback;

    public void RefreshUIColor()
    {
        // The basic lyric list binds directly to BrushManagement, so a resource
        // refresh is enough to update both focused and idle lyric colors.
        InvalidateVisual();
    }

    public void StartExpandAnimation() => Opacity = 1;

    public void StartCollapseAnimation()
    {
        Opacity = 0;
        if (_uiState.PageMain is MainPage mainPage)
            mainPage.ResetExpandedPlayerPosition();
    }

    public Task Show()
    {
        MainGrid.Margin = new Thickness(0, 0, 0, 80);
        MoreBtn.Opacity = 1;
        return Task.CompletedTask;
    }

    public void Collapse()
    {
        MainGrid.Margin = new Thickness(0);
        MoreBtn.Opacity = 0;
    }

    internal void OnPlaybarVisibilityChanged(bool isActivated)
    {
        if (!Setting.AutoHidePlaybar)
            return;

        if (isActivated)
            _ = Show();
        else
            Collapse();
    }

    internal void OnEnteringForeground()
    {
        OnSongChange(PlaybackState.NowPlayingItem);
        RefreshAlbumCover(PlaybackState.NowPlayingItem);
        LoadLyricsBox();
    }

    public static Color AdjustBrightness(Color color, float percentage)
    {
        var adjustment = (int)(255 * percentage);
        return Color.FromArgb(
            color.A,
            (byte)Math.Clamp(color.R + adjustment, 0, 255),
            (byte)Math.Clamp(color.G + adjustment, 0, 255),
            (byte)Math.Clamp(color.B + adjustment, 0, 255));
    }

    public static double Map(double value, double fromSource, double toSource, double fromTarget, double toTarget) =>
        (value - fromSource) / (toSource - fromSource) * (toTarget - fromTarget) + fromTarget;

    public static ALRCFile ConvertToALRC(List<SongLyric> lyric, double durationMs = 0)
    {
        var lines = new List<ALRCLine>();
        var alrc = new ALRCFile
        {
            Schema = "https://github.com/kengwang/ALRC/blob/main/schemas/v1.json",
            Lines = lines
        };
        var lastLine = new ALRCLine();
        foreach (var songLyric in lyric)
        {
            var line = new ALRCLine
            {
                Start = (long)songLyric.LyricLine.StartTime.TotalMilliseconds,
                RawText = songLyric.LyricLine.CurrentLyric,
                Transliteration = songLyric.Romaji?.Trim(),
                Translation = songLyric.Translation?.Trim()
            };
            lastLine.End = line.Start;
            lastLine = line;
            if (songLyric.LyricLine is KaraokeLyricsLine karaokeLine)
            {
                line.Words =
                [
                    .. karaokeLine.WordInfos.Select(word => new ALRCWord
                    {
                        Start = (long)word.StartTime.TotalMilliseconds,
                        End = (long)(word.StartTime + word.Duration).TotalMilliseconds,
                        Word = word.CurrentWords,
                        Transliteration = string.IsNullOrWhiteSpace(word.Transliteration)
                            ? null
                            : word.Transliteration
                    })
                ];
            }
            lines.Add(line);
        }

        if (lines.LastOrDefault() is { End: null or <= 0 } last)
            last.End = (long)durationMs;

        return alrc;
    }
}
