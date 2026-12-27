#nullable enable
using System;
using Avalonia;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using HyPlayer.Domain;

namespace HyPlayer.Shell.ExpandedPlayer;

public sealed partial class ExpandedPlayer
{
    private readonly DispatcherTimer _boundlessHideTimer = new() { Interval = TimeSpan.FromSeconds(5) };
    private bool _boundlessExpanded;
    private bool _overSongInfo;
    private bool _overProgress;

    private bool HasBoundlessCover => _canvasState.BoundlessMode && _windowMode != ExpandedWindowMode.LyricOnly;

    private void InitializeBoundlessControls()
    {
        _boundlessHideTimer.Tick += OnBoundlessHideTick;
        EdgeProgress.DockToBottom();
        EdgeProgress.PointerMoved += EdgeProgress_PointerMoved;
        EdgeProgress.ValueDragging += ShowSeekPreview;
        EdgeProgress.ValueCommitted += value =>
        {
            ViewModel.SeekToFraction(value);
            if (!_overProgress) SeekPreview.IsVisible = false;
        };
    }

    private void ApplyControlVisibility()
    {
        var (compact, showEdge, showInline) = BoundlessLayout.Controls(
            HasBoundlessCover, _appleControlsActive, _boundlessExpanded, _isImmersive);
        ApplePlaybackControls.IsVisible = showInline;
        BoundlessSeek.IsVisible = showEdge;
        ExpandControlsHint.IsVisible = showEdge;
        if (!BoundlessSeek.IsVisible)
        {
            _overProgress = false;
            SeekPreview.IsVisible = false;
        }

        TextBlockSongTitle.FontSize = compact ? 28 : 46;
        TextBlockSongTitle.FontWeight = compact ? FontWeight.SemiBold : FontWeight.Bold;
        TextBlockSongTitle.Margin = new Thickness(0, 0, compact ? 36 : 0, 0);
        SingerTextBlock.FontSize = AlbumTextBlock.FontSize = compact ? 15 : 20;
        SongDetails.Opacity = compact ? 0.7 : 1;
        SongDetailsSeparator.IsVisible = compact &&
            !string.IsNullOrWhiteSpace(ViewModel.Artist) &&
            !string.IsNullOrWhiteSpace(ViewModel.Album);
        UpdateExpandHint();
    }

    private void ResetBoundlessControls()
    {
        _boundlessHideTimer.Stop();
        _boundlessExpanded = false;
        _overSongInfo = false;
    }

    private void SetBoundlessControlsExpanded(bool expanded)
    {
        if (!HasBoundlessCover || _isImmersive || _boundlessExpanded == expanded || EdgeProgress.IsDragging) return;
        _boundlessExpanded = expanded;
        ApplyControlVisibility();
        RestartBoundlessTimer();
        UpdateMoreButtonPlacement();
        UpdateCoverShade();
    }

    private void RestartBoundlessTimer()
    {
        _boundlessHideTimer.Stop();
        if (_boundlessExpanded && !_overSongInfo) _boundlessHideTimer.Start();
    }

    private void OnBoundlessHideTick(object? sender, EventArgs e)
    {
        if (_overSongInfo || ApplePlaybackControls.IsInteracting || MoreBtn.Flyout?.IsOpen == true)
            return;
        SetBoundlessControlsExpanded(false);
    }

    private void SongInfo_PointerEntered(object? sender, PointerEventArgs e)
    {
        if (!HasBoundlessCover || e.Pointer.Type != PointerType.Mouse) return;
        _overSongInfo = true;
        RestartBoundlessTimer();
        UpdateExpandHint();
    }

    private void SongInfo_PointerExited(object? sender, PointerEventArgs e)
    {
        if (e.Pointer.Type == PointerType.Mouse) _overSongInfo = false;
        RestartBoundlessTimer();
        UpdateExpandHint();
    }

    private void SongInfo_KeyDown(object? sender, KeyEventArgs e) => RestartBoundlessTimer();

    private void UpdateExpandHint() => ExpandControlsHint.Opacity = _overSongInfo ? 1 : 0;

    private void EdgeProgress_PointerEntered(object? sender, PointerEventArgs e)
    {
        _overProgress = true;
        EdgeProgress_PointerMoved(sender, e);
    }

    private void EdgeProgress_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (EdgeProgress.IsDragging || EdgeProgress.Bounds.Width <= 0) return;
        ShowSeekPreview(Math.Clamp(e.GetPosition(EdgeProgress).X / EdgeProgress.Bounds.Width, 0, 1));
    }

    private void EdgeProgress_PointerExited(object? sender, PointerEventArgs e)
    {
        _overProgress = false;
        if (!EdgeProgress.IsDragging) SeekPreview.IsVisible = false;
    }

    private void ShowSeekPreview(double fraction)
    {
        SeekPreviewTime.Text = ExpandedPlaybackControls.FormatTime((long)(fraction * ViewModel.DurationMilliseconds / 1000));
        SeekPreview.IsVisible = true;
        var width = EdgeProgress.Bounds.Width;
        var label = SeekPreview.Bounds.Width > 0 ? SeekPreview.Bounds.Width : 70;
        if (SeekPreview.RenderTransform is TranslateTransform tt)
            tt.X = Math.Clamp(fraction * width - label / 2, 0, Math.Max(0, width - label));
    }
}
