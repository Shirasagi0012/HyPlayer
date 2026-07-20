using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;

namespace HyPlayer.Classes
{
    public static class ImageDecoder
    {
        public static Dictionary<Vector3, int> GetPixelColor(Bitmap bitmap)
        {
            var pixelSize = bitmap.PixelSize;
            using var readableBitmap = new WriteableBitmap(
                pixelSize,
                new Avalonia.Vector(96, 96),
                PixelFormat.Rgba8888,
                AlphaFormat.Unpremul);
            using var framebuffer = readableBitmap.Lock();
            bitmap.CopyPixels(framebuffer);

            var pixels = new byte[checked(framebuffer.RowBytes * pixelSize.Height)];
            Marshal.Copy(framebuffer.Address, pixels, 0, pixels.Length);
            var vector = new Dictionary<Vector3, int>();
            var pixelIndex = 0;
            for (var y = 0; y < pixelSize.Height; y++)
            {
                var rowOffset = y * framebuffer.RowBytes;
                for (var x = 0; x < pixelSize.Width; x++, pixelIndex++)
                {
                    if (pixelIndex % 10 != 0)
                        continue;

                    var offset = rowOffset + x * 4;
                    var r = pixels[offset];
                    var g = pixels[offset + 1];
                    var b = pixels[offset + 2];
                    var a = pixels[offset + 3];
                    if (a == 0)
                        continue;

                    var color = new Vector3(r, g, b);
                    if (vector.TryGetValue(color, out var value))
                        vector[color] = value + 1;
                    else
                        vector[color] = 1;
                }
            }

            return vector;
        }
    }
}
