#nullable enable
using System;
using Avalonia.Controls;
using Avalonia.Interactivity;
using CommunityToolkit.Mvvm.DependencyInjection;
using HyPlayer.Domain.Lyrics;
using HyPlayer.Features.Lyrics.Services;
using HyPlayer.LyricRenderer;
using HyPlayer.LyricRenderer.Skia;
using HyPlayer.Playback.Abstractions.Interfaces;
using HyPlayer.Playback.Abstractions.Models;

namespace HyPlayer.UI.Playback.LyricControl;

public sealed partial class LyricControl : UserControl
{
    private readonly LyricClock _lyricClock = new();
    private readonly ILyricService _lyricService = Ioc.Default.GetRequiredService<ILyricService>();
    private readonly IPlayer _audioPlayer = Ioc.Default.GetRequiredService<IPlayer>();

    public LyricRenderOption? LyricRenderOption { get; set; }

    public LyricControl()
    {
        InitializeComponent();
    }

    private void LyricControl_Unloaded(object? sender, RoutedEventArgs e)
    {
        CanvasControl.Paused = true;
    }

    private void CanvasControl_Draw(object? sender, SkiaCanvasDrawEventArgs args)
    {
        if (_lyricService.CurrentLyricIndex < 0 ||
            _lyricService.CurrentLyricIndex >= _lyricService.CurrentLyricInfo.Lyrics.Count ||
            !_audioPlayer.TryGetPrimaryClock(out var clock, out var position, out var speed) ||
            clock is null)
            return;

        LyricRenderOption ??= new LyricRenderOption
        {
            FontSize = FontSize,
            HorizontalAlignment = HorizontalTextAlignment,
            VerticalAlignment = VerticalTextAlignment,
            FontStyle = FontStyle,
            FontWeight = FontWeight,
            FontFamily = TextFontFamily,
            BlurAmount = BlurAmount,
            EaseFunction = EaseFunction,
            HighlightColor = AccentLyricColor,
            LyricIdleColor = LyricColor,
            ShadowColor = ShadowColor
        };

        LyricRenderComposer.RenderOnDrawingSession(
            args.DrawingSession,
            _lyricService.CurrentLyricInfo.Lyrics[_lyricService.CurrentLyricIndex],
            TimeSpan.FromMilliseconds(_lyricClock.Next(clock, position.TotalMilliseconds,
                _audioPlayer.GlobalPlaybackStatus == PlaybackStatus.Playing, speed)),
            LyricRenderOption.GetValueOrDefault(),
            CanvasControl.CanvasSize,
            QuickRenderMode);
    }
}
