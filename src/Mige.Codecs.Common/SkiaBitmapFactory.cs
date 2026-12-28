using Mige.Core;
using SkiaSharp;

namespace Mige.Codecs.Common;

/// <summary>
/// Shared helper for turning the samples of a
/// <see cref="Mige.Core.DecodedImage"/> into an <see cref="SKBitmap"/>, used
/// by every SkiaSharp-based encoder in this project.
/// </summary>
internal static class SkiaBitmapFactory
{
    /// <summary>Encodes <paramref name="bitmap"/> for <paramref name="encoder"/>.</summary>
    /// <exception cref="MigeConversionException">
    /// Skia refused the image, for one a side too long for the format. It would otherwise leave an empty file.
    /// </exception>
    public static byte[] Encode(SKBitmap bitmap, SKEncodedImageFormat format, int quality, IImageEncoder encoder)
    {
        using var ms = new MemoryStream();
        return bitmap.Encode(ms, format, quality) ? ms.ToArray() : throw Refused(bitmap, encoder);
    }

    /// <summary>The error for an image Skia would not encode.</summary>
    public static MigeConversionException Refused(SKBitmap bitmap, IImageEncoder encoder) =>
        new($"The {encoder.Name} encoder refused a {bitmap.Width}x{bitmap.Height} image.");

    /// <summary>
    /// Creates an opaque <see cref="SKBitmap"/> from an interleaved RGB24
    /// buffer (no alpha channel).
    /// </summary>
    public static SKBitmap CreateFromRgb24(byte[] rgbBytes, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Rgb888x, SKAlphaType.Opaque);
        var bmp = new SKBitmap(info);

        // SKColorType.Rgb888x is 4 bytes/pixel (RGBX); expand the 3-byte
        // RGB24 source into that layout.
        unsafe
        {
            byte* dst = (byte*)bmp.GetPixels().ToPointer();
            int stride = bmp.RowBytes;
            Parallel.For(0, height, y => PixelPacking.RgbToRgbx(
                rgbBytes.AsSpan(y * width * 3, width * 3), new Span<byte>(dst + (long)y * stride, width * 4)));
        }

        return bmp;
    }

    /// <summary>
    /// Creates an opaque 16-bit <see cref="SKBitmap"/> from interleaved
    /// 16-bit R, G, B samples (no alpha channel).
    /// </summary>
    public static SKBitmap CreateFromRgb48(ushort[] rgb, int width, int height)
    {
        // Skia has no 16-bit RGB layout without alpha. Because the bitmap is
        // opaque, its PNG encoder leaves the alpha out of the file.
        var info = new SKImageInfo(width, height, SKColorType.Rgba16161616, SKAlphaType.Opaque);
        var bmp = new SKBitmap(info);

        unsafe
        {
            byte* dst = (byte*)bmp.GetPixels().ToPointer();
            int stride = bmp.RowBytes;
            Parallel.For(0, height, y => PixelPacking.RgbToRgba(
                rgb.AsSpan(y * width * 3, width * 3), new Span<ushort>(dst + (long)y * stride, width * 4)));
        }

        return bmp;
    }
}
