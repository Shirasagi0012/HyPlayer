using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace HyPlayer.Platform.Imaging;

public static class ImageDecoder
{
    private const int SampleSize = 128;

    public static List<Vector4> GetPixelColor(Stream imageStream)
    {
        if (imageStream.CanSeek)
            imageStream.Position = 0;

        using var bitmap = Bitmap.DecodeToWidth(imageStream, SampleSize);
        return GetPixelColor(bitmap);
    }

    public static List<Vector4> GetPixelColor(Bitmap bitmap)
    {
        var pixelSize = bitmap.PixelSize;
        if (pixelSize.Width <= 0 || pixelSize.Height <= 0)
            return [];

        using var readableBitmap = new WriteableBitmap(
            pixelSize,
            new Avalonia.Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Unpremul);
        using var framebuffer = readableBitmap.Lock();
        bitmap.CopyPixels(framebuffer);

        var pixels = new byte[checked(framebuffer.RowBytes * pixelSize.Height)];
        Marshal.Copy(framebuffer.Address, pixels, 0, pixels.Length);

        var vectors = new List<Vector4>(pixelSize.Width * pixelSize.Height);
        for (var y = 0; y < pixelSize.Height; y++)
        {
            var rowOffset = y * framebuffer.RowBytes;
            for (var x = 0; x < pixelSize.Width; x++)
            {
                var offset = rowOffset + x * 4;
                var b = pixels[offset];
                var g = pixels[offset + 1];
                var r = pixels[offset + 2];
                var a = pixels[offset + 3];
                if (a == 0) continue;
                vectors.Add(new Vector4(a, r, g, b));
            }
        }

        return vectors;
    }
}
