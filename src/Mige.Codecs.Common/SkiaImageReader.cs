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
    /// Decodes like <see cref="Decode(Stream, int, bool)"/>, and gives the image in the colour space that is wanted,
    /// from the one that a JPEG, PNG or WebP file names (see <see cref="ColorTag"/>); without one it is sRGB.
    /// </summary>
    /// <param name="note">Takes a note about a colour space that cannot be used or kept, without the name of the file. Null when nobody listens.</param>
    /// <param name="applyOrientation">As for <see cref="DecodeToRgb24"/>.</param>
    /// <param name="untagged">Gives the image in the space wanted when the file names none; null takes it as sRGB.</param>
    public static DecodedImage Decode(
        Stream stream, DecodeContext context, Action<string>? note, bool applyOrientation = true, Func<DecodedImage, DecodedImage>? untagged = null)
    {
        // The colour is read first, so the stream must go back.
        using MemoryStream? copy = stream.CanSeek ? null : CopyRest(stream);
        stream = copy ?? stream;

        var (tagged, problem) = ColorTag.Read(stream, out bool tables);
        // Skia then reads the file twice, and goes back to the start of the stream for it.
        using MemoryStream? own = tables && stream.Position != 0 ? CopyRest(stream) : null;
        stream = own ?? stream;
        if (tagged is not null || problem is not null) untagged = null;
        DecodedImage? image = context.BitDepth == 16 ? Png16Reader.TryDecode(stream) : null;
        if (image is null)
        {
            image = DecodeToRgb24(stream, applyOrientation, ref tables);
            // Then the numbers are sRGB, whatever else the file says.
            if (tables) (tagged, problem) = (null, null);
        }

        if (untagged is not null) return untagged(image);
        return problem is null
            ? ColorConversion.FromTagged(image, tagged, context.ColorSpace, note)
            : ColorConversion.NotUsed(image, problem, note);
    }

    /// <summary>
    /// Decodes like <see cref="DecodeToRgb24"/>, but gives a 16-bit image for a 16-bit PNG when
    /// <paramref name="bitDepth"/> is 16. An interlaced one, and every other file, still gives 8 bits.
    /// The numbers are those of the file, whatever it says about their colour space (but Skia converts a grey or a
    /// transparent image that has an ICC profile with tables to sRGB).
    /// </summary>
    /// <param name="bitDepth">The bits per sample wanted, 8 or 16.</param>
    /// <param name="applyOrientation">As for <see cref="DecodeToRgb24"/>; a PNG is never turned.</param>
    public static DecodedImage Decode(Stream stream, int bitDepth, bool applyOrientation = true)
    {
        if (bitDepth != 16) return DecodeToRgb24(stream, applyOrientation);

        // The header is read twice when the file goes to Skia, so the stream must go back.
        using MemoryStream? copy = stream.CanSeek ? null : CopyRest(stream);
        stream = copy ?? stream;

        return Png16Reader.TryDecode(stream) ?? DecodeToRgb24(stream, applyOrientation);
    }

    /// <summary>The rest of a stream, in one that can seek.</summary>
    internal static MemoryStream CopyRest(Stream stream)
    {
        var copy = new MemoryStream();
        stream.CopyTo(copy);
        copy.Position = 0;
        return copy;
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
        bool tables = false;
        return DecodeToRgb24(stream, applyOrientation, ref tables);
    }

    /// <param name="tables">See <see cref="DecodeToRgba"/>.</param>
    private static DecodedImage DecodeToRgb24(Stream stream, bool applyOrientation, ref bool tables)
    {
        // SKBitmap.Decode ignores the orientation; only the codec knows it.
        using var codec = SKCodec.Create(stream);
        using var rgba = (codec is null ? null : DecodeToRgba(codec, ref tables))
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
    /// <param name="tables">
    /// In: whether the file has an ICC profile with tables; the image must then be at the start of its stream. Out:
    /// whether the numbers are sRGB, because Skia has used it or because it changes nothing in black and white.
    /// Skia says of such an image that it is sRGB, and <see cref="SKBitmap.Decode(SKCodec)"/>, which asks for the space
    /// that the image says it has, converts it. But Skia ignores some profiles without a word.
    /// </param>
    private static SKBitmap? DecodeToRgba(SKCodec codec, ref bool tables)
    {
        bool hasTables = tables;
        tables = false;
        SKImageInfo stored = codec.Info;
        var info = new SKImageInfo(stored.Width, stored.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);

        // The usual photo: Skia's decoder writes this layout itself. No colour space,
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
        if (hasTables)
        {
            // Without a colour space Skia gives the numbers of the file. Should that fail, it has used the tables, as
            // it normally does. This copy is gone before the next one is made.
            using var plain = SKBitmap.Decode(codec, decoded.Info.WithColorSpace(null));
            tables = plain is null || !plain.GetPixelSpan().SequenceEqual(decoded.GetPixelSpan());
        }

        var rgba = new SKBitmap(info);
        using var canvas = new SKCanvas(rgba);
        canvas.DrawBitmap(decoded, 0, 0, new SKSamplingOptions(), paint: null);
        if (hasTables) tables = tables || IsBlackAndWhite(rgba);
        return rgba;
    }

    /// <summary>Whether every pixel is black or white. One that is fully transparent has become black here.</summary>
    private static bool IsBlackAndWhite(SKBitmap rgba)
    {
        ReadOnlySpan<byte> pixels = rgba.GetPixelSpan();
        for (int i = 0; i < pixels.Length; i += 4)
        {
            if ((pixels[i], pixels[i + 1], pixels[i + 2]) is not ((0, 0, 0) or (255, 255, 255))) return false;
        }

        return true;
    }

    /// <summary>
    /// Where the pixels of a stored image of this size go in the upright one, counted in pixels: the first one,
    /// and the distance to the next in a stored row and in a stored column.
    /// </summary>
    internal static (int First, int StepX, int StepY) Placement(SKEncodedOrigin origin, int width, int height)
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
