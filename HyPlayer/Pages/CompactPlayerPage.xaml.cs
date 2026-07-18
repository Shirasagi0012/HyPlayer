using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using CommunityToolkit.Mvvm.DependencyInjection;
using CommunityToolkit.Mvvm.Messaging;
using HyPlayer.Classes;
using HyPlayer.Classes.LyricParser.Abstraction;
using HyPlayer.Services.Abstractions;
using HyPlayer.Services.Playback;
using HyPlayer.Services.Playback.Messages;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;

namespace HyPlayer.Pages;

/// <summary>
/// Compact always-on-top playback surface hosted by an Avalonia desktop window.
/// </summary>
public sealed partial class CompactPlayerPage : UserControl
{
    public static readonly StyledProperty<double> NowProgressProperty =
        AvaloniaProperty.Register<CompactPlayerPage, double>(nameof(NowProgress));

    public static readonly StyledProperty<double> TotalProgressProperty =
        AvaloniaProperty.Register<CompactPlayerPage, double>(nameof(TotalProgress));

    public static readonly StyledProperty<IBrush> ControlHoverProperty =
        AvaloniaProperty.Register<CompactPlayerPage, IBrush>(
            nameof(ControlHover),
            Brushes.Transparent);

    public static readonly StyledProperty<string> LyricTextProperty =
        AvaloniaProperty.Register<CompactPlayerPage, string>(nameof(LyricText), "小窗模式");

    public static readonly StyledProperty<string> LyricTranslationProperty =
        AvaloniaProperty.Register<CompactPlayerPage, string>(
            nameof(LyricTranslation),
            "将鼠标移到窗口以查看更多功能");

    public static readonly StyledProperty<string> LyricSoundProperty =
        AvaloniaProperty.Register<CompactPlayerPage, string>(nameof(LyricSound), string.Empty);

    public static readonly StyledProperty<string> NowPlayingNameProperty =
        AvaloniaProperty.Register<CompactPlayerPage, string>(nameof(NowPlayingName), string.Empty);

    public static readonly StyledProperty<string> NowPlayingArtistsProperty =
        AvaloniaProperty.Register<CompactPlayerPage, string>(nameof(NowPlayingArtists), string.Empty);

    public static readonly StyledProperty<object?> CoverProperty =
        AvaloniaProperty.Register<CompactPlayerPage, object?>(nameof(Cover));

    public static readonly StyledProperty<bool> HasLyricTranslationProperty =
        AvaloniaProperty.Register<CompactPlayerPage, bool>(nameof(HasLyricTranslation));

    public static readonly StyledProperty<bool> HasLyricSoundProperty =
        AvaloniaProperty.Register<CompactPlayerPage, bool>(nameof(HasLyricSound));

    public static readonly StyledProperty<bool> IsLikeAvailableProperty =
        AvaloniaProperty.Register<CompactPlayerPage, bool>(nameof(IsLikeAvailable));

    public static readonly StyledProperty<bool> ShowAlbumImageProperty =
        AvaloniaProperty.Register<CompactPlayerPage, bool>(nameof(ShowAlbumImage));

    private readonly Setting _setting = Ioc.Default.GetRequiredService<Setting>();
    private readonly IAuthService _auth = Ioc.Default.GetRequiredService<IAuthService>();
    private readonly IPlaylistService _playlist = Ioc.Default.GetRequiredService<IPlaylistService>();
    private readonly IPlaybackControlService _control = Ioc.Default.GetRequiredService<IPlaybackControlService>();
    private readonly PlaybackStateService _state = Ioc.Default.GetRequiredService<PlaybackStateService>();
    private readonly AudioGraphPlayer _player = Ioc.Default.GetRequiredService<AudioGraphPlayer>();
    private readonly ILyricService _lyricService = Ioc.Default.GetRequiredService<ILyricService>();
    private readonly INotificationService _notification = Ioc.Default.GetRequiredService<INotificationService>();
    private readonly IBackgroundTaskRunner _taskRunner = Ioc.Default.GetRequiredService<IBackgroundTaskRunner>();
    private readonly IUIStateService _uiState = Ioc.Default.GetRequiredService<IUIStateService>();
    private readonly IBrush _persistentHoverBrush = new SolidColorBrush(Color.Parse("#55000000"));
    private readonly IBrush _pointerHoverBrush = new SolidColorBrush(Color.Parse("#33000000"));
    private Bitmap? _coverBitmap;
    private bool _isPointerOver;
    private bool _isCleanedUp;

    public bool _lyricIsKaraokeLyric;
    public SongLyric? Lrc;

    public double NowProgress
    {
        get => GetValue(NowProgressProperty);
        set => SetValue(NowProgressProperty, value);
    }

    public double TotalProgress
    {
        get => GetValue(TotalProgressProperty);
        set => SetValue(TotalProgressProperty, value);
    }

    public IBrush ControlHover
    {
        get => GetValue(ControlHoverProperty);
        set => SetValue(ControlHoverProperty, value);
    }

    public string LyricText
    {
        get => GetValue(LyricTextProperty);
        set => SetValue(LyricTextProperty, value);
    }

    public string LyricTranslation
    {
        get => GetValue(LyricTranslationProperty);
        set => SetValue(LyricTranslationProperty, value);
    }

    public string LyricSound
    {
        get => GetValue(LyricSoundProperty);
        set => SetValue(LyricSoundProperty, value);
    }

    public string NowPlayingName
    {
        get => GetValue(NowPlayingNameProperty);
        set => SetValue(NowPlayingNameProperty, value);
    }

    public string NowPlayingArtists
    {
        get => GetValue(NowPlayingArtistsProperty);
        set => SetValue(NowPlayingArtistsProperty, value);
    }

    public object? Cover
    {
        get => GetValue(CoverProperty);
        set => SetValue(CoverProperty, value);
    }

    public bool HasLyricTranslation
    {
        get => GetValue(HasLyricTranslationProperty);
        set => SetValue(HasLyricTranslationProperty, value);
    }

    public bool HasLyricSound
    {
        get => GetValue(HasLyricSoundProperty);
        set => SetValue(HasLyricSoundProperty, value);
    }

    public bool IsLikeAvailable
    {
        get => GetValue(IsLikeAvailableProperty);
        set => SetValue(IsLikeAvailableProperty, value);
    }

    public bool ShowAlbumImage
    {
        get => GetValue(ShowAlbumImageProperty);
        set => SetValue(ShowAlbumImageProperty, value);
    }

    public CompactPlayerPage()
    {
        DataContext = this;
        InitializeComponent();

        WeakReferenceMessenger.Default.Register<PositionTickMessage>(this,
            (recipient, message) => ((CompactPlayerPage)recipient).HyPlayList_OnPlayPositionChange(message.Position));
        WeakReferenceMessenger.Default.Register<TrackChangedMessage>(this,
            (recipient, message) => ((CompactPlayerPage)recipient).OnChangePlayItem(message.Item));
        WeakReferenceMessenger.Default.Register<LyricIndexChangedMessage>(this,
            (recipient, _) => ((CompactPlayerPage)recipient).OnLyricChanged());
        WeakReferenceMessenger.Default.Register<LyricLoadedMessage>(this,
            (recipient, _) => ((CompactPlayerPage)recipient).OnLyricChanged());
        WeakReferenceMessenger.Default.Register<CoverChangedMessage>(this,
            (recipient, message) => ((CompactPlayerPage)recipient).HyPlayList_OnSongCoverChanged(message.Item));
        WeakReferenceMessenger.Default.Register<SongLikeStatusChangedMessage>(this,
            (recipient, message) => ((CompactPlayerPage)recipient).HyPlayList_OnSongLikeStatusChange(message.IsLiked));

        _player.OnGlobalPlaybackStatusChanged += Player_OnGlobalPlaybackStatusChanged;
        _uiState.PageCompactPlayer = this;
    }

    private void CompactPlayerPage_Loaded(object? sender, RoutedEventArgs e)
    {
        _uiState.PageCompactPlayer = this;
        OnChangePlayItem(_state.NowPlayingItem);
        HyPlayList_OnSongCoverChanged(_state.NowPlayingItem);
        OnLyricChanged();
        Player_OnGlobalPlaybackStatusChanged(_player.GlobalPlaybackStatus);
        UpdateControlVisibility(false);
    }

    private void CompactPlayerPage_Unloaded(object? sender, RoutedEventArgs e)
    {
        if (_isCleanedUp)
            return;

        _isCleanedUp = true;
        WeakReferenceMessenger.Default.UnregisterAll(this);
        _uiState.ClearReferences(this);
        _player.OnGlobalPlaybackStatusChanged -= Player_OnGlobalPlaybackStatusChanged;
        _coverBitmap?.Dispose();
        _coverBitmap = null;
    }

    private void Player_OnGlobalPlaybackStatusChanged(PlaybackStatus status) =>
        RunOnUIThread(() =>
        {
            PlayStateIcon.Glyph = status == PlaybackStatus.Playing ? "\uF8AE" : "\uF5B0";
        });

    private async void HyPlayList_OnSongCoverChanged(HyPlayItem? playItem)
    {
        if (playItem is not null && playItem != _state.NowPlayingItem)
            return;

        try
        {
            if (_setting.noImage)
            {
                RunOnUIThread(() => Cover = null);
                return;
            }

            if (_state.CoverStream is not null)
            {
                using var randomAccessStream = _state.CoverStream.CloneStream();
                using var stream = randomAccessStream.AsStreamForRead();
                var bitmap = new Bitmap(stream);
                await _notification.InvokeOnUIThread(() =>
                {
                    if (_isCleanedUp)
                    {
                        bitmap.Dispose();
                        return;
                    }

                    var previous = _coverBitmap;
                    _coverBitmap = bitmap;
                    Cover = bitmap;
                    previous?.Dispose();
                });
                return;
            }

            var cover = playItem?.Album?.Cover;
            RunOnUIThread(() =>
            {
                _coverBitmap?.Dispose();
                _coverBitmap = null;
                Cover = Uri.TryCreate(cover, UriKind.RelativeOrAbsolute, out var uri)
                    ? uri
                    : new Uri("/Assets/icon.png", UriKind.Relative);
            });
        }
        catch (Exception ex)
        {
            _notification.ShowMessage("小窗封面加载失败", ex.Message);
        }
    }

    private void HyPlayList_OnPlayPositionChange(TimeSpan position) =>
        RunOnUIThread(() => NowProgress = position.TotalMilliseconds);

    internal void OnPlaybarVisibilityChanged(bool isActivated) =>
        RunOnUIThread(() => UpdateControlVisibility(isActivated));

    private void UpdateControlVisibility(bool isActivated)
    {
        _isPointerOver = isActivated;
        LikeButton.Opacity = isActivated ? 1 : 0;
        ExitButton.Opacity = isActivated ? 1 : 0;
        preBtn.Opacity = isActivated ? 1 : 0.6;
        BtnPlayStateChange.Opacity = isActivated ? 1 : 0.6;
        nextBtn.Opacity = isActivated ? 1 : 0.6;
        PlayProgress.Opacity = isActivated ? 1 : 0;
        ControlHover = _setting.CompactPlayerPageBlurStatus
            ? _persistentHoverBrush
            : isActivated ? _pointerHoverBrush : Brushes.Transparent;
    }

    private void HyPlayList_OnSongLikeStatusChange(bool isLiked) =>
        RunOnUIThread(() =>
        {
            IconLiked.Foreground = isLiked ? Brushes.Red : Brushes.White;
            IconLiked.Glyph = isLiked ? "\uE00B" : "\uE006";
        });

    private void OnLyricChanged()
    {
        var index = _lyricService.CurrentLyricIndex;
        var lyrics = _lyricService.CurrentLyricInfo.Lyrics;
        if (index < 0 || index >= lyrics.Count)
            return;

        var lyric = lyrics[index];
        Lrc = lyric;
        _lyricIsKaraokeLyric = lyric.LyricLine is KaraokeLyricsLine;
        RunOnUIThread(() =>
        {
            LyricText = lyric.LyricLine.CurrentLyric;
            LyricTranslation = _uiState.ShowLyricTrans ? lyric.Translation ?? string.Empty : string.Empty;
            LyricSound = _uiState.ShowLyricSound ? lyric.Romaji ?? string.Empty : string.Empty;
            HasLyricTranslation = !string.IsNullOrWhiteSpace(LyricTranslation);
            HasLyricSound = !string.IsNullOrWhiteSpace(LyricSound);
        });

        // PORT-TODO(Stage 3): restore per-word karaoke scanning and the Win2D
        // quick-render path with Avalonia/Skia custom drawing.
    }

    private void OnChangePlayItem(HyPlayItem? item)
    {
        RunOnUIThread(() =>
        {
            NowPlayingName = item?.Name ?? string.Empty;
            NowPlayingArtists = item?.ArtistString ?? string.Empty;
            TotalProgress = item?.LengthInMilliseconds ?? 0;
            IsLikeAvailable = item?.ItemType is not (HyPlayItemType.Local or HyPlayItemType.LocalProgressive);
            var isLiked = IsLikeAvailable && item?.Id is not null && _auth.LikedSongs.Contains(item.Id);
            IconLiked.Foreground = isLiked ? Brushes.Red : Brushes.White;
            IconLiked.Glyph = isLiked ? "\uE00B" : "\uE006";
        });
    }

    private async void MovePrevious(object? sender, RoutedEventArgs e) => await _playlist.MovePreviousAsync();

    private async void MoveNext(object? sender, RoutedEventArgs e) => await _playlist.MoveNextAsync(true);

    private void ChangePlayState(object? sender, RoutedEventArgs e) => _control.TogglePlayPause();

    private void OnRightTapped(object? sender, TappedEventArgs e)
    {
        _setting.CompactPlayerPageBlurStatus = !_setting.CompactPlayerPageBlurStatus;
        UpdateControlVisibility(_isPointerOver);
    }

    private void LikeButton_Click(object? sender, RoutedEventArgs e) => _auth.LikeSong();

    private void ExitButton_Click(object? sender, RoutedEventArgs e)
    {
        if (TopLevel.GetTopLevel(this) is Window window)
            window.Close();
    }

    private void CompactPlayerPage_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var point = e.GetCurrentPoint(this);
        if (!point.Properties.IsLeftButtonPressed || point.Position.Y > 32)
            return;

        if (TopLevel.GetTopLevel(this) is Window window)
        {
            window.BeginMoveDrag(e);
            e.Handled = true;
        }
    }

    private void Grid_PointerEntered(object? sender, PointerEventArgs e) => OnPlaybarVisibilityChanged(true);

    private void Grid_PointerExited(object? sender, PointerEventArgs e) => OnPlaybarVisibilityChanged(false);

    private void CompactPlayerPage_SizeChanged(object? sender, SizeChangedEventArgs e)
    {
        ShowAlbumImage = e.NewSize.Height >= 410;
        LyricViewBox.MaxHeight = e.NewSize.Height switch
        {
            >= 480 => 90,
            >= 200 => 80,
            _ => 64
        };
    }

    private void RunOnUIThread(Action action) =>
        _taskRunner.Forget(_notification.InvokeOnUIThread(action), "CompactPlayerPage UI update");
}
