#nullable enable
using System;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.DependencyInjection;
using FluentAvalonia.UI.Controls;
using HyPlayer.Features.Lyrics.Effects;
using HyPlayer.LyricRenderer.Abstraction;
using HyPlayer.LyricRenderer.Skia;

namespace HyPlayer.UI.Dialogs;

/// <summary>Edits built-in 高亮歌词特效 parameters with a local live preview.</summary>
public sealed partial class FocusedLyricEffectSettingsDialog : FAContentDialog
{
    protected override Type StyleKeyOverride => typeof(FAContentDialog);

    private readonly ILyricRenderSettingsService _settings = Ioc.Default.GetRequiredService<ILyricRenderSettingsService>();
    private readonly LyricSettingsPreview _preview = new();
    private FocusedTextSettings _draft;
    private LyricHdrSettings _hdrDraft;
    private TopLevel? _attachedTopLevel;
    private string? _lastHdrStatus;
    private bool _hasSaveError;

    public FocusedLyricEffectSettingsDialog()
    {
        _draft = _settings.Current.Focused;
        _hdrDraft = _settings.Current.EffectiveHdr;
        InitializeComponent();
        BuildEditor();
        Preview();
    }

    private void BuildEditor()
    {
        EditorPanel.Children.Clear();
        if (HdrPlatformBridge.IsSupported)
        {
            LyricRenderSettingsEditor.Toggle(EditorPanel, "HDR 歌词（实验）", _hdrDraft.Enabled, value => { _hdrDraft = _hdrDraft with { Enabled = value }; Preview(); });
            LyricRenderSettingsEditor.Slider(EditorPanel, "HDR 峰值上限 (x)", _hdrDraft.MaxHeadroom, 1.0, 6.5, value => { _hdrDraft = _hdrDraft with { MaxHeadroom = value }; Preview(); });
            LyricRenderSettingsEditor.Slider(EditorPanel, "未唱/翻译叠加抬升", _hdrDraft.IdleLift, 0.0, 1.5, value => { _hdrDraft = _hdrDraft with { IdleLift = value }; Preview(); });
            LyricRenderSettingsEditor.Slider(EditorPanel, "聚焦基底亮度 (x)", _hdrDraft.FocusBoost, 1.0, 4.0, value => { _hdrDraft = _hdrDraft with { FocusBoost = value }; Preview(); });
            LyricRenderSettingsEditor.Slider(EditorPanel, "Bloom 与高光倍率", _hdrDraft.GlowBoost, 0.0, 4.0, value => { _hdrDraft = _hdrDraft with { GlowBoost = value }; Preview(); });
        }
        LyricRenderSettingsEditor.Choice(EditorPanel, "高亮歌词预设", _draft.Preset,
            new (string, LyricHighlightPreset)[] { ("HyPlayer 默认", LyricHighlightPreset.Default), ("柔和抬升", LyricHighlightPreset.SoftLift) },
            value => { _draft = FocusedTextSettings.ForPreset(value); BuildEditor(); Preview(); });
        LyricRenderSettingsEditor.Choice(EditorPanel, "扫词方式", _draft.RevealMode,
            new (string, HighlightRevealMode)[] { ("连续羽化", HighlightRevealMode.RectangleClip), ("逐字推进", HighlightRevealMode.GlyphStep), ("整词渐亮", HighlightRevealMode.WholeWord) },
            value => { _draft = _draft with { RevealMode = value }; Preview(); });
        LyricRenderSettingsEditor.Choice(EditorPanel, "无逐字时间的高亮", _draft.UntimedHighlight,
            new (string, UntimedHighlightMode)[] { ("不高亮", UntimedHighlightMode.DoNotHighlight), ("整行高亮", UntimedHighlightMode.WholeLine), ("推断词时间", UntimedHighlightMode.InferWords) },
            value => { _draft = _draft with { UntimedHighlight = value }; Preview(); });
        LyricRenderSettingsEditor.Choice(EditorPanel, "音译高亮", _draft.Transliteration,
            new (string, TransliterationProgressMode)[] { ("跟随正文", TransliterationProgressMode.FollowMain), ("整行高亮", TransliterationProgressMode.WholeLine) },
            value => { _draft = _draft with { Transliteration = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "快字羽化宽度 (DIP)", _draft.FastFeatherDip, 0, 80, value => { _draft = _draft with { FastFeatherDip = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "慢字羽化宽度 (DIP)", _draft.SlowFeatherDip, 0, 160, value => { _draft = _draft with { SlowFeatherDip = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "扫描速度平滑 (ms)", _draft.RevealSmoothingMs, 0, 400, value => { _draft = _draft with { RevealSmoothingMs = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "唱词蓄能时间 (ms)", _draft.HighlightAttackMs, 20, 600, value => { _draft = _draft with { HighlightAttackMs = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "停顿释放时长 (ms)", _draft.HighlightReleaseMs, 20, 500, value => { _draft = _draft with { HighlightReleaseMs = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "连唱跨字前瞻 (ms)", _draft.FeatherSpillLeadMs, 0, 250, value => { _draft = _draft with { FeatherSpillLeadMs = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "当前唱本体提亮", _draft.ActiveHighlightBoost, 0, 1, value => { _draft = _draft with { ActiveHighlightBoost = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "当前唱微光晕", _draft.ActiveHighlightGlow, 0, 1, value => { _draft = _draft with { ActiveHighlightGlow = value }; Preview(); });
        LyricRenderSettingsEditor.Toggle(EditorPanel, "停顿隔断羽化", _draft.PauseFeatherCut, value => { _draft = _draft with { PauseFeatherCut = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "扫词时间偏移 (ms)", _draft.RevealTimeOffsetMs, -1000, 1000, value => { _draft = _draft with { RevealTimeOffsetMs = value }; Preview(); });
        LyricRenderSettingsEditor.Toggle(EditorPanel, "启用抬升", _draft.LiftEnabled, value => { _draft = _draft with { LiftEnabled = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "抬升高度 (DIP)", _draft.LiftHeight, 0, 32, value => { _draft = _draft with { LiftHeight = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "字形重叠", _draft.LiftOverlap, 0, 1, value => { _draft = _draft with { LiftOverlap = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "整词阈值 (ms)", _draft.WholeWordThresholdMs, 0, 10000, value => { _draft = _draft with { WholeWordThresholdMs = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "抬升时间偏移 (ms)", _draft.LiftTimeOffsetMs, -1000, 1000, value => { _draft = _draft with { LiftTimeOffsetMs = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "结束延长 (ms)", _draft.LiftFinishDurationMs, 0, 2000, value => { _draft = _draft with { LiftFinishDurationMs = value }; Preview(); });
        LyricRenderSettingsEditor.Choice(EditorPanel, "抬升单位", _draft.LiftUnit,
            new (string, GlyphLiftUnit)[] { ("自动", GlyphLiftUnit.Auto), ("逐字", GlyphLiftUnit.Glyph), ("整词", GlyphLiftUnit.Word) },
            value => { _draft = _draft with { LiftUnit = value }; Preview(); });
        LyricRenderSettingsEditor.Choice(EditorPanel, "抬升运动", _draft.LiftMotion,
            new (string, GlyphLiftMotion)[] { ("保持", GlyphLiftMotion.Hold), ("往返", GlyphLiftMotion.Pulse) },
            value => { _draft = _draft with { LiftMotion = value }; Preview(); });
        LyricRenderSettingsEditor.Choice(EditorPanel, "无逐字时间的抬升", _draft.UntimedLift,
            new (string, UntimedLiftMode)[] { ("不抬升", UntimedLiftMode.DoNotLift), ("整行抬升", UntimedLiftMode.WholeLine), ("推断词时间", UntimedLiftMode.InferWords) },
            value => { _draft = _draft with { UntimedLift = value }; Preview(); });
        LyricRenderSettingsEditor.Toggle(EditorPanel, "长音共鸣强调", _draft.LongNoteEmphasis, value => { _draft = _draft with { LongNoteEmphasis = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "长音光效起燃 (ms)", _draft.LongNoteLightThresholdMs, 200, 1200, value => { _draft = _draft with { LongNoteLightThresholdMs = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "长音形变阈值 (ms)", _draft.LongNoteMotionThresholdMs, 350, 1600, value => { _draft = _draft with { LongNoteMotionThresholdMs = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "长音共鸣强度", _draft.LongNoteIntensity, 0, 1.5, value => { _draft = _draft with { LongNoteIntensity = value }; Preview(); });
    }

    private LyricRenderSettings Draft() => _settings.Current with { Focused = _draft.Normalize(), Hdr = _hdrDraft.Normalize() };

    private void Preview()
    {
        _preview.Settings(Draft());
        UpdateHdrContentHint();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attachedTopLevel = TopLevel.GetTopLevel(this);
        UpdateHdrContentHint();
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ReleaseHdrContentHint();
        base.OnDetachedFromVisualTree(e);
    }

    private void UpdateHdrContentHint()
    {
        if (_attachedTopLevel is null)
            return;

        var hdr = _hdrDraft.Normalize();
        var requestedPeak = hdr.Enabled && hdr.MaxHeadroom > 1.01f
            ? Math.Clamp(hdr.MaxHeadroom, 1.0f, 6.5f)
            : 0f;
        WindowHdrContentCoordinator.Update(_attachedTopLevel, this, requestedPeak);
    }

    private void ReleaseHdrContentHint()
    {
        if (_attachedTopLevel is null)
            return;

        WindowHdrContentCoordinator.Release(_attachedTopLevel, this);
        _attachedTopLevel = null;
    }

    private void Preview_Draw(object? sender, SkiaCanvasDrawEventArgs args)
    {
        _preview.Draw(args);
        if (!HdrPlatformBridge.IsSupported && !args.DrawingSession.HdrSurface.IsExtendedRange)
            return;
        var status = _preview.DescribeHdrStatus(args.DrawingSession.HdrSurface);
        if (!string.Equals(status, _lastHdrStatus, StringComparison.Ordinal))
        {
            _lastHdrStatus = status;
            Dispatcher.UIThread.Post(() =>
            {
                if (!_hasSaveError)
                    StatusText.Text = status;
            });
        }
    }

    private void Preview_SizeChanged(object? sender, SizeChangedEventArgs args) => _preview.Size(args.NewSize);

    private void Preview_Unloaded(object? sender, RoutedEventArgs args)
    {
        ReleaseHdrContentHint();
        PreviewCanvas.Paused = true;
        _preview.Dispose();
    }

    private void Dialog_Save(FAContentDialog sender, FAContentDialogButtonClickEventArgs args)
    {
        try
        {
            _hasSaveError = false;
            _settings.Commit(Draft());
        }
        catch (Exception error)
        {
            _hasSaveError = true;
            args.Cancel = true;
            StatusText.Text = $"保存失败：{error.Message}";
        }
    }

    private void Dialog_Closed(FAContentDialog sender, FAContentDialogClosedEventArgs args)
    {
        ReleaseHdrContentHint();
        PreviewCanvas.Paused = true;
        _preview.Dispose();
    }
}
