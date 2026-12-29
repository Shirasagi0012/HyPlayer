#nullable enable
using System;
using System.Diagnostics;
using Avalonia.Input;
using Avalonia.Media;
using HyPlayer.LyricRenderer;
using HyPlayer.LyricRenderer.Skia;
using SkiaSharp;

namespace HyPlayer.Shell.ExpandedPlayer.ExpandedCanvas;

public sealed class DebugOverlayLayer : IExpandedCanvasLayer, IDisposable
{
    private const float OverlayWidth = 368;
    private const float SdrOverlayHeight = 410;
    private const float HdrOverlayHeight = 540;
    private const int ProbeWidth = 160;
    private const int ProbeHeight = 90;
    private const int ProbeReadbackDelayFrames = 2;
    private const int WindowSeconds = 10;
    private const double TextRefreshMilliseconds = 250;
    private const double ProbeRefreshMilliseconds = 500;
    private const double TrackChangeMilliseconds = 1500;
    private static readonly Color _overlayColor = Color.FromArgb(192, 0, 0, 0);
    private static readonly SKColorSpace s_srgbLinear = SKColorSpace.CreateSrgbLinear();
    private static readonly Lazy<SKRuntimeEffect?> MaxPoolEffect = new(() =>
    {
        const string sksl = """
            uniform shader src;
            uniform float2 origin;
            uniform float2 scale;
            uniform float2 maxCoord;
            half4 main(float2 coord) {
                float2 base = origin + floor(coord) * scale;
                float2 step = scale / 3.0;
                half4 best = half4(0.0);
                half bestPeak = half(-1e4);
                for (int y = 0; y < 3; y++) {
                    for (int x = 0; x < 3; x++) {
                        float2 p = min(base + float2(float(x) + 0.5, float(y) + 0.5) * step, maxCoord);
                        half4 s = src.eval(p);
                        half pk = max(s.r, max(s.g, s.b));
                        if (pk > bestPeak) {
                            bestPeak = pk;
                            best = s;
                        }
                    }
                }
                return best;
            }
            """;
        var effect = SKRuntimeEffect.CreateShader(sksl, out var err);
        if (effect is null)
            Debug.WriteLine($"[DebugOverlayLayer] MaxPool SKSL error: {err}");
        return effect;
    });

    private readonly ExpandedCanvasState _state;
    private readonly FrameStatisticsWindow _window = new(WindowSeconds);
    private readonly CanvasTextFormat _textFormat = new()
    {
        FontFamily = "DejaVu Sans Mono",
        FontSize = 13,
        WordWrapping = CanvasWordWrapping.NoWrap
    };

    private readonly SKSurface?[] _probeSurfaces = new SKSurface?[2];
    private GRContext? _probeGrContext;
    private SKColorSpace? _probeColorSpace;
    private bool _probeIsGpu;
    private int _probeWriteIndex;
    private int _pendingProbeSlot = -1;
    private int _pendingProbeDelay;
    private long _probeCaptureTimestamp;
    private readonly float[] _probeBuffer = new float[ProbeWidth * ProbeHeight * 4];
    private readonly float[] _originBuf = new float[2];
    private readonly float[] _scaleBuf = new float[2];
    private readonly float[] _maxCoordBuf = new float[2];
    private SKRuntimeEffectUniforms? _probeUniforms;
    private SKRuntimeEffectChildren? _probeChildren;
    private readonly SKPaint _probePaint = new();
    private bool _hasPeakMeasurement;
    private float _peakChannelLinear;
    private float _peakLuminanceLinear;
    private float _peakEncoded;
    private float _peakAlpha;

    private double _framesPerSecond;
    private long _lastDrawTimestamp;
    private long _textTimestamp;
    private long _allocatedBytes;
    private int _threadId;
    private double _typicalInterval;
    private LyricFrameActivity _previousActivity;
    private bool _idle;
    private string _text = string.Empty;
    private CanvasTextLayout? _textLayout;
    private long _processAllocatedBytes;
    private long _processAllocatedTimestamp;
    private double _processAllocationRate;

    public DebugOverlayLayer(ExpandedCanvasState state)
    {
        _state = state;
    }

    public string LayerName => "Debug overlay";
    public int Order => int.MaxValue;
    public bool NeedsFrames => false;

    public void CreateResources(ISkiaCanvasHost sender, CanvasDevice device)
    {
        ReleaseTextLayout();
        ReleaseProbeSurface();
    }

    public void Update(ISkiaCanvasHost sender, CanvasTimingInformation timing)
    {
    }

    public void Draw(ISkiaCanvasHost sender, CanvasDrawingSession session, CanvasTimingInformation timing)
    {
        if (!_state.ShowDebugOverlay)
        {
            _lastDrawTimestamp = 0;
            _framesPerSecond = 0;
            _typicalInterval = 0;
            _probeCaptureTimestamp = 0;
            _hasPeakMeasurement = false;
            ReleaseTextLayout();
            ReleaseProbeSurface();
            return;
        }

        var now = Stopwatch.GetTimestamp();
        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var threadId = Environment.CurrentManagedThreadId;
        var activity = _state.LyricBox?.LastFrameActivity ?? LyricFrameActivity.None;
        var idle = _state.IsCanvasIdle;
        if (_lastDrawTimestamp == 0 || threadId != _threadId)
        {
            _window.Reset(now);
        }
        else if (!idle && !_idle)
        {
            var interval = Stopwatch.GetElapsedTime(_lastDrawTimestamp, now).TotalMilliseconds;
            var expected = _state.FramePacer.FrameIntervalMilliseconds;
            var target = expected > 0 ? expected : _typicalInterval;
            var markers = FrameMarkerText.From(activity | _previousActivity, _state.IsTransitioning,
                Stopwatch.GetElapsedTime(_state.TrackChangeTimestamp, now).TotalMilliseconds < TrackChangeMilliseconds);
            _window.Add(now, interval, _state.LastFrameDrawMilliseconds, target > 0 && interval > target * 2,
                allocated - _allocatedBytes, markers);
            if (interval > 0)
            {
                var currentFramesPerSecond = 1000 / interval;
                _framesPerSecond = _framesPerSecond == 0
                    ? currentFramesPerSecond
                    : _framesPerSecond * 0.9 + currentFramesPerSecond * 0.1;
                _typicalInterval = _typicalInterval == 0
                    ? interval
                    : _typicalInterval + (Math.Min(interval, _typicalInterval * 2) - _typicalInterval) * 0.05;
            }
        }

        var idleChanged = idle != _idle;
        _idle = idle;
        _lastDrawTimestamp = now;
        _threadId = threadId;
        _previousActivity = activity;

        var hdrProbeEnabled = session.HdrSurface.IsExtendedRange;
        if (!hdrProbeEnabled)
        {
            if (_pendingProbeSlot >= 0 || _hasPeakMeasurement || _probeSurfaces[0] is not null || _probeSurfaces[1] is not null)
            {
                _hasPeakMeasurement = false;
                ReleaseProbeSurface();
            }
        }
        else
        {
            // Complete any deferred GPU probe readback once its frame has finished executing asynchronously.
            if (_pendingProbeSlot >= 0)
            {
                if (_pendingProbeDelay > 0 && !idle)
                {
                    _pendingProbeDelay--;
                }
                else
                {
                    var slot = _pendingProbeSlot;
                    _pendingProbeSlot = -1;
                    ReadBackProbeSlot(slot);
                }
            }

            // Schedule a new GPU peak luminance capture on a throttled cadence without stalling the current frame.
            if (_pendingProbeSlot < 0 &&
                (_probeCaptureTimestamp == 0 ||
                 idleChanged ||
                 Stopwatch.GetElapsedTime(_probeCaptureTimestamp, now).TotalMilliseconds >= ProbeRefreshMilliseconds))
            {
                _probeCaptureTimestamp = now;
                CaptureFramePeakLuminance(sender, session, immediateReadback: idle || session.GrContext is null);
            }
        }

        if (idleChanged || _text.Length == 0 || Stopwatch.GetElapsedTime(_textTimestamp, now).TotalMilliseconds >= TextRefreshMilliseconds)
        {
            _textTimestamp = now;
            _text = Describe(sender, timing);
            ReleaseTextLayout();
        }

        var showHdrHud = HdrPlatformBridge.IsSupported || _state.LastHdrSurface.IsExtendedRange;
        var overlayHeight = showHdrHud ? HdrOverlayHeight : SdrOverlayHeight;
        var overlayX = Math.Max(8, (float)_state.Viewport(sender.CanvasSize).Width - OverlayWidth - 8);
        session.FillRectangle(overlayX, 8, OverlayWidth, overlayHeight, _overlayColor);
        session.DrawRectangle(overlayX, 8, OverlayWidth, overlayHeight, Colors.White, 1);
        _textLayout ??= new CanvasTextLayout(session, _text, _textFormat, OverlayWidth - 12, overlayHeight - 8);
        var canvas = session.SkCanvas;
        var clipSave = canvas.Save();
        try
        {
            canvas.ClipRect(new SKRect(overlayX + 2, 10, overlayX + OverlayWidth - 2, 8 + overlayHeight - 2));
            session.DrawTextLayout(_textLayout, overlayX + 6, 12, Colors.White);
        }
        finally
        {
            canvas.RestoreToCount(clipSave);
        }
        _allocatedBytes = GC.GetAllocatedBytesForCurrentThread();
    }

    private void CaptureFramePeakLuminance(ISkiaCanvasHost sender, CanvasDrawingSession session, bool immediateReadback)
    {
        var surface = session.SkSurface;
        if (surface is null)
        {
            _hasPeakMeasurement = false;
            return;
        }

        try
        {
            var viewport = _state.Viewport(sender.CanvasSize);
            if (viewport.Width <= 0 || viewport.Height <= 0) return;

            using var snapshot = surface.Snapshot();
            if (snapshot is null || snapshot.Width <= 0 || snapshot.Height <= 0) return;

            var matrix = session.SkCanvas.TotalMatrix;
            var p0 = matrix.MapPoint(0, 0);
            var p1 = matrix.MapPoint((float)viewport.Width, (float)viewport.Height);
            var left = Math.Clamp(MathF.Floor(MathF.Min(p0.X, p1.X)), 0f, MathF.Max(0f, snapshot.Width - 1));
            var top = Math.Clamp(MathF.Floor(MathF.Min(p0.Y, p1.Y)), 0f, MathF.Max(0f, snapshot.Height - 1));
            var right = Math.Clamp(MathF.Ceiling(MathF.Max(p0.X, p1.X)), left + 1f, snapshot.Width);
            var bottom = Math.Clamp(MathF.Ceiling(MathF.Max(p0.Y, p1.Y)), top + 1f, snapshot.Height);
            var cropW = right - left;
            var cropH = bottom - top;
            if (cropW <= 0 || cropH <= 0) return;

            var probeCs = session.HdrSurface.SkColorSpace;
            var slot = _probeWriteIndex;
            var probe = EnsureProbeSurface(session.GrContext, probeCs, slot);
            if (probe is null) return;
            _probeWriteIndex ^= 1;

            var probeCanvas = probe.Canvas;
            probeCanvas.Clear(SKColors.Transparent);

            var effect = MaxPoolEffect.Value;
            if (effect is not null)
            {
                using var srcShader = snapshot.ToShader(
                    SKShaderTileMode.Clamp,
                    SKShaderTileMode.Clamp,
                    new SKSamplingOptions(SKFilterMode.Nearest));
                _originBuf[0] = left;
                _originBuf[1] = top;
                _scaleBuf[0] = cropW / ProbeWidth;
                _scaleBuf[1] = cropH / ProbeHeight;
                _maxCoordBuf[0] = right - 0.5f;
                _maxCoordBuf[1] = bottom - 0.5f;
                _probeUniforms ??= new SKRuntimeEffectUniforms(effect);
                _probeUniforms["origin"] = _originBuf;
                _probeUniforms["scale"] = _scaleBuf;
                _probeUniforms["maxCoord"] = _maxCoordBuf;
                _probeChildren ??= new SKRuntimeEffectChildren(effect);
                _probeChildren["src"] = srcShader;
                using var shader = effect.ToShader(_probeUniforms, _probeChildren);
                _probeChildren["src"] = null;
                _probePaint.Shader = shader;
                probeCanvas.DrawRect(0, 0, ProbeWidth, ProbeHeight, _probePaint);
                _probePaint.Shader = null;
            }
            else
            {
                probeCanvas.DrawImage(snapshot, new SKRect(left, top, right, bottom), new SKRect(0, 0, ProbeWidth, ProbeHeight));
            }

            if (immediateReadback)
            {
                probeCanvas.Flush();
                ReadBackProbeSlot(slot);
            }
            else
            {
                // Let the GPU execute this pass along with the normal frame flush and read back 2 frames later.
                _pendingProbeSlot = slot;
                _pendingProbeDelay = ProbeReadbackDelayFrames;
            }
        }
        catch
        {
            _hasPeakMeasurement = false;
            _pendingProbeSlot = -1;
        }
    }

    private unsafe void ReadBackProbeSlot(int slot)
    {
        var probe = (uint)slot < (uint)_probeSurfaces.Length ? _probeSurfaces[slot] : null;
        if (probe is null) return;

        try
        {
            var readCs = _probeColorSpace is not null ? s_srgbLinear : null;
            var readInfo = new SKImageInfo(ProbeWidth, ProbeHeight, SKColorType.RgbaF32, SKAlphaType.Premul, readCs);
            bool ok;
            fixed (float* ptr = _probeBuffer)
                ok = probe.ReadPixels(readInfo, (nint)ptr, readInfo.RowBytes, 0, 0);
            if (!ok) return;

            var maxChannel = 0f;
            var maxY = 0f;
            var maxAlpha = 0f;
            var buf = _probeBuffer;
            var needsEotf = readCs is null;
            for (var i = 0; i < buf.Length; i += 4)
            {
                var r = buf[i];
                var g = buf[i + 1];
                var b = buf[i + 2];
                var a = buf[i + 3];
                if (needsEotf)
                {
                    r = HdrLyricFrameState.ExtendedSrgbToLinear(r);
                    g = HdrLyricFrameState.ExtendedSrgbToLinear(g);
                    b = HdrLyricFrameState.ExtendedSrgbToLinear(b);
                }

                var ch = MathF.Max(r, MathF.Max(g, b));
                if (ch > maxChannel) maxChannel = ch;
                var y = 0.2126f * r + 0.7152f * g + 0.0722f * b;
                if (y > maxY) maxY = y;
                if (a > maxAlpha) maxAlpha = a;
            }

            _peakChannelLinear = maxChannel;
            _peakLuminanceLinear = maxY;
            _peakEncoded = HdrLyricFrameState.LinearToExtendedSrgb(maxChannel);
            _peakAlpha = maxAlpha;
            _hasPeakMeasurement = true;
        }
        catch
        {
            _hasPeakMeasurement = false;
        }
    }

    private SKSurface? EnsureProbeSurface(GRContext? grContext, SKColorSpace? colorSpace, int slot)
    {
        var wantGpu = grContext is not null;
        if (_probeIsGpu != wantGpu ||
            !ReferenceEquals(_probeGrContext, grContext) ||
            !ReferenceEquals(_probeColorSpace, colorSpace))
        {
            ReleaseProbeSurface();
            _probeIsGpu = wantGpu;
            _probeGrContext = grContext;
            _probeColorSpace = colorSpace;
        }

        if (_probeSurfaces[slot] is { } existing)
            return existing;

        var info = new SKImageInfo(ProbeWidth, ProbeHeight, SKColorType.RgbaF16, SKAlphaType.Premul, colorSpace);
        var created = grContext is not null
            ? SKSurface.Create(grContext, true, info) ?? SKSurface.Create(info)
            : SKSurface.Create(info);
        _probeSurfaces[slot] = created;
        return created;
    }

    private void ReleaseProbeSurface()
    {
        for (var i = 0; i < _probeSurfaces.Length; i++)
        {
            _probeSurfaces[i]?.Dispose();
            _probeSurfaces[i] = null;
        }
        _probeGrContext = null;
        _probeColorSpace = null;
        _probeIsGpu = false;
        _pendingProbeSlot = -1;
        _pendingProbeDelay = 0;
    }

    private string Describe(ISkiaCanvasHost sender, CanvasTimingInformation timing)
    {
        var pacer = _state.FramePacer;
        var timingMode = pacer.Mode switch
        {
            CanvasPacingMode.Capped => $"Capped 1/{pacer.Interval}",
            CanvasPacingMode.Variable => "Variable",
            _ => "Calibrating"
        };
        var refreshRate = pacer.RefreshPeriodMilliseconds > 0 ? 1000 / pacer.RefreshPeriodMilliseconds : 0;
        var runningState = _state.IsCanvasIdle ? "暂停" : timing.IsRunningSlowly ? "SLOW" : "OK";
        var window = _window.Summarize();
        var now = Stopwatch.GetTimestamp();
        var processAllocated = GC.GetTotalAllocatedBytes(false);
        if (_processAllocatedTimestamp != 0)
        {
            var seconds = Stopwatch.GetElapsedTime(_processAllocatedTimestamp, now).TotalSeconds;
            if (seconds > 0)
                _processAllocationRate = _processAllocationRate * 0.75 +
                                         (processAllocated - _processAllocatedBytes) / seconds * 0.25;
        }

        _processAllocatedBytes = processAllocated;
        _processAllocatedTimestamp = now;
        var last = GC.GetGCMemoryInfo(GCKind.Any);
        var lastPause = 0.0;
        foreach (var pause in last.PauseDurations) lastPause += pause.TotalMilliseconds;
        var lastKind = last.Concurrent ? "后台" : last.Compacted ? "阻塞压缩" : "阻塞";
        var largeObjects = last.GenerationInfo.Length > 3 ? last.GenerationInfo[3].SizeAfterBytes : 0;
        var memoryLoad = last.TotalAvailableMemoryBytes > 0
            ? 100.0 * last.MemoryLoadBytes / last.TotalAvailableMemoryBytes
            : 0;
        var highLoad = last.TotalAvailableMemoryBytes > 0
            ? 100.0 * last.HighMemoryLoadThresholdBytes / last.TotalAvailableMemoryBytes
            : 0;
        var hdrSurface = _state.LastHdrSurface;
        var hdrState = _state.LastHdrLyricState;
        var showHdrHud = HdrPlatformBridge.IsSupported || hdrSurface.IsExtendedRange;
        var hdrSection = string.Empty;
        if (showHdrHud)
        {
            var hdrFormat = hdrSurface.IsExtendedRange
                ? hdrSurface.EffectiveFormatLabel
                : $"{hdrSurface.EffectiveFormatLabel} (SDR)";
            var hdrHeadroom = hdrSurface.IsExtendedRange
                ? $"{hdrSurface.EffectiveCurrentHeadroom:F2}x / 最大 {hdrSurface.EffectiveMaximumHeadroom:F2}x ({hdrSurface.EffectiveToneMappingLabel})"
                : "1.00x (SDR)";
            var hdrLyricLine = hdrState.IsActive
                ? $"ON  上限 {hdrState.EffectiveHeadroom:F2}x (E={hdrState.MaxEncoded:F2})"
                : "OFF (SDR 路径)";
            var hdrBlendLine = hdrState.IsActive
                ? $"idle+{hdrState.IdleMaxLiftEncoded:F2}  focus α={hdrState.FocusBlendAlpha:F2}"
                : "-";
            var peakLine = _hasPeakMeasurement
                ? $"{_peakChannelLinear:F2}x (Y {_peakLuminanceLinear:F2}x / E {_peakEncoded:F2})"
                : "等待采样";
            string nitsLine;
            if (_hasPeakMeasurement && hdrSurface.ReferenceWhiteNits is > 0 and var whiteNits && double.IsFinite(whiteNits))
                nitsLine = $"~{_peakChannelLinear * whiteNits:F0} nit (白 {whiteNits:F0} / α {_peakAlpha:F2})";
            else if (_hasPeakMeasurement)
                nitsLine = $"相对白点 (无标称 nit / α {_peakAlpha:F2})";
            else
                nitsLine = "-";
            hdrSection =
                $"-- HDR 渲染状态 --\n" +
                $"表面格式         {hdrFormat}\n" +
                $"动态余量         {hdrHeadroom}\n" +
                $"歌词 HDR         {hdrLyricLine}\n" +
                $"混合参数         {hdrBlendLine}\n" +
                $"画面实测峰值     {peakLine}\n" +
                $"估算亮度(标称)   {nitsLine}\n";
        }
        return
            $"ExpandedPlayer / SkiaSharp\n" +
            $"FPS (Draw)       {_framesPerSecond,8:F1}\n" +
            $"帧绘制           {_state.LastFrameDrawMilliseconds,8:F2} ms\n" +
            $"更新间隔         {timing.ElapsedTime.TotalMilliseconds,8:F2} ms\n" +
            $"目标间隔         {pacer.FrameIntervalMilliseconds,8:F2} ms\n" +
            $"运行总时长       {timing.TotalTime.TotalSeconds,8:F1} s\n" +
            $"更新计数         {timing.UpdateCount,8}\n" +
            $"计时状态         {timingMode} / {runningState}\n" +
            $"显示刷新率       {refreshRate,8:F1} Hz\n" +
            $"画布 (DIP)       {sender.CanvasSize.Width:F0} x {sender.CanvasSize.Height:F0}\n" +
            $"DPI 缩放         {_state.RasterizationScale,8:F2}x\n" +
            hdrSection +
            $"-- 最近 {WindowSeconds} 秒 --\n" +
            $"最长帧间隔       {window.LongestInterval,8:F2} ms\n" +
            $"最长帧绘制       {window.LongestDraw,8:F2} ms\n" +
            $"超 2 倍间隔帧    {window.LongFrames,8} / {window.Frames}\n" +
            $"每帧分配         {window.AllocatedPerFrame,8:F0} B\n" +
            $"GC 0/1/2 代      {window.Generation0,4} / {window.Generation1} / {window.Generation2}\n" +
            $"GC 暂停          {window.PauseMilliseconds,8:F2} ms\n" +
            $"上次 GC          {last.Generation} 代 {lastKind} {lastPause:F1} ms\n" +
            $"托管堆 / 大对象  {last.HeapSizeBytes / 1048576.0,6:F0} / {largeObjects / 1048576.0:F0} MB\n" +
            $"进程分配速率     {_processAllocationRate / 1048576.0,8:F2} MB/s\n" +
            $"系统内存负载     {memoryLoad,5:F0} % (高 {highLoad:F0} %)\n" +
            $"最差帧           {window.WorstMarkers.Describe()}";
    }

    public bool TryHandlePointer(PointerEventArgs args) => false;

    private void ReleaseTextLayout()
    {
        _textLayout?.Dispose();
        _textLayout = null;
    }

    public void Dispose()
    {
        ReleaseTextLayout();
        ReleaseProbeSurface();
        _probeUniforms?.Dispose();
        _probeUniforms = null;
        _probeChildren?.Dispose();
        _probeChildren = null;
        _probePaint.Dispose();
        _textFormat.Dispose();
    }
}
