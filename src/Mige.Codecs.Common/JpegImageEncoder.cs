using Mige.Core;
using SkiaSharp;

namespace Mige.Codecs.Common;

/// <summary>Encodes a <see cref="DecodedImage"/> to JPEG via SkiaSharp, with an ICC profile when it is not sRGB.</summary>
public sealed class JpegImageEncoder : IImageEncoder
{
    public string Name => "Jpeg";

    public bool CanEncode(string format) =>
        format.Equals("jpg", StringComparison.OrdinalIgnoreCase)
        || format.Equals("jpeg", StringComparison.OrdinalIgnoreCase);

    public byte[] Encode(DecodedImage image, EncodeOptions options)
    {
        image.Validate();

        using var bmp = SkiaBitmapFactory.CreateFromRgb24(image.Pixels, image.Width, image.Height);
        byte[] file = SkiaBitmapFactory.Encode(bmp, SKEncodedImageFormat.Jpeg, Math.Clamp(options.Quality, 1, 100), this);
        return ProfileTag.AddToJpeg(file, ProfileTag.For(image));
    }
}
