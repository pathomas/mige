using Mige.Codecs.Common;
using Mige.Core;

namespace Mige.Tests.Codecs;

/// <summary>An image Skia will not encode is an error, not an empty file.</summary>
public sealed class SkiaEncoderRefusalTests
{
    // One row, one pixel past the format's largest side.
    [Theory]
    [InlineData("webp", 16_384)]
    [InlineData("jpg", 65_501)]
    public void A_refused_image_is_a_conversion_error_naming_the_format(string format, int width)
    {
        IImageEncoder encoder = format == "webp" ? new WebPImageEncoder() : new JpegImageEncoder();
        var image = new DecodedImage(width, 1, new byte[width * 3]);

        var error = Assert.Throws<MigeConversionException>(() => encoder.Encode(image, new EncodeOptions()));

        Assert.Equal($"The {encoder.Name} encoder refused a {width}x1 image.", error.Message);
    }

    [Fact]
    public void An_image_with_too_few_samples_is_refused_before_it_is_copied()
    {
        var eight = new DecodedImage(4, 3, new byte[35]);
        var sixteen = new DecodedImage(4, 3, new ushort[35]);

        foreach (IImageEncoder encoder in new IImageEncoder[] { new PngImageEncoder(), new JpegImageEncoder(), new WebPImageEncoder() })
            Assert.Throws<ArgumentException>("Pixels", () => encoder.Encode(eight, new EncodeOptions()));
        Assert.Throws<ArgumentException>("Pixels16", () => new PngImageEncoder().Encode(sixteen, new EncodeOptions()));
        Assert.Throws<ArgumentException>("Pixels", () => new PngImageEncoder().EncodeTemporary(eight));
        Assert.Throws<ArgumentException>("Pixels16", () => new PngImageEncoder().EncodeTemporary(sixteen));
    }
}
