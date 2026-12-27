#nullable enable
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Avalonia.Threading;
using HyPlayer.Domain;
using HyPlayer.Domain.Settings;
using HyPlayer.Features.Playback.DynamicCover;
using HyPlayer.Platform.Runtime.Background;
using HyPlayer.PlayCore.Abstraction.Models.SingleItems;

namespace HyPlayer.Shell.ExpandedPlayer;

/// <summary>
/// Cross-platform dynamic cover player for Avalonia/Linux using ffmpeg to stream
/// looped BGRA video frames into a WriteableBitmap overlaid on the album cover.
/// </summary>
internal sealed class ExpandedPlayerDynamicCover : IDisposable
{
    private const int DecodeEdge = 512;
    private readonly Image _videoTarget;
    private readonly Border _videoClipHost;
    private readonly IDynamicCoverService _service;
    private readonly PlaybackSettings _settings;
    private readonly IBackgroundTaskRunner _taskRunner;
    private readonly Action _coverChanged;
    private CancellationTokenSource? _loadCts;
    private CancellationTokenSource? _decodeCts;
    private Process? _ffmpegProcess;
    private WriteableBitmap? _frameBitmap;
    private SingleSongBase? _song;
    private string? _songKey;
    private DynamicCoverVideo? _pendingVideo;
    private int _generation;
    private bool _disposed;

    public ExpandedPlayerDynamicCover(
        Border videoClipHost,
        Image videoTarget,
        IDynamicCoverService service,
        PlaybackSettings settings,
        IBackgroundTaskRunner taskRunner,
        Action coverChanged)
    {
        _videoClipHost = videoClipHost;
        _videoTarget = videoTarget;
        _service = service;
        _settings = settings;
        _taskRunner = taskRunner;
        _coverChanged = coverChanged;
        _settings.PropertyChanged += OnSettingsChanged;
    }

    public byte[]? Poster { get; private set; }

    public void Load(SingleSongBase? song, bool forceRefresh = false)
    {
        if (!Dispatcher.UIThread.CheckAccess())
        {
            Dispatcher.UIThread.Post(() => Load(song, forceRefresh));
            return;
        }

        if (_disposed) return;
        var key = song?.ItemId;
        if (!forceRefresh && key is not null && key == _songKey) return;
        _song = song;
        _songKey = key;
        Restart(forceRefresh);
    }

    public void OnCoverDisplayed(object cover, Bitmap bitmap)
    {
        if (_disposed || Poster is null || !ReferenceEquals(cover, Poster) || _pendingVideo is not { } video)
            return;
        _pendingVideo = null;
        StartVideo(video, bitmap.PixelSize.Width, bitmap.PixelSize.Height);
    }

    public void UpdateLayout(CornerRadius cornerRadius, Stretch stretch)
    {
        if (_disposed) return;
        _videoClipHost.CornerRadius = cornerRadius;
        _videoTarget.Stretch = stretch;
    }

    public void Dispose()
    {
        if (_disposed) return;
        Reset();
        _disposed = true;
        _settings.PropertyChanged -= OnSettingsChanged;
        _frameBitmap?.Dispose();
        _frameBitmap = null;
    }

    private void Restart(bool forceRefresh = false)
    {
        if (_disposed) return;
        var hadPoster = Reset();
        if (_settings.DynamicCoverEnabled && _song is { } song)
        {
            var cts = new CancellationTokenSource();
            _loadCts = cts;
            _taskRunner.Forget(LoadAsync(song, _settings.DynamicCoverSource, _generation, cts.Token, forceRefresh),
                "load dynamic cover");
        }

        if (hadPoster) _coverChanged();
    }

    private async Task LoadAsync(
        SingleSongBase song,
        DynamicCoverSource source,
        int generation,
        CancellationToken ct,
        bool forceRefresh)
    {
        try
        {
            var video = await _service.ResolveAsync(song, source, ct, forceRefresh).ConfigureAwait(false);
            if (video is null) return;
            var poster = await _service.CreatePosterAsync(video, ct).ConfigureAwait(false);
            if (poster is null || poster.Length == 0) return;
            Dispatcher.UIThread.Post(() => Apply(generation, poster, video));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Dynamic cover resolve failed: {ex.Message}");
        }
    }

    private void Apply(int generation, byte[] poster, DynamicCoverVideo video)
    {
        if (_disposed || generation != _generation) return;
        Poster = poster;
        _pendingVideo = video;
        _coverChanged();
    }

    private bool Reset()
    {
        Interlocked.Increment(ref _generation);
        try { _loadCts?.Cancel(); } catch { }
        _loadCts?.Dispose();
        _loadCts = null;
        StopVideo();
        _pendingVideo = null;
        var hadPoster = Poster is not null;
        Poster = null;
        return hadPoster;
    }

    private void StartVideo(DynamicCoverVideo video, int naturalW, int naturalH)
    {
        StopVideo();
        if (!File.Exists(video.FilePath)) return;

        var aspect = naturalW > 0 && naturalH > 0 ? (double)naturalW / naturalH : 1.0;
        var width = aspect >= 1.0 ? DecodeEdge : Math.Max(64, (int)Math.Round(DecodeEdge * aspect) & ~1);
        var height = aspect >= 1.0 ? Math.Max(64, (int)Math.Round(DecodeEdge / aspect) & ~1) : DecodeEdge;

        var cts = new CancellationTokenSource();
        _decodeCts = cts;
        var generation = _generation;

        _frameBitmap?.Dispose();
        _frameBitmap = new WriteableBitmap(
            new PixelSize(width, height),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Premul);
        _videoTarget.Source = _frameBitmap;
        _videoClipHost.IsVisible = false;

        _ = Task.Run(() => DecodeLoopAsync(video.FilePath, width, height, generation, cts.Token), cts.Token);
    }

    private async Task DecodeLoopAsync(string filePath, int width, int height, int generation, CancellationToken ct)
    {
        var frameSize = width * height * 4;
        var buffer = new byte[frameSize];
        var shown = false;

        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = "ffmpeg",
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            psi.ArgumentList.Add("-v");
            psi.ArgumentList.Add("error");
            psi.ArgumentList.Add("-re");
            psi.ArgumentList.Add("-stream_loop");
            psi.ArgumentList.Add("-1");
            psi.ArgumentList.Add("-i");
            psi.ArgumentList.Add(filePath);
            psi.ArgumentList.Add("-an");
            psi.ArgumentList.Add("-vf");
            psi.ArgumentList.Add($"scale={width}:{height}:flags=bilinear,fps=30");
            psi.ArgumentList.Add("-pix_fmt");
            psi.ArgumentList.Add("bgra");
            psi.ArgumentList.Add("-f");
            psi.ArgumentList.Add("rawvideo");
            psi.ArgumentList.Add("-");

            using var process = Process.Start(psi);
            if (process is null) return;
            _ffmpegProcess = process;

            using var reg = ct.Register(() =>
            {
                try { if (!process.HasExited) process.Kill(entireProcessTree: true); } catch { }
            });

            var stream = process.StandardOutput.BaseStream;
            while (!ct.IsCancellationRequested && generation == Volatile.Read(ref _generation))
            {
                var read = 0;
                while (read < frameSize)
                {
                    var n = await stream.ReadAsync(buffer.AsMemory(read, frameSize - read), ct).ConfigureAwait(false);
                    if (n <= 0) return;
                    read += n;
                }

                var isFirst = !shown;
                shown = true;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (_disposed || generation != _generation || _frameBitmap is null) return;
                    using (var fb = _frameBitmap.Lock())
                    {
                        Marshal.Copy(buffer, 0, fb.Address, frameSize);
                    }
                    if (isFirst)
                    {
                        _videoClipHost.IsVisible = true;
                        _videoClipHost.Opacity = 1;
                    }
                    _videoTarget.InvalidateVisual();
                });
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            Debug.WriteLine($"Dynamic cover ffmpeg loop ended: {ex.Message}");
        }
        finally
        {
            _ffmpegProcess = null;
        }
    }

    private void StopVideo()
    {
        try { _decodeCts?.Cancel(); } catch { }
        _decodeCts?.Dispose();
        _decodeCts = null;
        try { if (_ffmpegProcess is { HasExited: false } p) p.Kill(entireProcessTree: true); } catch { }
        _ffmpegProcess = null;
        _videoClipHost.IsVisible = false;
        _videoTarget.Source = null;
    }

    private void OnSettingsChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is not (nameof(PlaybackSettings.DynamicCoverEnabled)
            or nameof(PlaybackSettings.DynamicCoverSource)
            or nameof(PlaybackSettings.DynamicCoverLoopCrossfade)))
            return;
        Dispatcher.UIThread.Post(() => Restart());
    }
}
