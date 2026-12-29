#nullable enable
using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using HyPlayer.LyricRenderer;
using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.LyricLineRenderers;
using HyPlayer.LyricRenderer.RollingCalculators;
using HyPlayer.LyricRenderer.Skia;
using HyPlayer.LyricRenderer.Text;

namespace HyPlayer.UI.Dialogs;

/// <summary>Shared numeric controls and a local preview; editing does not change saved settings.</summary>
internal static class LyricRenderSettingsEditor
{
    public static void Slider(StackPanel panel, string label, double value, double minimum, double maximum, Action<float> changed)
    {
        var caption = new TextBlock { Text = $"{label}：{value:0.##}" };
        var slider = new Slider { Minimum = minimum, Maximum = maximum, Value = value };
        slider.ValueChanged += (_, args) =>
        {
            caption.Text = $"{label}：{args.NewValue:0.##}";
            changed((float)args.NewValue);
        };
        panel.Children.Add(caption);
        panel.Children.Add(slider);
    }

    public static void Toggle(StackPanel panel, string label, bool value, Action<bool> changed)
    {
        var toggle = new ToggleSwitch { Content = label, IsChecked = value };
        toggle.IsCheckedChanged += (_, _) => changed(toggle.IsChecked == true);
        panel.Children.Add(toggle);
    }

    public static void Choice<T>(StackPanel panel, string label, T value, (string Name, T Value)[] choices, Action<T> changed) where T : struct
    {
        panel.Children.Add(new TextBlock { Text = label });
        var combo = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (var item in choices)
        {
            var option = new ComboBoxItem { Content = item.Name, Tag = item.Value };
            combo.Items.Add(option);
            if (item.Value.Equals(value)) combo.SelectedItem = option;
        }
        combo.SelectionChanged += (_, _) =>
        {
            if (combo.SelectedItem is ComboBoxItem { Tag: T selected }) changed(selected);
        };
        panel.Children.Add(combo);
    }
}

internal sealed class LyricSettingsPreview : IDisposable
{
    private readonly LyricRenderView _view = new();
    private bool _closed;

    public LyricSettingsPreview()
    {
        _view.EnableRenderThreadUpdates();
        _view.Context.LineRollingEaseCalculator = new CircleEaseRollingCalculator();
        _view.Context.LyricPaddingTopRatio = 0.12f;
        _view.Context.LyricWidthRatio = 0.92f;
        _view.Context.LineSpacing = 8;
        _view.Context.IsPlaying = true;
        _view.ChangeRenderFontSize(25, 14, 14);
        _view.ChangeRenderColor(Colors.White, Color.FromArgb(255, 255, 213, 79), Colors.Black);
        _view.SetLyricLines(
        [
            new TextRenderingLyricLine { Text = "沿着光亮缓缓向前", Transliteration = "yan zhe guang liang huan huan xiang qian", StartTime = 0, EndTime = 3000, KeyFrames = [0, 3000] },
            new TextRenderingLyricLine
            {
                Text = "Keep moving into the light", Translation = "继续向光亮前行", StartTime = 3000, EndTime = 6000, KeyFrames = [3000, 6000],
                Tokens =
                [
                    new LyricTextToken("Keep ", 3000, 3300, null), new LyricTextToken("moving ", 3300, 3700, null),
                    new LyricTextToken("into ", 3700, 4000, null), new LyricTextToken("the ", 4000, 4200, null),
                    new LyricTextToken("light", 4200, 6000, null)
                ]
            },
            new TextRenderingLyricLine { Text = "这一行很长，用来观察换行后的羽化扫词和柔和抬升", StartTime = 6000, EndTime = 9000, KeyFrames = [6000, 9000] }
        ]);
    }

    public void Settings(LyricRenderSettings settings) => _view.SetRenderSettings(settings);

    public void Size(Size newSize)
    {
        if (newSize.Width > 0 && newSize.Height > 0)
            _view.Redesign((float)newSize.Width, (float)newSize.Height, 96);
    }

    public void Draw(SkiaCanvasDrawEventArgs args)
    {
        if (_closed) return;
        var time = (long)(args.Timing.TotalTime.TotalMilliseconds % 9000);
        if (time < _view.Context.CurrentLyricTime) _view.ReflowTime(0);
        _view.Context.CurrentLyricTime = time;
        _view.Draw(args.DrawingSession, args.Timing);
    }

    public string DescribeHdrStatus(in HdrSurfaceContext surface)
    {
        if (!HdrPlatformBridge.IsSupported && !surface.IsExtendedRange)
            return string.Empty;
        var state = _view.Context.HdrState;
        if (state.IsActive)
            return $"HDR 预览已启用 · {surface.EffectiveFormatLabel} · 有效峰值 {state.EffectiveHeadroom:F2}x（屏幕 {state.SurfaceHeadroom:F2}x）";
        if (!_view.Context.Settings.EffectiveHdr.Enabled)
            return "SDR 预览（已关闭 HDR 歌词）";
        if (!surface.IsExtendedRange)
            return $"SDR 预览（当前表面 {surface.EffectiveFormatLabel}）";
        return $"SDR 预览（当前屏幕余量 {surface.EffectiveCurrentHeadroom:F2}x）";
    }

    public void Dispose()
    {
        _closed = true;
        _view.ReleaseResources();
    }
}
