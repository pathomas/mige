using Mige.Core;
using SkiaSharp;

namespace Mige.Codecs.Common;

/// <summary>Encodes a <see cref="DecodedImage"/> to JPEG via SkiaSharp.</summary>
public sealed class JpegImageEncoder : IImageEncoder
{
    public string Name => "Jpeg";

    public bool CanEncode(string format) =>
        format.Equals("jpg", StringComparison.OrdinalIgnoreCase)
        || format.Equals("jpeg", StringComparison.OrdinalIgnoreCase);

    public byte[] Encode(DecodedImage image, EncodeOptions options)
    {
        using var bmp = SkiaBitmapFactory.CreateFromRgb24(image.Pixels, image.Width, image.Height);
        using var ms = new MemoryStream();
        bmp.Encode(ms, SKEncodedImageFormat.Jpeg, Math.Clamp(options.Quality, 1, 100));
        return ms.ToArray();
    }
}
