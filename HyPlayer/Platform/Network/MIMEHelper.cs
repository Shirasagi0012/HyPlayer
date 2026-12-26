using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;

namespace HyPlayer.Platform.Network;

public static class MIMEHelper
{
    public static Dictionary<string, string> NcmFileMimeTypes { get; } = new()
    {
        { "mp3", "audio/mpeg" },
        { "flac", "audio/x-flac" }
    };

    public const int PictureFileHeaderCapacity = 12;

    public static string GetNCMFileMimeType(string fileExtension)
    {
        if (NcmFileMimeTypes.TryGetValue(fileExtension, out var mimeType)) return mimeType;

        throw new ArgumentException($"Unsupported NCM audio extension: {fileExtension}", nameof(fileExtension));
    }

    public static async Task<string> GetPictureMimeTypeFromStreamAsync(Stream pictureStream)
    {
        var buffer = new byte[PictureFileHeaderCapacity];
        var read = await pictureStream.ReadAsync(buffer.AsMemory(0, PictureFileHeaderCapacity)).ConfigureAwait(false);
        return GetPictureMimeType(buffer.AsSpan(0, read));
    }

    public static string GetPictureMimeType(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 4 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4E && bytes[3] == 0x47)
            return "image/png";

        if (bytes.Length >= 3 && bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
            return "image/jpeg";

        if (bytes.Length >= 10 && bytes[6] == 0x4A && bytes[7] == 0x46 && bytes[8] == 0x49 && bytes[9] == 0x46)
            return "image/jpeg";

        if (bytes.Length >= 12 && bytes[0] == 0x52 && bytes[1] == 0x49 && bytes[2] == 0x46 && bytes[3] == 0x46 &&
            bytes[8] == 0x57 && bytes[9] == 0x45 && bytes[10] == 0x42 && bytes[11] == 0x50)
            return "image/webp";

        throw new ArgumentOutOfRangeException(nameof(bytes), "Unrecognized image header.");
    }
}
