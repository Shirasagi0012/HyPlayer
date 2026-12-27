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
    private const int SubStepsPerSpan = 4;
    private const int SampleColumnCount = (FFTProcessor.DisplayBandCount - 1) * SubStepsPerSpan + 1;
    private const int StripVertexCount = SampleColumnCount * 2;
    private static readonly Color _darkSpectrumColor = Color.FromArgb(32, 0, 0, 0);
    private static readonly Color _lightSpectrumColor = Color.FromArgb(32, 255, 255, 255);
    private readonly IPlayer _player;
    private readonly FFTProcessor _fft;
    private readonly ExpandedCanvasState _state;
    private readonly float[] _displayData = new float[FFTProcessor.DisplayBandCount];
    private readonly Vector2[] _points = new Vector2[FFTProcessor.DisplayBandCount];
    private readonly float[] _tangents = new float[FFTProcessor.DisplayBandCount];
    private readonly SKPoint[] _bodyVertices = new SKPoint[StripVertexCount];
    private readonly SKColor[] _bodyColors = new SKColor[StripVertexCount];
    private readonly SKPoint[] _aaVertices = new SKPoint[StripVertexCount];
    private readonly SKColor[] _aaColors = new SKColor[StripVertexCount];
    private readonly SKPaint _paint = new() { IsAntialias = false, Color = SKColors.White, BlendMode = SKBlendMode.SrcOver };
    private SKColor _cachedColor;
    private bool _colorsInitialized;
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

        for (var i = 0; i < _points.Length; i++)
            _tangents[i] = Tangent(_points, i);

        var skColor = new SKColor(color.R, color.G, color.B, color.A);
        if (!_colorsInitialized || _cachedColor != skColor)
        {
            _cachedColor = skColor;
            _colorsInitialized = true;
            var edgeTransparent = new SKColor(color.R, color.G, color.B, 0);
            for (var i = 0; i < StripVertexCount; i += 2)
            {
                _bodyColors[i] = skColor;
                _bodyColors[i + 1] = skColor;
                _aaColors[i] = edgeTransparent;
                _aaColors[i + 1] = skColor;
            }
        }

        // Direct triangle strip avoids Skia CPU concave-path triangulation of 63 cubic Beziers every frame.
        var bottom = (float)size.Height;
        var vIdx = 0;
        for (var i = 0; i < _points.Length - 1; i++)
        {
            var x0 = _points[i].X;
            var y0 = _points[i].Y;
            var x1 = _points[i + 1].X;
            var y1 = _points[i + 1].Y;
            var t0 = _tangents[i];
            var t1 = _tangents[i + 1];
            var dx = x1 - x0;

            for (var s = 0; s < SubStepsPerSpan; s++)
            {
                var t = s * (1f / SubStepsPerSpan);
                var t2 = t * t;
                var t3 = t2 * t;
                var px = x0 + dx * t;
                var py = (2f * t3 - 3f * t2 + 1f) * y0
                         + (t3 - 2f * t2 + t) * t0
                         + (-2f * t3 + 3f * t2) * y1
                         + (t3 - t2) * t1;

                _bodyVertices[vIdx] = new SKPoint(px, py);
                _bodyVertices[vIdx + 1] = new SKPoint(px, bottom);
                _aaVertices[vIdx] = new SKPoint(px, py - 1.5f);
                _aaVertices[vIdx + 1] = new SKPoint(px, py);
                vIdx += 2;
            }
        }

        var last = _points[^1];
        _bodyVertices[vIdx] = new SKPoint(last.X, last.Y);
        _bodyVertices[vIdx + 1] = new SKPoint(last.X, bottom);
        _aaVertices[vIdx] = new SKPoint(last.X, last.Y - 1.5f);
        _aaVertices[vIdx + 1] = new SKPoint(last.X, last.Y);

        var skCanvas = session.SkCanvas;
        skCanvas.DrawVertices(SKVertexMode.TriangleStrip, _bodyVertices, _bodyColors, _paint);
        skCanvas.DrawVertices(SKVertexMode.TriangleStrip, _aaVertices, _aaColors, _paint);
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
