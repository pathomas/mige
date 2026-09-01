using Mige.Core;
using SkiaSharp;

namespace Mige.Codecs.Common;

/// <summary>
/// Shared helper for decoding a common image format (PNG, JPEG, ...) via
/// SkiaSharp into a <see cref="DecodedImage"/>. Used by codec projects that
/// shell out to an external tool whose only convenient output format is one
/// SkiaSharp can already read (e.g. <c>Mige.Codecs.Heif</c>'s <c>heif-dec</c>,
/// which writes PNG) — avoids writing a second image-format parser.
/// </summary>
public static class SkiaImageReader
{
    /// <summary>
    /// Decodes an image file from <paramref name="stream"/> (any format
    /// SkiaSharp/codecs support — PNG, JPEG, BMP, GIF, WebP, ...) into an
    /// RGB24 <see cref="DecodedImage"/>, dropping any alpha channel.
    /// </summary>
    public static DecodedImage DecodeToRgb24(Stream stream)
    {
        using var decoded = SKBitmap.Decode(stream)
            ?? throw new MigeConversionException("SkiaSharp could not decode the image data (unrecognized or corrupt file).");

        int width = decoded.Width;
        int height = decoded.Height;

        // Normalize to a known 4-bytes/pixel layout (RGBA8888) regardless of
        // what color type the source decoder produced, so the pixel buffer
        // below can be read with simple fixed-stride pointer arithmetic
        // instead of the much slower per-pixel GetPixel()/SKColor path.
        var rgbaInfo = new SKImageInfo(width, height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        using var rgba = new SKBitmap(rgbaInfo);
        using (var canvas = new SKCanvas(rgba))
        {
            canvas.DrawBitmap(decoded, 0, 0, new SKSamplingOptions(), paint: null);
        }

        var rgbBytes = new byte[width * height * 3];
        unsafe
        {
            byte* src = (byte*)rgba.GetPixels().ToPointer();
            int srcIdx = 0, dstIdx = 0;
            int pixels = width * height;
            for (int i = 0; i < pixels; i++, srcIdx += 4, dstIdx += 3)
            {
                rgbBytes[dstIdx] = src[srcIdx];
                rgbBytes[dstIdx + 1] = src[srcIdx + 1];
                rgbBytes[dstIdx + 2] = src[srcIdx + 2];
            }
        }

        return new DecodedImage(width, height, rgbBytes);
    }
}
