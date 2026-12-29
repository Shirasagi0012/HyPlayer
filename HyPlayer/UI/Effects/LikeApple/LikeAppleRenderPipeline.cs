#nullable enable
using System;
using System.Diagnostics;
using System.Numerics;
using HyPlayer.LyricRenderer.Skia;
using SkiaSharp;

namespace HyPlayer.UI.Effects.LikeApple;

/// <summary>
/// SkiaSharp GPU implementation of Apple Music's TSLBackdrop 4-stage pipeline:
/// 1) ArtworkFill + 3 rotating artwork instances (120s / 70s / 90s cycles, instance 2 parented to 0)
/// 2) Quarter-resolution separable Gaussian blur (sigma 42.5..80 with zero-border coverage normalization)
/// 3) Animated Catmull-Clark subdivided pinch mesh (SKCanvas.DrawVertices)
/// 4) SKSL treated material (1.4x sat -> clamp -> 0.70x sat -> BlackScrimAlpha -> half-LSB dither -> clamp [0.07, 0.97])
/// </summary>
internal sealed class LikeAppleRenderPipeline : IDisposable
{
    private const float TwoPi = 6.2831853071795864769f;
    private const float MeshWarpTimeScale = 5.0f;

    private const string TreatedMaterialSksl = """
        uniform shader sourceTex;
        uniform float blackScrimAlpha;
        uniform float outputDitherStrength;

        float3 applySaturation(float3 color, float saturation) {
            float3 redColumn = float3(
                0.2126 + 0.7873 * saturation,
                0.2126 - 0.2126 * saturation,
                0.2126 - 0.2126 * saturation);
            float3 greenColumn = float3(
                0.7152 - 0.7152 * saturation,
                0.7152 + 0.2848 * saturation,
                0.7152 - 0.7152 * saturation);
            float3 blueColumn = float3(
                0.0722 - 0.0722 * saturation,
                0.0722 - 0.0722 * saturation,
                0.0722 + 0.9278 * saturation);
            return redColumn * color.r + greenColumn * color.g + blueColumn * color.b;
        }

        float3 applyTreatedMaterial(float3 color) {
            color = applySaturation(color, 1.4);
            color = clamp(color, -0.752941, 1.25098);
            color = applySaturation(color, 0.70);
            return mix(color, float3(0.0), blackScrimAlpha);
        }

        half4 main(float2 coord) {
            float4 s = float4(sourceTex.eval(coord));
            float3 unpremul = s.rgb / max(s.a, 1.0 / 65535.0);
            float3 color = applyTreatedMaterial(unpremul);

            float dither = fract(52.9829189 * fract(dot(coord, float2(0.06711056, 0.00583715)))) - 0.5;
            color += dither * (outputDitherStrength / 255.0);

            return half4(half3(clamp(color, 0.07, 0.97)), 1.0);
        }
        """;

    private static readonly Lazy<SKRuntimeEffect?> TreatedEffect = new(() =>
    {
        var effect = SKRuntimeEffect.CreateShader(TreatedMaterialSksl, out var err);
        if (effect is null)
            Debug.WriteLine($"[LikeAppleRenderPipeline] SKSL compile error: {err}");
        return effect;
    });

    private LikeApplePinchVertex[] _meshVertices;
    private ushort[] _meshIndices;
    private SKPoint[] _vertexPositions = [];
    private SKPoint[] _vertexTexCoords = [];
    private readonly SKPaint _artworkPaint = new() { IsAntialias = true };
    private readonly SKPaint _blurPaint = new() { IsAntialias = true };
    private readonly SKPaint _compositePaint = new() { IsAntialias = false };
    private SKImageFilter? _cachedBlurFilter;
    private float _cachedSigmaX = -1f;
    private float _cachedSigmaY = -1f;
    private SKRuntimeEffectUniforms? _treatedUniforms;
    private SKRuntimeEffectChildren? _treatedChildren;

    public LikeAppleRenderPipeline(LikeApplePinchVertex[] meshVertices, ushort[] meshIndices)
    {
        _meshVertices = meshVertices;
        _meshIndices = meshIndices;
        EnsureVertexBuffers(meshVertices.Length);
    }

    public void UpdatePinchMesh(LikeApplePinchVertex[] meshVertices, ushort[] meshIndices)
    {
        _meshVertices = meshVertices;
        _meshIndices = meshIndices;
        EnsureVertexBuffers(meshVertices.Length);
    }

    private void EnsureVertexBuffers(int count)
    {
        if (_vertexPositions.Length != count)
        {
            _vertexPositions = new SKPoint[count];
            _vertexTexCoords = new SKPoint[count];
        }
    }

    public void RenderBackdrop(
        SKImage currentArtwork,
        SKImage? previousArtwork,
        in LikeAppleFrameConstants constants,
        SKSurface rotationSurface,
        SKSurface blurredSurface)
    {
        var w = rotationSurface.Canvas.DeviceClipBounds.Width;
        var h = rotationSurface.Canvas.DeviceClipBounds.Height;
        if (w <= 0 || h <= 0) return;

        // Pass 1: ArtworkFill + 3 rotating artwork instances onto rotationSurface
        var rotCanvas = rotationSurface.Canvas;
        rotCanvas.Clear(SKColors.Transparent);

        var mix = Math.Clamp(constants.TextureTransitionMix, 0f, 1f);
        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear);

        // Background fill (ArtworkFillVertex): covers viewport with (uv - 0.5) / ViewScale + 0.5
        DrawArtworkFill(rotCanvas, currentArtwork, previousArtwork, mix, constants.ViewScale, w, h, sampling);

        // Three rotating instances matching RotationVertex exactly
        var imageScale = constants.ImageScales.X;
        for (var instanceId = 0; instanceId < 3; instanceId++)
        {
            DrawRotatingInstance(
                rotCanvas,
                currentArtwork,
                previousArtwork,
                mix,
                instanceId,
                constants.Time,
                constants.RotationScale,
                constants.ViewScale,
                imageScale,
                w,
                h,
                sampling);
        }

        // All passes share a Skia context. Snapshots order the reads, so the host
        // can submit the complete frame without flushing each intermediate surface.
        using var rotSnapshot = rotationSurface.Snapshot();

        // Pass 2: Gaussian blur on GPU onto blurredSurface
        var blurCanvas = blurredSurface.Canvas;
        blurCanvas.Clear(SKColors.Transparent);
        var sigmaX = MathF.Max(0.1f, 42.5f * constants.BlurScale.X);
        var sigmaY = MathF.Max(0.1f, 42.5f * constants.BlurScale.Y);
        if (_cachedBlurFilter is null ||
            MathF.Abs(sigmaX - _cachedSigmaX) > 0.05f ||
            MathF.Abs(sigmaY - _cachedSigmaY) > 0.05f)
        {
            _cachedBlurFilter?.Dispose();
            _cachedBlurFilter = SKImageFilter.CreateBlur(sigmaX, sigmaY, SKShaderTileMode.Decal);
            _cachedSigmaX = sigmaX;
            _cachedSigmaY = sigmaY;
        }
        _blurPaint.ImageFilter = _cachedBlurFilter;
        blurCanvas.DrawImage(rotSnapshot, 0, 0, sampling, _blurPaint);
    }

    public void RenderComposite(
        SKSurface lyricsBlurSurface,
        SKSurface ordinaryBlurSurface,
        SKSurface outputSurface,
        int outputWidth,
        int outputHeight,
        in LikeAppleFrameConstants constants)
    {
        var canvas = outputSurface.Canvas;
        canvas.Clear(SKColors.Black);

        var lyricsMix = Math.Clamp(constants.LyricsModeMix, 0f, 1f);
        var needsOrdinary = lyricsMix < 0.9999f;
        var needsLyrics = lyricsMix > 0.0001f;

        if (needsOrdinary)
        {
            using var ordinaryImg = ordinaryBlurSurface.Snapshot();
            DrawOrdinaryPass(canvas, ordinaryImg, outputWidth, outputHeight, constants, 1f);
        }

        if (needsLyrics)
        {
            using var lyricsImg = lyricsBlurSurface.Snapshot();
            DrawPinchPass(canvas, lyricsImg, outputWidth, outputHeight, constants, needsOrdinary ? lyricsMix : 1f);
        }
    }

    private void DrawArtworkFill(
        SKCanvas canvas,
        SKImage current,
        SKImage? previous,
        float mix,
        Vector2 viewScale,
        int width,
        int height,
        SKSamplingOptions sampling)
    {
        // Inverse of (uv - 0.5) / viewScale + 0.5: draws artwork scaled by viewScale around center.
        var drawW = width * viewScale.X;
        var drawH = height * viewScale.Y;
        var dest = new SKRect(
            (width - drawW) * 0.5f,
            (height - drawH) * 0.5f,
            (width + drawW) * 0.5f,
            (height + drawH) * 0.5f);

        DrawBlendedArtwork(canvas, current, previous, mix, dest, sampling);
    }

    private void DrawRotatingInstance(
        SKCanvas canvas,
        SKImage current,
        SKImage? previous,
        float mix,
        int instanceId,
        float time,
        float rotationScale,
        Vector2 viewScale,
        float imageScale,
        int width,
        int height,
        SKSamplingOptions sampling)
    {
        var timeScale = instanceId switch { 1 => 70f, 2 => 90f, _ => 120f };
        var modelScale = instanceId == 0 ? 1.4f : 0.7f;
        var translation = instanceId switch
        {
            1 => new Vector2(-0.25f, 0.15f),
            2 => new Vector2(0.7f, 0.7f),
            _ => Vector2.Zero
        };

        var angle = time * rotationScale * TwoPi / timeScale;
        var parentAngle = instanceId == 2 ? time * rotationScale * TwoPi / 120f : 0f;

        // Compute the 4 NDC quad corners (-1,-1), (1,-1), (1,1), (-1,1) using RotationVertex math,
        // or directly build the exact 2D affine matrix from quad [-1,1] -> pixel coordinates!
        // In RotationVertex (Y up in NDC):
        // p = RotateCCW(p, angle) * modelScale + translation
        // p = p * viewScale
        // if (instanceId == 2) p = RotateCCW(p, parentAngle)
        // p = p * imageScale
        // screenX = (p.x * 0.5 + 0.5) * width
        // screenY = (0.5 - p.y * 0.5) * height
        Vector2 TransformCorner(float nx, float ny)
        {
            var p = RotateCCW(new Vector2(nx, ny), angle);
            p *= modelScale;
            p += translation;
            p *= viewScale;
            if (instanceId == 2) p = RotateCCW(p, parentAngle);
            p *= imageScale;
            return new Vector2((p.X * 0.5f + 0.5f) * width, (0.5f - p.Y * 0.5f) * height);
        }

        // Affine mapping from source rect [0..1, 0..1] (top-left = NDC (-1,1), top-right = (1,1), bottom-left = (-1,-1))
        var tl = TransformCorner(-1f, 1f);
        var tr = TransformCorner(1f, 1f);
        var bl = TransformCorner(-1f, -1f);

        var axisX = tr - tl;
        var axisY = bl - tl;
        var matrix = new SKMatrix(
            axisX.X, axisY.X, tl.X,
            axisX.Y, axisY.Y, tl.Y,
            0f, 0f, 1f);

        var save = canvas.Save();
        try
        {
            canvas.Concat(in matrix);
            DrawBlendedArtwork(canvas, current, previous, mix, new SKRect(0, 0, 1, 1), sampling);
        }
        finally
        {
            canvas.RestoreToCount(save);
        }
    }

    private static Vector2 RotateCCW(Vector2 v, float angle)
    {
        var (s, c) = MathF.SinCos(angle);
        return new Vector2(c * v.X - s * v.Y, s * v.X + c * v.Y);
    }

    private void DrawBlendedArtwork(
        SKCanvas canvas,
        SKImage current,
        SKImage? previous,
        float mix,
        SKRect dest,
        SKSamplingOptions sampling)
    {
        if (previous is not null && mix < 0.9999f)
        {
            _artworkPaint.Color = SKColors.White;
            canvas.DrawImage(previous, new SKRect(0, 0, previous.Width, previous.Height), dest, sampling, _artworkPaint);

            if (mix > 0.0001f)
            {
                _artworkPaint.Color = new SKColor(255, 255, 255, (byte)Math.Clamp(MathF.Round(mix * 255f), 0, 255));
                canvas.DrawImage(current, new SKRect(0, 0, current.Width, current.Height), dest, sampling, _artworkPaint);
            }
        }
        else
        {
            _artworkPaint.Color = SKColors.White;
            canvas.DrawImage(current, new SKRect(0, 0, current.Width, current.Height), dest, sampling, _artworkPaint);
        }
    }

    private void DrawOrdinaryPass(
        SKCanvas canvas,
        SKImage blurredImage,
        int outputWidth,
        int outputHeight,
        in LikeAppleFrameConstants constants,
        float opacity)
    {
        var effect = TreatedEffect.Value;
        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
        var scaleX = outputWidth / (float)Math.Max(1, blurredImage.Width);
        var scaleY = outputHeight / (float)Math.Max(1, blurredImage.Height);
        var imgMatrix = SKMatrix.CreateScale(scaleX, scaleY);

        if (effect is null)
        {
            _compositePaint.Shader = null;
            _compositePaint.Color = new SKColor(255, 255, 255, (byte)(opacity * 255f));
            canvas.DrawImage(blurredImage, new SKRect(0, 0, outputWidth, outputHeight), sampling, _compositePaint);
            return;
        }

        using var imgShader = blurredImage.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling, imgMatrix);
        var uniforms = _treatedUniforms ??= new SKRuntimeEffectUniforms(effect);
        uniforms["blackScrimAlpha"] = constants.BlackScrimAlpha;
        uniforms["outputDitherStrength"] = constants.OutputDitherStrength;
        var children = _treatedChildren ??= new SKRuntimeEffectChildren(effect);
        children["sourceTex"] = imgShader;
        using var shader = effect.ToShader(uniforms, children);
        _compositePaint.Shader = shader;
        _compositePaint.Color = new SKColor(255, 255, 255, (byte)Math.Clamp(MathF.Round(opacity * 255f), 0, 255));
        canvas.DrawRect(0, 0, outputWidth, outputHeight, _compositePaint);
        _compositePaint.Shader = null;
    }

    private void DrawPinchPass(
        SKCanvas canvas,
        SKImage blurredImage,
        int outputWidth,
        int outputHeight,
        in LikeAppleFrameConstants constants,
        float opacity)
    {
        // Exact PinchVertex time-warp formula
        var phase = MathF.Acos(Math.Clamp(MathF.Sin(constants.Time * MathF.PI / MeshWarpTimeScale), -1f, 1f)) / MathF.PI;
        var mixValue = phase * phase * (3f - 2f * phase);

        var texW = (float)Math.Max(1, blurredImage.Width);
        var texH = (float)Math.Max(1, blurredImage.Height);
        var pt = constants.PinchTextureTransform;
        var vertices = _meshVertices;

        for (var i = 0; i < vertices.Length; i++)
        {
            var v = vertices[i];
            var warped = Vector2.Lerp(v.From, v.To, mixValue);
            _vertexPositions[i] = new SKPoint(
                (warped.X * 0.5f + 0.5f) * outputWidth,
                (0.5f - warped.Y * 0.5f) * outputHeight);
            var u = v.TextureCoordinate.X * pt.X + pt.Z;
            var tv = v.TextureCoordinate.Y * pt.Y + pt.W;
            _vertexTexCoords[i] = new SKPoint(u * texW, tv * texH);
        }

        var sampling = new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.None);
        using var imgShader = blurredImage.ToShader(SKShaderTileMode.Clamp, SKShaderTileMode.Clamp, sampling);

        var effect = TreatedEffect.Value;
        SKShader? finalShader = null;
        try
        {
            if (effect is not null)
            {
                var uniforms = _treatedUniforms ??= new SKRuntimeEffectUniforms(effect);
                uniforms["blackScrimAlpha"] = constants.BlackScrimAlpha;
                uniforms["outputDitherStrength"] = constants.OutputDitherStrength;
                var children = _treatedChildren ??= new SKRuntimeEffectChildren(effect);
                children["sourceTex"] = imgShader;
                finalShader = effect.ToShader(uniforms, children);
            }

            _compositePaint.Shader = finalShader ?? imgShader;
            _compositePaint.Color = new SKColor(255, 255, 255, (byte)Math.Clamp(MathF.Round(opacity * 255f), 0, 255));
            using var skVertices = SKVertices.CreateCopy(
                SKVertexMode.Triangles,
                _vertexPositions,
                _vertexTexCoords,
                null,
                _meshIndices);
            canvas.DrawVertices(skVertices, SKBlendMode.Dst, _compositePaint);
        }
        finally
        {
            _compositePaint.Shader = null;
            finalShader?.Dispose();
        }
    }

    public void Dispose()
    {
        _cachedBlurFilter?.Dispose();
        _cachedBlurFilter = null;
        _artworkPaint.Dispose();
        _blurPaint.Dispose();
        _compositePaint.Dispose();
    }
}
