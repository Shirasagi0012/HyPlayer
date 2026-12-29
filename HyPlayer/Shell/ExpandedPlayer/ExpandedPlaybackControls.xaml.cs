#nullable enable
using System;
using System.ComponentModel;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using HyPlayer.Features.Account.Services;
using HyPlayer.Features.Playback.Services;
using HyPlayer.Platform.SystemServices;
using HyPlayer.UI.Playback.PlayBar;

namespace HyPlayer.Shell.ExpandedPlayer;

public sealed partial class ExpandedPlaybackControls : UserControl
{
    private readonly IAuthService _auth = Ioc.Default.GetRequiredService<IAuthService>();
    private readonly PlaybackStateService _playbackState = Ioc.Default.GetRequiredService<PlaybackStateService>();
    private readonly PlaybackSurfaceStore _surfaceStore = Ioc.Default.GetRequiredService<PlaybackSurfaceStore>();
    private readonly IDesktopLyricService _desktopLyrics =
        Ioc.Default.GetService<IDesktopLyricService>() ?? new UnsupportedDesktopLyricService();
    private bool _isAttached;
    private long _lastElapsedSecond = -1;
    private long _lastRemainingSecond = -1;
    private ExpandedPlayerViewModel? _viewModel;

    public ExpandedPlaybackControls()
    {
        InitializeComponent();
        ProgressBar.ValueDragging += ProgressBar_ValueDragging;
        ProgressBar.ValueCommitted += ProgressBar_ValueCommitted;
        VolumeBar.ValueDragging += VolumeBar_ValueChanged;
        VolumeBar.ValueCommitted += VolumeBar_ValueChanged;
    }

    public ExpandedPlayerViewModel? ViewModel
    {
        get => _viewModel;
        set
        {
            if (ReferenceEquals(_viewModel, value)) return;
            Detach();
            _viewModel = value;
            DataContext = value;
            if (IsLoaded) Attach();
        }
    }

    internal bool IsInteracting => ProgressBar.IsDragging || VolumeBar.IsDragging || BtnMore.Flyout?.IsOpen == true;

    private void OnLoaded(object? sender, RoutedEventArgs e) => Attach();
    private void OnUnloaded(object? sender, RoutedEventArgs e) => Detach();

    private void Attach()
    {
        if (_isAttached || ViewModel is not { } viewModel) return;
        _isAttached = true;
        viewModel.PropertyChanged += ViewModel_PropertyChanged;
        _playbackState.PropertyChanged += PlaybackState_PropertyChanged;
        RefreshAll();
    }

    private void Detach()
    {
        if (!_isAttached || ViewModel is not { } viewModel) return;
        _isAttached = false;
        viewModel.PropertyChanged -= ViewModel_PropertyChanged;
        _playbackState.PropertyChanged -= PlaybackState_PropertyChanged;
    }

    private void PlaybackState_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(PlaybackStateService.IsTransitioning)) return;
        Dispatcher.UIThread.Post(() =>
        {
            if (_isAttached) RefreshQuality();
        });
    }

    private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(ExpandedPlayerViewModel.Position):
                RefreshProgress();
                break;
            case nameof(ExpandedPlayerViewModel.Duration):
                _lastRemainingSecond = -1;
                RefreshProgress();
                break;
            case nameof(ExpandedPlayerViewModel.IsPlaying):
                RefreshPlayState();
                break;
            case nameof(ExpandedPlayerViewModel.IsLoadingTrack):
                RefreshPlayState();
                RefreshQuality();
                break;
            case nameof(ExpandedPlayerViewModel.IsInFm):
                RefreshFmState();
                RefreshPlayMode();
                break;
            case nameof(ExpandedPlayerViewModel.ActiveStrategyId):
                RefreshPlayMode();
                break;
            case nameof(ExpandedPlayerViewModel.NowPlayingSnapshot):
                _lastElapsedSecond = -1;
                _lastRemainingSecond = -1;
                RefreshProgress();
                RefreshQuality();
                break;
            case nameof(ExpandedPlayerViewModel.QualityTag):
                RefreshQuality();
                break;
            case nameof(ExpandedPlayerViewModel.Volume):
                RefreshVolume();
                break;
            case nameof(ExpandedPlayerViewModel.DisplayedTheme):
            case nameof(ExpandedPlayerViewModel.PlaybackAccentBrush):
                ApplyAccentBrush();
                break;
        }
    }

    private void RefreshAll()
    {
        _lastElapsedSecond = -1;
        _lastRemainingSecond = -1;
        ApplyAccentBrush();
        RefreshProgress();
        RefreshPlayState();
        RefreshFmState();
        RefreshPlayMode();
        RefreshVolume();
        RefreshQuality();
    }

    private void ApplyAccentBrush()
    {
        if (ViewModel is not { } vm) return;
        var brush = vm.PlaybackAccentBrush;
        ProgressBar.BarBrush = brush;
        VolumeBar.BarBrush = brush;
        ElapsedText.Foreground = brush;
        RemainingText.Foreground = brush;
        QualityText.Foreground = brush;
        IconPlayMode.Foreground = brush;
        IconPrevious.Foreground = brush;
        IconPlayPause.Foreground = brush;
        IconNext.Foreground = brush;
        IconMore.Foreground = brush;
        IconVolLow.Foreground = brush;
        IconVolHigh.Foreground = brush;
    }

    private void RefreshPlayMode()
    {
        if (ViewModel is not { } viewModel) return;
        var (glyph, text) = viewModel.IsInFm
            ? ("\uE107", "我不喜欢")
            : viewModel.ActiveStrategyId switch
            {
                "shn" => ("\uE14B", "随机播放"),
                "sgl" => ("\uE1CC", "单曲循环"),
                _ => ("\uE14C", "顺序播放")
            };
        IconPlayMode.Glyph = glyph;
        ToolTip.SetTip(BtnPlayMode, text);
    }

    private void RefreshQuality()
    {
        var transitioning = _playbackState.IsTransitioning;
        var text = transitioning
            ? "过渡"
            : ViewModel is not { NowPlayingSnapshot: { } snapshot } viewModel
                ? string.Empty
                : PlayBarViewModel.GetQualityTagText(snapshot, viewModel.QualityTag,
                    viewModel.PlaybackSettings.AudioRate, viewModel.IsLoadingTrack);
        QualityText.Text = text;
        QualityText.Opacity = transitioning ? 1.0 : 0.6;
        ProgressBar.IsGlowing = transitioning;
    }

    private void RefreshPlayState()
    {
        if (ViewModel is not { } viewModel) return;
        var playing = PlayBarViewModel.ShowsPauseAction(viewModel.IsPlaying, viewModel.IsLoadingTrack);
        IconPlayPause.Glyph = playing ? "\uF8AE" : "\uF5B0";
        ToolTip.SetTip(BtnPlayPause, playing ? "暂停" : "播放");
    }

    private void RefreshFmState()
    {
        if (ViewModel is not { } viewModel) return;
        IconPrevious.Glyph = viewModel.IsInFm ? "\uE7E8" : "\uF8AC";
        ToolTip.SetTip(BtnPrevious, viewModel.IsInFm ? "退出私人 FM" : "上一首");
    }

    private void RefreshVolume()
    {
        if (ViewModel is not { } viewModel || VolumeBar.IsDragging) return;
        VolumeBar.Value = viewModel.Volume;
    }

    private void RefreshProgress()
    {
        if (ViewModel is not { } viewModel || ProgressBar.IsDragging) return;
        ProgressBar.Value = viewModel.Progress;
        UpdateTimeTexts(viewModel.Position.TotalMilliseconds, viewModel.DurationMilliseconds);
    }

    private void UpdateTimeTexts(double position, double duration)
    {
        position = Math.Max(0, position);
        var remaining = Math.Max(0, duration - position);
        var elapsedSecond = (long)(position / 1000);
        var remainingSecond = (long)Math.Ceiling(remaining / 1000);
        if (elapsedSecond != _lastElapsedSecond)
        {
            _lastElapsedSecond = elapsedSecond;
            ElapsedText.Text = FormatTime(elapsedSecond);
        }

        if (remainingSecond != _lastRemainingSecond)
        {
            _lastRemainingSecond = remainingSecond;
            RemainingText.Text = "-" + FormatTime(remainingSecond);
        }
    }

    internal static string FormatTime(long totalSeconds)
    {
        var time = TimeSpan.FromSeconds(totalSeconds);
        return time.Hours == 0
            ? $"{time.Minutes}:{time.Seconds:00}"
            : $"{(int)time.TotalHours}:{time.Minutes:00}:{time.Seconds:00}";
    }

    private void ProgressBar_ValueDragging(double value)
    {
        var duration = ViewModel?.DurationMilliseconds ?? 0;
        UpdateTimeTexts(value * duration, duration);
    }

    private void ProgressBar_ValueCommitted(double value) => ViewModel?.SeekToFraction(value);

    private void VolumeBar_ValueChanged(double value)
    {
        if (ViewModel is not { } viewModel) return;
        viewModel.Control.Volume = Math.Round(value * 100) / 100;
    }

    private void BtnPlayMode_Click(object? sender, RoutedEventArgs e) =>
        _surfaceStore.RequestCommand(PlaybackSurfaceCommand.ChangePlayMode);

    private void BtnPrevious_Click(object? sender, RoutedEventArgs e) =>
        _surfaceStore.RequestCommand(PlaybackSurfaceCommand.MovePrevious);

    private void BtnPlayPause_Click(object? sender, RoutedEventArgs e) =>
        _surfaceStore.RequestCommand(PlaybackSurfaceCommand.TogglePlayback);

    private void BtnNext_Click(object? sender, RoutedEventArgs e) =>
        _surfaceStore.RequestCommand(PlaybackSurfaceCommand.MoveNext);

    private void RootGrid_Tapped(object? sender, TappedEventArgs e) => e.Handled = true;
    private void RootGrid_DoubleTapped(object? sender, TappedEventArgs e) => e.Handled = true;

    private void MoreFlyout_Opening(object? sender, EventArgs e)
    {
        var songId = ViewModel?.NowPlayingProviderItem?.ActualId;
        var isNetease = ViewModel?.NowPlayingSnapshot is { IsLocal: false };
        var isLiked = !string.IsNullOrEmpty(songId) && _auth.LikedSongs.Contains(songId);
        ItemLike.Text = isLiked ? "取消喜欢" : "喜欢";
        ItemLike.IconSource = new FAFontIconSource
        {
            FontFamily = new Avalonia.Media.FontFamily("avares://FluentAvalonia/Fonts#Symbols"),
            Glyph = isLiked ? "\uEB52" : "\uEB51"
        };
        ItemLike.IsVisible = isNetease;
        ItemDesktopLyrics.IsVisible = _desktopLyrics.IsSupported;
        ItemSubscribe.IsVisible = isNetease;
        ItemDownload.IsVisible = isNetease;
        ItemShare.IsVisible = isNetease;
        ItemComment.IsVisible = isNetease && ViewModel?.UISettings.NotClearMode == true;
    }

    private void ItemLike_Click(object? sender, RoutedEventArgs e) => _surfaceStore.RequestCommand(PlaybackSurfaceCommand.ToggleLike);
    private void ItemPlaylist_Click(object? sender, RoutedEventArgs e) => _surfaceStore.RequestCommand(PlaybackSurfaceCommand.ShowQueue, BtnMore);
    private void ItemDesktopLyrics_Click(object? sender, RoutedEventArgs e) => _surfaceStore.RequestCommand(PlaybackSurfaceCommand.OpenDesktopLyrics);
    private void ItemListenTogether_Click(object? sender, RoutedEventArgs e) => _surfaceStore.RequestCommand(PlaybackSurfaceCommand.OpenListenTogether);
    private void ItemSubscribe_Click(object? sender, RoutedEventArgs e) => _surfaceStore.RequestCommand(PlaybackSurfaceCommand.AddToSongList);
    private void ItemDownload_Click(object? sender, RoutedEventArgs e) => _surfaceStore.RequestCommand(PlaybackSurfaceCommand.Download);
    private void ItemComment_Click(object? sender, RoutedEventArgs e) => _surfaceStore.RequestCommand(PlaybackSurfaceCommand.OpenComments);
    private void ItemShare_Click(object? sender, RoutedEventArgs e) => _surfaceStore.RequestCommand(PlaybackSurfaceCommand.Share);
}
