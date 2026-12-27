#nullable enable
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Media;
using HyPlayer.Domain;
using Impressionist.Helpers;
using Impressionist.Quantizers;
using Impressionist.Selectors;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;
using SkiaSharp;

namespace HyPlayer.Platform.Imaging;

public static class ColorHelper
{
    private const int PattleImageSize = 224;
    private static readonly CelebiQuantizer Quantizer = new();
    private static readonly SemaphoreSlim PattleInferenceGate = new(1, 1);
    private static readonly object PattleSessionSync = new();
    private static InferenceSession? _pattleSession;
    private static bool _pattleLoadAttempted;

    public static Task<Color> ExtractThemeColorFromStream(
        Stream stream,
        ColorGeneratorType generatorType = ColorGeneratorType.Auto)
    {
        return Task.Run(async () =>
        {
            if (generatorType == ColorGeneratorType.PattleCNN)
            {
                try
                {
                    var palette = await ExtractPattlePaletteFromStreamAsync(stream).ConfigureAwait(false);
                    if (palette is { Count: > 0 })
                        return AveragePalette(palette);
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"PattleCNN theme extraction failed: {ex}");
                }

                if (stream.CanSeek) stream.Position = 0;
            }

            var colors = ImageDecoder.GetPixelColor(stream);
            if (colors.Count == 0) return Colors.Black;
            var color = Vector4.Zero;
            foreach (var item in colors) color += item;
            color /= colors.Count;
            return Color.FromArgb((byte)color.X, (byte)color.Y, (byte)color.Z, (byte)color.W);
        });
    }

    public static Task<List<Vector3>> ExtractPaletteFromStream(
        Stream stream,
        ColorGeneratorType generatorType = ColorGeneratorType.Auto,
        bool useLab = true)
    {
        return Task.Run(async () =>
        {
            if (generatorType == ColorGeneratorType.PattleCNN)
            {
                try
                {
                    var palette = await ExtractPattlePaletteFromStreamAsync(stream).ConfigureAwait(false);
                    if (palette is { Count: > 0 })
                        return palette;
                }
                catch (Exception ex)
                {
                    Debug.WriteLine($"PattleCNN palette extraction failed: {ex}");
                }

                if (stream.CanSeek) stream.Position = 0;
            }

            return ExtractClassicPaletteFromStream(stream, useLab);
        });
    }

    private static async Task<List<Vector3>?> ExtractPattlePaletteFromStreamAsync(Stream stream)
    {
        var session = GetPattleSession();
        if (session is null)
            return null;

        var input = PreparePattleInput(stream);
        if (input is null)
            return null;

        await PattleInferenceGate.WaitAsync().ConfigureAwait(false);
        try
        {
            var imageTensor = new DenseTensor<float>(input.Value.Image, [1, 3, PattleImageSize, PattleImageSize]);
            var anchorsTensor = new DenseTensor<float>(input.Value.Anchors, [1, 4, 3]);
            var inputs = new List<NamedOnnxValue>(2)
            {
                NamedOnnxValue.CreateFromTensor("image", imageTensor),
                NamedOnnxValue.CreateFromTensor("anchors", anchorsTensor)
            };

            using var results = session.Run(inputs);
            var output = results.FirstOrDefault(r => r.Name == "output")?.AsEnumerable<float>().ToArray();
            if (output is null || output.Length < 12)
                return null;

            var palette = new List<Vector3>(4);
            for (var i = 0; i < 4; i++)
            {
                palette.Add(new Vector3(
                    Math.Clamp(output[i * 3], 0f, 1f) * 255f,
                    Math.Clamp(output[i * 3 + 1], 0f, 1f) * 255f,
                    Math.Clamp(output[i * 3 + 2], 0f, 1f) * 255f));
            }
            return palette;
        }
        finally
        {
            PattleInferenceGate.Release();
        }
    }

    private static InferenceSession? GetPattleSession()
    {
        lock (PattleSessionSync)
        {
            if (_pattleLoadAttempted)
                return _pattleSession;

            _pattleLoadAttempted = true;
            try
            {
                var path = Path.Combine(AppContext.BaseDirectory, "Assets", "PattleCNN.onnx");
                if (!File.Exists(path))
                    return null;

                using var options = new SessionOptions
                {
                    IntraOpNumThreads = Math.Clamp(Environment.ProcessorCount / 4, 1, 2),
                    InterOpNumThreads = 1,
                    GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_ALL,
                    LogSeverityLevel = OrtLoggingLevel.ORT_LOGGING_LEVEL_ERROR
                };
                _pattleSession = new InferenceSession(path, options);
            }
            catch (Exception ex)
            {
                Debug.WriteLine($"Failed to load PattleCNN.onnx: {ex}");
                _pattleSession = null;
            }
            return _pattleSession;
        }
    }

    private static PattleInput? PreparePattleInput(Stream stream)
    {
        if (stream.CanSeek) stream.Position = 0;
        using var codecBitmap = SKBitmap.Decode(stream);
        if (codecBitmap is null)
            return null;

        var info = new SKImageInfo(PattleImageSize, PattleImageSize, SKColorType.Rgba8888, SKAlphaType.Opaque);
        using var resized = new SKBitmap(info);
        if (!codecBitmap.ScalePixels(resized, new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear)))
            return null;

        var pixelCount = PattleImageSize * PattleImageSize;
        var image = new float[pixelCount * 3];
        var points = new Vector3[pixelCount];
        var span = resized.GetPixelSpan();
        for (var i = 0; i < pixelCount; i++)
        {
            var offset = i * 4;
            var point = new Vector3(span[offset], span[offset + 1], span[offset + 2]) / 255f;
            points[i] = point;
            image[i] = point.X;
            image[pixelCount + i] = point.Y;
            image[pixelCount * 2 + i] = point.Z;
        }

        return new PattleInput(image, BuildAnchors(points));
    }

    private static float[] BuildAnchors(IReadOnlyList<Vector3> points)
    {
        var centers = new[]
        {
            points[0], points[points.Count / 3], points[points.Count * 2 / 3], points[points.Count - 1]
        };
        for (var iteration = 0; iteration < 8; iteration++)
        {
            var sums = new Vector3[4];
            var counts = new int[4];
            foreach (var point in points)
            {
                var nearest = 0;
                var distance = Vector3.DistanceSquared(point, centers[0]);
                for (var i = 1; i < centers.Length; i++)
                {
                    var candidateDistance = Vector3.DistanceSquared(point, centers[i]);
                    if (candidateDistance < distance)
                    {
                        nearest = i;
                        distance = candidateDistance;
                    }
                }

                sums[nearest] += point;
                counts[nearest]++;
            }

            for (var i = 0; i < centers.Length; i++)
                if (counts[i] > 0)
                    centers[i] = sums[i] / counts[i];
        }

        Array.Sort(centers, static (left, right) => Luminance(left).CompareTo(Luminance(right)));
        var result = new float[12];
        for (var i = 0; i < centers.Length; i++)
        {
            result[i * 3] = centers[i].X;
            result[i * 3 + 1] = centers[i].Y;
            result[i * 3 + 2] = centers[i].Z;
        }

        return result;
    }

    private static Color AveragePalette(IReadOnlyList<Vector3> palette)
    {
        var average = Vector3.Zero;
        foreach (var color in palette) average += color;
        average /= palette.Count;
        return Color.FromArgb(255, (byte)Math.Clamp(average.X, 0, 255),
            (byte)Math.Clamp(average.Y, 0, 255), (byte)Math.Clamp(average.Z, 0, 255));
    }

    private static float Luminance(Vector3 color) =>
        color.X * 0.2126f + color.Y * 0.7152f + color.Z * 0.0722f;

    private readonly record struct PattleInput(float[] Image, float[] Anchors);

    private static List<Vector3> ExtractClassicPaletteFromStream(Stream stream, bool useLab)
    {
        var colors = ImageDecoder.GetPixelColor(stream);
        var inputs = colors.Select(t => new ArgbColor(t)).ToList();
        if (inputs.Count == 0) return [Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero];

        var quantized = useLab
            ? Quantizer.Quantize(inputs, 32).Colors
            : new WsMeansQuantizer { UseLab = false }
                .Quantize(inputs, 32, new WuQuantizer().Quantize(inputs, 32).Colors.Keys.ToList()).Colors;
        var selector = new HctColorSelector();
        var scored = selector.SelectColors(quantized)
            .Select(t => new Vector3(t.Red, t.Green, t.Blue))
            .ToList();
        if (scored.Count == 0) return [Vector3.Zero, Vector3.Zero, Vector3.Zero, Vector3.Zero];

        var result = new List<Vector3>(4);
        for (var i = 0; i < 4; i++)
            result.Add(scored[i % scored.Count]);
        return result;
    }

    public static bool RGBVectorLStarIsDark(this Vector3 rgb)
    {
        var limitedColor = rgb / 255f;
        var y = 0.2126f * ChannelToLin(limitedColor.X) + 0.7152f * ChannelToLin(limitedColor.Y) +
                0.0722f * ChannelToLin(limitedColor.Z);
        var lStar = YToLStar(y);
        return lStar <= 50;
    }

    public static float ChannelToLin(float value)
    {
        if (value <= 0.04045f) return value / 12.92f;

        return (float)Math.Pow((value + 0.055) / 1.055, 2.4);
    }

    public static float YToLStar(float y)
    {
        if (y <= 216f / 24389f)
            return y * (24389f / 27f);

        return (float)Math.Pow(y, 1f / 3f) * 116f - 16f;
    }
}
