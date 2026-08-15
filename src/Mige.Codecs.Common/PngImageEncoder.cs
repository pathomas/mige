using Mige.Core;
using SkiaSharp;

namespace Mige.Codecs.Common;

/// <summary>
/// Encodes a <see cref="DecodedImage"/> to PNG via SkiaSharp. PNG is always
/// lossless, so <see cref="EncodeOptions.Quality"/> is ignored.
/// </summary>
public sealed class PngImageEncoder : IImageEncoder
{
    public string Name => "Png";

    public bool CanEncode(string format) => format.Equals("png", StringComparison.OrdinalIgnoreCase);

    public byte[] Encode(DecodedImage image, EncodeOptions options)
    {
        using var bmp = SkiaBitmapFactory.CreateFromRgb24(image.Pixels, image.Width, image.Height);
        using var ms = new MemoryStream();
        bmp.Encode(ms, SKEncodedImageFormat.Png, 100);
        return ms.ToArray();
    }
}
