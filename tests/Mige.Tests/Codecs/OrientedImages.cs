using System.Text;
using Mige.Core;
using SkiaSharp;

namespace Mige.Tests.Codecs;

/// <summary>Small images with an EXIF orientation, made in memory.</summary>
internal static class OrientedImages
{
    /// <summary>The image with <paramref name="orientation"/> as its EXIF orientation. The pixels stay as they are.</summary>
    public static byte[] Create(string format, int width, int height, int orientation) => format switch
    {
        "jpg" => JpegWithExif(Encode(width, height, SKEncodedImageFormat.Jpeg), orientation),
        "webp" => WebPWithExif(Encode(width, height, SKEncodedImageFormat.Webp), width, height, orientation),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
    };

    /// <summary>Red top-left, green top-right, blue bottom-left and white bottom-right, each with a gradient.</summary>
    public static byte[] Encode(int width, int height, SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Opaque));
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                byte on = (byte)(255 - x - y), off = (byte)(x + y);
                bool right = x >= width / 2, bottom = y >= height / 2;
                bitmap.SetPixel(x, y, (right, bottom) switch
                {
                    (false, false) => new SKColor(on, off, off),
                    (true, false) => new SKColor(off, on, off),
                    (false, true) => new SKColor(off, off, on),
                    _ => new SKColor(on, on, on),
                });
            }
        }

        using SKData data = bitmap.Encode(format, 100);
        return data.ToArray();
    }

    /// <summary>The corners as letters: R, G, B or W, row by row.</summary>
    public static string Corners(DecodedImage image)
    {
        char At(int x, int y)
        {
            var p = image.Pixels.AsSpan((y * image.Width + x) * 3, 3);
            return (p[0] > 128, p[1] > 128, p[2] > 128) switch
            {
                (true, false, false) => 'R', (false, true, false) => 'G', (false, false, true) => 'B', (true, true, true) => 'W',
                _ => '?',
            };
        }

        int r = image.Width - 1, b = image.Height - 1;
        return $"{At(0, 0)}{At(r, 0)}/{At(0, b)}{At(r, b)}";
    }

    // A big-endian TIFF header and one directory with one entry, tag 0x0112 (Orientation), a SHORT.
    private static byte[] Tiff(int orientation) =>
        [.. "MM"u8, 0, 42, 0, 0, 0, 8, 0, 1, 0x01, 0x12, 0, 3, 0, 0, 0, 1, 0, (byte)orientation, 0, 0, 0, 0, 0, 0];

    // An APP1 segment right after the start marker.
    private static byte[] JpegWithExif(byte[] jpeg, int orientation)
    {
        byte[] body = [.. "Exif\0\0"u8, .. Tiff(orientation)];
        return [.. jpeg[..2], 0xFF, 0xE1, 0, (byte)(body.Length + 2), .. body, .. jpeg[2..]];
    }

    // The simple file's image chunk, in an extended file: VP8X (0x08: has EXIF), the image, EXIF.
    private static byte[] WebPWithExif(byte[] webp, int width, int height, int orientation)
    {
        Assert.StartsWith("VP8", Encoding.ASCII.GetString(webp, 12, 4));
        Assert.NotEqual((byte)'X', webp[15]);

        static byte[] Le(int value) => [(byte)value, (byte)(value >> 8), (byte)(value >> 16), (byte)(value >> 24)];
        byte[] tiff = Tiff(orientation);
        byte[] body =
        [
            .. "WEBPVP8X"u8, .. Le(10), 0x08, 0, 0, 0, .. Le(width - 1)[..3], .. Le(height - 1)[..3],
            .. webp[12..], .. "EXIF"u8, .. Le(tiff.Length), .. tiff,
        ];
        return [.. "RIFF"u8, .. Le(body.Length), .. body];
    }
}
