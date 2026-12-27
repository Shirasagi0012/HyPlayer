#nullable enable
using System;
using Avalonia;
using Avalonia.Media;
using HyPlayer.Domain.Lyrics;
using HyPlayer.Domain.Lyrics.LyricParser.Abstraction;
using HyPlayer.LyricRenderer.Skia;

namespace HyPlayer.UI.Playback.LyricControl;

public partial class LyricControl
{
    public static readonly StyledProperty<int> BlurAmountProperty =
        AvaloniaProperty.Register<LyricControl, int>(nameof(BlurAmount), 16);

    public static readonly StyledProperty<TimeSpan> CurrentTimeProperty =
        AvaloniaProperty.Register<LyricControl, TimeSpan>(nameof(CurrentTime), TimeSpan.Zero);

    public new static readonly StyledProperty<FontStyle> FontStyleProperty =
        AvaloniaProperty.Register<LyricControl, FontStyle>(nameof(FontStyle), FontStyle.Normal);

    public static readonly StyledProperty<CanvasHorizontalAlignment> HorizontalTextAlignmentProperty =
        AvaloniaProperty.Register<LyricControl, CanvasHorizontalAlignment>(nameof(HorizontalTextAlignment), CanvasHorizontalAlignment.Center);

    public static readonly StyledProperty<CanvasVerticalAlignment> VerticalTextAlignmentProperty =
        AvaloniaProperty.Register<LyricControl, CanvasVerticalAlignment>(nameof(VerticalTextAlignment), CanvasVerticalAlignment.Center);

    public static readonly StyledProperty<CanvasWordWrapping> WordWrappingProperty =
        AvaloniaProperty.Register<LyricControl, CanvasWordWrapping>(nameof(WordWrapping), CanvasWordWrapping.Wrap);

    public static readonly StyledProperty<string> TextFontFamilyProperty =
        AvaloniaProperty.Register<LyricControl, string>(nameof(TextFontFamily), "Microsoft YaHei UI");

    public static readonly StyledProperty<EaseFunctionBase> EaseFunctionProperty =
        AvaloniaProperty.Register<LyricControl, EaseFunctionBase>(nameof(EaseFunction),
            new CustomExponentialEase { EasingMode = EasingMode.EaseOut, Exponent = 3 });

    public new static readonly StyledProperty<FontWeight> FontWeightProperty =
        AvaloniaProperty.Register<LyricControl, FontWeight>(nameof(FontWeight), FontWeight.SemiBold);

    public new static readonly StyledProperty<int> FontSizeProperty =
        AvaloniaProperty.Register<LyricControl, int>(nameof(FontSize), 28);

    public static readonly StyledProperty<Color> LyricColorProperty =
        AvaloniaProperty.Register<LyricControl, Color>(nameof(LyricColor), Color.FromArgb(50, 200, 200, 200));

    public static readonly StyledProperty<Color> AccentLyricColorProperty =
        AvaloniaProperty.Register<LyricControl, Color>(nameof(AccentLyricColor), Colors.White);

    public static readonly StyledProperty<Color> ShadowColorProperty =
        AvaloniaProperty.Register<LyricControl, Color>(nameof(ShadowColor), Color.FromArgb(200, 0, 0, 0));

    public static readonly StyledProperty<SongLyric> LyricProperty =
        AvaloniaProperty.Register<LyricControl, SongLyric>(nameof(Lyric),
            new SongLyric { LyricLine = new LrcLyricsLine("无歌词", TimeSpan.Zero) });

    public int BlurAmount { get => GetValue(BlurAmountProperty); set => SetValue(BlurAmountProperty, value); }
    public TimeSpan CurrentTime { get => GetValue(CurrentTimeProperty); set => SetValue(CurrentTimeProperty, value); }
    public bool QuickRenderMode { get; set; }
    public new FontStyle FontStyle { get => GetValue(FontStyleProperty); set => SetValue(FontStyleProperty, value); }
    public CanvasHorizontalAlignment HorizontalTextAlignment { get => GetValue(HorizontalTextAlignmentProperty); set => SetValue(HorizontalTextAlignmentProperty, value); }
    public CanvasVerticalAlignment VerticalTextAlignment { get => GetValue(VerticalTextAlignmentProperty); set => SetValue(VerticalTextAlignmentProperty, value); }
    public CanvasWordWrapping WordWrapping { get => GetValue(WordWrappingProperty); set => SetValue(WordWrappingProperty, value); }
    public string TextFontFamily { get => GetValue(TextFontFamilyProperty); set => SetValue(TextFontFamilyProperty, value); }
    public EaseFunctionBase EaseFunction { get => GetValue(EaseFunctionProperty); set => SetValue(EaseFunctionProperty, value); }
    public new FontWeight FontWeight { get => GetValue(FontWeightProperty); set => SetValue(FontWeightProperty, value); }
    public new int FontSize { get => GetValue(FontSizeProperty); set => SetValue(FontSizeProperty, value); }
    public Color LyricColor { get => GetValue(LyricColorProperty); set => SetValue(LyricColorProperty, value); }
    public Color AccentLyricColor { get => GetValue(AccentLyricColorProperty); set => SetValue(AccentLyricColorProperty, value); }
    public Color ShadowColor { get => GetValue(ShadowColorProperty); set => SetValue(ShadowColorProperty, value); }
    public SongLyric Lyric { get => GetValue(LyricProperty); set => SetValue(LyricProperty, value); }
}
