using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using Avalonia.Media;
using HyPlayer.Domain;
using Impressionist.Helpers;
using Impressionist.Quantizers;
using Impressionist.Selectors;

namespace HyPlayer.Platform.Imaging;

public static class ColorHelper
{
    private static readonly CelebiQuantizer Quantizer = new();

    public static Task<Color> ExtractThemeColorFromStream(
        Stream stream,
        ColorGeneratorType generatorType = ColorGeneratorType.Auto)
    {
        return Task.Run(() =>
        {
            // PORT-TODO(M4): PattleCNN (DirectML ONNX) is deferred; fall back to pixel/Impressionist extraction.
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
        return Task.Run(() => ExtractClassicPaletteFromStream(stream, useLab));
    }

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
