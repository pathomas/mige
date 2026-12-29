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
    /// Decodes like <see cref="DecodeToRgb24"/>, but gives a 16-bit image for a 16-bit PNG when
    /// <paramref name="bitDepth"/> is 16. An interlaced one, and every other file, still gives 8 bits.
    /// </summary>
    /// <param name="bitDepth">The bits per sample wanted, 8 or 16.</param>
    /// <param name="applyOrientation">As for <see cref="DecodeToRgb24"/>; a PNG is never turned.</param>
    public static DecodedImage Decode(Stream stream, int bitDepth, bool applyOrientation = true)
    {
        if (bitDepth != 16) return DecodeToRgb24(stream, applyOrientation);

        // The header is read twice when the file goes to Skia, so the stream must go back.
        using MemoryStream? copy = stream.CanSeek ? null : new MemoryStream();
        if (copy is not null)
        {
            stream.CopyTo(copy);
            copy.Position = 0;
            stream = copy;
        }

        return Png16Reader.TryDecode(stream) ?? DecodeToRgb24(stream, applyOrientation);
    }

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
        using var rgba = (codec is null ? null : DecodeToRgba(codec))
            ?? throw new MigeConversionException("SkiaSharp could not decode the image data (unrecognized or corrupt file).");

        int width = rgba.Width;
        int height = rgba.Height;
        SKEncodedOrigin origin = applyOrientation ? codec!.EncodedOrigin : SKEncodedOrigin.TopLeft;
        var (first, stepX, stepY) = Placement(origin, width, height);
        var rgbBytes = new byte[width * height * 3];
        unsafe
        {
            byte* src = (byte*)rgba.GetPixels().ToPointer();
            for (int y = 0; y < height; y++)
            {
                var row = new ReadOnlySpan<byte>(src + (long)y * rgba.RowBytes, width * 4);
                int dstIdx = (first + y * stepY) * 3;
                if (stepX == 1)
                {
                    PixelPacking.RgbaToRgb(row, rgbBytes.AsSpan(dstIdx, width * 3));
                    continue;
                }

                for (int srcIdx = 0; srcIdx < row.Length; srcIdx += 4, dstIdx += stepX * 3)
                {
                    rgbBytes[dstIdx] = row[srcIdx];
                    rgbBytes[dstIdx + 1] = row[srcIdx + 1];
                    rgbBytes[dstIdx + 2] = row[srcIdx + 2];
                }
            }
        }

        bool sideways = origin >= SKEncodedOrigin.LeftTop; // 5 to 8 swap the sides
        return sideways ? new DecodedImage(height, width, rgbBytes) : new DecodedImage(width, height, rgbBytes);
    }

    /// <summary>The image as stored, in 4 bytes per pixel, R, G, B and alpha, whatever its own layout; null on failure.</summary>
    private static SKBitmap? DecodeToRgba(SKCodec codec)
    {
        SKImageInfo stored = codec.Info;
        var info = new SKImageInfo(stored.Width, stored.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);

        // The usual photo: Skia's decoder writes this layout itself. No colour space, as in SKBitmap.Decode,
        // so the numbers of the file stay as they are.
        if (stored.AlphaType == SKAlphaType.Opaque && stored.ColorType == SKImageInfo.PlatformColorType)
        {
            var direct = new SKBitmap(info.WithAlphaType(SKAlphaType.Opaque));
            if (codec.GetPixels(direct.Info, direct.GetPixels()) is SKCodecResult.Success or SKCodecResult.IncompleteInput)
            {
                return direct;
            }

            direct.Dispose();
            return null;
        }

        // Transparency is multiplied into the colours and divided out again, which rounds; the other layouts are rare.
        using var decoded = SKBitmap.Decode(codec);
        if (decoded is null) return null;
        var rgba = new SKBitmap(info);
        using var canvas = new SKCanvas(rgba);
        canvas.DrawBitmap(decoded, 0, 0, new SKSamplingOptions(), paint: null);
        return rgba;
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
