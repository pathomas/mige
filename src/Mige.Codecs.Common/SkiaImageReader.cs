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
    /// <param name="applyOrientation">
    /// Turn the image as the file's EXIF orientation says, so it is upright (no encoder writes the orientation on).
    /// Skia reports it for JPEG and WebP, not for PNG.
    /// False for a file whose pixels were already turned.
    /// </param>
    public static DecodedImage DecodeToRgb24(Stream stream, bool applyOrientation = true)
    {
        // SKBitmap.Decode ignores the orientation; only the codec knows it.
        using var codec = SKCodec.Create(stream);
        using var decoded = (codec is null ? null : SKBitmap.Decode(codec))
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

        SKEncodedOrigin origin = applyOrientation ? codec!.EncodedOrigin : SKEncodedOrigin.TopLeft;
        var (first, stepX, stepY) = Placement(origin, width, height);
        var rgbBytes = new byte[width * height * 3];
        unsafe
        {
            byte* src = (byte*)rgba.GetPixels().ToPointer();
            int srcIdx = 0;
            for (int y = 0; y < height; y++)
            {
                int dstIdx = (first + y * stepY) * 3;
                for (int x = 0; x < width; x++, srcIdx += 4, dstIdx += stepX * 3)
                {
                    rgbBytes[dstIdx] = src[srcIdx];
                    rgbBytes[dstIdx + 1] = src[srcIdx + 1];
                    rgbBytes[dstIdx + 2] = src[srcIdx + 2];
                }
            }
        }

        bool sideways = origin >= SKEncodedOrigin.LeftTop; // 5 to 8 swap the sides
        return sideways ? new DecodedImage(height, width, rgbBytes) : new DecodedImage(width, height, rgbBytes);
    }

    /// <summary>
    /// Where the pixels of a stored image of this size go in the upright one, counted in pixels: the first one,
    /// and the distance to the next in a stored row and in a stored column.
    /// </summary>
    private static (int First, int StepX, int StepY) Placement(SKEncodedOrigin origin, int width, int height)
    {
        int last = width * height - 1;
        return origin switch
        {
            SKEncodedOrigin.TopRight => (width - 1, -1, width),
            SKEncodedOrigin.BottomRight => (last, -1, -width),
            SKEncodedOrigin.BottomLeft => (last - (width - 1), 1, -width),
            SKEncodedOrigin.LeftTop => (0, height, 1),
            SKEncodedOrigin.RightTop => (height - 1, height, -1),
            SKEncodedOrigin.RightBottom => (last, -height, -1),
            SKEncodedOrigin.LeftBottom => (last - (height - 1), -height, 1),
            _ => (0, 1, width),
        };
    }
}
