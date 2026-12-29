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

/// <summary>Edits built-in 行切换特效 parameters with a local live preview.</summary>
public sealed partial class LyricEffectSettingsDialog : FAContentDialog
{
    protected override Type StyleKeyOverride => typeof(FAContentDialog);

    private readonly ILyricRenderSettingsService _settings = Ioc.Default.GetRequiredService<ILyricRenderSettingsService>();
    private readonly LyricSettingsPreview _preview = new();
    private LyricLineEffectSettings _draft;
    private TopLevel? _attachedTopLevel;
    private string? _lastHdrStatus;
    private bool _hasSaveError;

    public LyricEffectSettingsDialog()
    {
        _draft = _settings.Current.Line;
        InitializeComponent();
        BuildEditor();
        Preview();
    }

    private void BuildEditor()
    {
        EditorPanel.Children.Clear();
        LyricRenderSettingsEditor.Choice(EditorPanel, "行特效预设", _draft.Preset,
            new (string, LyricLinePreset)[] { ("HyPlayer 默认", LyricLinePreset.Default), ("清晰", LyricLinePreset.Clear), ("柔和景深", LyricLinePreset.SoftDepth), ("立体层叠", LyricLinePreset.Layered), ("无特效", LyricLinePreset.None) },
            value => { _draft = LyricLineEffectSettings.ForPreset(value); BuildEditor(); Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "辉光半径", _draft.GlowRadius, 0, 64, value => { _draft = _draft with { GlowRadius = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "辉光透明度", _draft.GlowOpacity, 0, 1, value => { _draft = _draft with { GlowOpacity = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "近处透明度", _draft.NearOpacity, 0, 1, value => { _draft = _draft with { NearOpacity = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "远处透明度", _draft.FarOpacity, 0, 1, value => { _draft = _draft with { FarOpacity = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "模糊上限", _draft.MaximumBlur, 0, 64, value => { _draft = _draft with { MaximumBlur = value }; Preview(); });
        LyricRenderSettingsEditor.Slider(EditorPanel, "远处缩放", _draft.DistantScale, 0.1, 1, value => { _draft = _draft with { DistantScale = value }; Preview(); });
        LyricRenderSettingsEditor.Toggle(EditorPanel, "悬停背景", _draft.HoverBackground, value => { _draft = _draft with { HoverBackground = value }; Preview(); });
        LyricRenderSettingsEditor.Toggle(EditorPanel, "行背景", _draft.Background, value => { _draft = _draft with { Background = value }; Preview(); });
        LyricRenderSettingsEditor.Toggle(EditorPanel, "进度下划线", _draft.ProgressUnderline, value => { _draft = _draft with { ProgressUnderline = value }; Preview(); });
    }

    private LyricRenderSettings Draft() => _settings.Current with { Line = _draft.Normalize() };
    private void Preview() => _preview.Settings(Draft());

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _attachedTopLevel = TopLevel.GetTopLevel(this);
        var hdr = _settings.Current.EffectiveHdr;
        var requestedPeak = hdr.Enabled && hdr.MaxHeadroom > 1.01f
            ? Math.Clamp(hdr.MaxHeadroom, 1.0f, 6.5f)
            : 0f;
        WindowHdrContentCoordinator.Update(_attachedTopLevel, this, requestedPeak);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        ReleaseHdrContentHint();
        base.OnDetachedFromVisualTree(e);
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
