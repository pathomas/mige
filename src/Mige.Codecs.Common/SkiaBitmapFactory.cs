using SkiaSharp;

namespace Mige.Codecs.Common;

/// <summary>
/// Shared helper for turning an RGB24 <see cref="Mige.Core.DecodedImage"/>
/// pixel buffer into an <see cref="SKBitmap"/>, used by every SkiaSharp-based
/// encoder in this project.
/// </summary>
internal static class SkiaBitmapFactory
{
    /// <summary>
    /// Creates an opaque <see cref="SKBitmap"/> from an interleaved RGB24
    /// buffer (no alpha channel).
    /// </summary>
    public static SKBitmap CreateFromRgb24(ReadOnlySpan<byte> rgbBytes, int width, int height)
    {
        var info = new SKImageInfo(width, height, SKColorType.Rgb888x, SKAlphaType.Opaque);
        var bmp = new SKBitmap(info);

        // SKColorType.Rgb888x is 4 bytes/pixel (RGBX); expand the 3-byte
        // RGB24 source into that layout.
        unsafe
        {
            byte* dst = (byte*)bmp.GetPixels().ToPointer();
            int srcIdx = 0;
            int pixels = width * height;
            for (int i = 0; i < pixels; i++, srcIdx += 3, dst += 4)
            {
                dst[0] = rgbBytes[srcIdx];
                dst[1] = rgbBytes[srcIdx + 1];
                dst[2] = rgbBytes[srcIdx + 2];
                dst[3] = 255;
            }
        }

        return bmp;
    }
}
