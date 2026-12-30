using Mige.Core;
using SkiaSharp;

namespace Mige.Codecs.Common;

/// <summary>
/// Encodes a <see cref="DecodedImage"/> to WebP (SDR, 8-bit per channel) via
/// SkiaSharp, with an ICC profile when it is not sRGB.
/// <see cref="EncodeOptions.Lossless"/> selects lossless encoding regardless of
/// <see cref="EncodeOptions.Quality"/>.
/// </summary>
public sealed class WebPImageEncoder : IImageEncoder
{
    public string Name => "WebP";

    public bool CanEncode(string format) => format.Equals("webp", StringComparison.OrdinalIgnoreCase);

    public byte[] Encode(DecodedImage image, EncodeOptions options)
    {
        image.Validate();

        using var bmp = SkiaBitmapFactory.CreateFromRgb24(image.Pixels, image.Width, image.Height);
        // Skia's WebP encoder treats quality=100 as a request for lossless encoding.
        int quality = options.Lossless ? 100 : Math.Clamp(options.Quality, 0, 100);
        byte[] file = SkiaBitmapFactory.Encode(bmp, SKEncodedImageFormat.Webp, quality, this);
        return ProfileTag.AddToWebP(file, ProfileTag.For(image), image.Width, image.Height);
    }
}
