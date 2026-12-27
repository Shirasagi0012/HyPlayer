#nullable enable
using System;
using System.Numerics;
using Avalonia.Media;
using HyPlayer.LyricRenderer.Skia;
using HyPlayer.Platform.Playback;
using HyPlayer.UWP.Chopin.Abstractions.Interfaces;
using HyPlayer.UWP.Chopin.Abstractions.Models;
using SkiaSharp;

namespace HyPlayer.Shell.ExpandedPlayer.ExpandedCanvas;

public sealed class SpectrumLayer : IExpandedCanvasLayer
{
    private static readonly Color _darkSpectrumColor = Color.FromArgb(32, 0, 0, 0);
    private static readonly Color _lightSpectrumColor = Color.FromArgb(32, 255, 255, 255);
    private readonly IPlayer _player;
    private readonly FFTProcessor _fft;
    private readonly ExpandedCanvasState _state;
    private readonly float[] _displayData = new float[FFTProcessor.DisplayBandCount];
    private readonly Vector2[] _points = new Vector2[FFTProcessor.DisplayBandCount];
    private readonly SKPath _path = new();
    private readonly SKPaint _paint = new() { IsAntialias = true, Style = SKPaintStyle.Fill };
    private float _visibility;

    public SpectrumLayer(ExpandedCanvasState state, IPlayer player, FFTProcessor fft)
    {
        _state = state;
        _player = player;
        _fft = fft;
    }

    public string LayerName => "Spectrum";
    public int Order => 10;
    public bool NeedsFrames => _state.ShowSpectrum && (_player.GlobalPlaybackStatus == PlaybackStatus.Playing || _visibility > 0f);

    public void CreateResources(SkiaCanvasControl sender, CanvasDevice device)
    {
    }

    public void Update(SkiaCanvasControl sender, CanvasTimingInformation timing)
    {
    }

    public void Draw(SkiaCanvasControl sender, CanvasDrawingSession session, CanvasTimingInformation timing)
    {
        if (!_state.ShowSpectrum) return;

        var hasData = _fft.TryCopyDisplayData(_displayData);
        var target = hasData && _player.GlobalPlaybackStatus == PlaybackStatus.Playing ? 1f : 0f;
        var step = Math.Clamp((float)timing.ElapsedTime.TotalSeconds * 8f, 0f, 1f);
        _visibility += (target - _visibility) * step;
        if (_visibility < 0.004f)
        {
            _visibility = 0f;
            return;
        }

        var size = _state.Viewport(sender.CanvasSize);
        var width = (float)size.Width;
        var height = (float)size.Height / 2f;
        var remainHeight = (float)size.Height - height;
        var bandSpacing = width / (FFTProcessor.DisplayBandCount - 1);
        var scaleFactor = height / 80.0f;

        var color = _state.IsBrightTheme ? _darkSpectrumColor : _lightSpectrumColor;

        for (var i = 0; i < FFTProcessor.DisplayBandCount; i++)
        {
            var barHeight = Math.Clamp(_displayData[i] * scaleFactor, 0, height - 1) * _visibility;
            _points[i] = new Vector2(i * bandSpacing, remainHeight + height - barHeight);
        }

        _path.Rewind();
        var bottom = (float)size.Height;
        _path.MoveTo(_points[0].X, bottom);
        _path.LineTo(_points[0].X, _points[0].Y);
        for (var i = 0; i < _points.Length - 1; i++)
        {
            var start = _points[i];
            var end = _points[i + 1];
            var stepX = (end.X - start.X) / 3f;
            _path.CubicTo(
                start.X + stepX, start.Y + Tangent(_points, i) / 3f,
                end.X - stepX, end.Y - Tangent(_points, i + 1) / 3f,
                end.X, end.Y);
        }
        _path.LineTo(_points[^1].X, bottom);
        _path.Close();

        _paint.Color = new SKColor(color.R, color.G, color.B, color.A);
        session.SkCanvas.DrawPath(_path, _paint);
    }

    internal static CanvasGeometry CreateGeometry(ICanvasResourceCreator creator, ReadOnlySpan<Vector2> points,
        float bottom)
    {
        using var path = new CanvasPathBuilder(creator);
        path.BeginFigure(new Vector2(points[0].X, bottom));
        path.AddLine(points[0]);
        for (var i = 0; i < points.Length - 1; i++)
        {
            var start = points[i];
            var end = points[i + 1];
            var step = (end.X - start.X) / 3f;
            path.AddCubicBezier(new Vector2(start.X + step, start.Y + Tangent(points, i) / 3f),
                new Vector2(end.X - step, end.Y - Tangent(points, i + 1) / 3f), end);
        }

        path.AddLine(new Vector2(points[^1].X, bottom));
        path.EndFigure(CanvasFigureLoop.Closed);
        return CanvasGeometry.CreatePath(path);
    }

    private static float Tangent(ReadOnlySpan<Vector2> points, int index)
    {
        if (index == 0 || index == points.Length - 1) return 0;
        var before = points[index].Y - points[index - 1].Y;
        var after = points[index + 1].Y - points[index].Y;
        return before * after <= 0 ? 0 : 2f * before * after / (before + after);
    }
}
