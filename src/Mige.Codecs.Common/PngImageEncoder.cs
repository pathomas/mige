using Mige.Core;
using SkiaSharp;

namespace Mige.Codecs.Common;

/// <summary>
/// Encodes a <see cref="DecodedImage"/> to an RGB PNG of the image's own bit
/// depth (8 or 16) via SkiaSharp, with an ICC profile when it is not sRGB. PNG
/// is always lossless, so <see cref="EncodeOptions.Quality"/> is ignored.
/// </summary>
public sealed class PngImageEncoder : IImageEncoder
{
    public string Name => "Png";

    public bool CanEncode(string format) => format.Equals("png", StringComparison.OrdinalIgnoreCase);

    public int MaxBitDepth => 16;

    public byte[] Encode(DecodedImage image, EncodeOptions options)
    {
        using var bmp = CreateBitmap(image);
        return ProfileTag.AddToPng(SkiaBitmapFactory.Encode(bmp, SKEncodedImageFormat.Png, 100, this), ProfileTag.For(image));
    }

    /// <summary>
    /// The same pixels in a file that is written in a fraction of the time and is somewhat larger, for a tool that
    /// reads it once. Level 0 would be slower: its file is several times as large. It never has a profile: the tool is
    /// told the colour space itself.
    /// </summary>
    internal byte[] EncodeTemporary(DecodedImage image)
    {
        using var bmp = CreateBitmap(image);
        using var pixels = bmp.PeekPixels();
        using var data = pixels.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.Sub, zLibLevel: 1));
        return data?.ToArray() ?? throw SkiaBitmapFactory.Refused(bmp, this);
    }

    private static SKBitmap CreateBitmap(DecodedImage image)
    {
        image.Validate();

        return image.BitDepth == 16
            ? SkiaBitmapFactory.CreateFromRgb48(image.Pixels16, image.Width, image.Height)
            : SkiaBitmapFactory.CreateFromRgb24(image.Pixels, image.Width, image.Height);
    }
}
