using Mige.Core;

namespace Mige.Tests.Core;

public class DecodedImageTests
{
    private static readonly byte[] Bytes = [1, 2, 3];
    private static readonly ushort[] Words = [1, 2, 65535];

    [Fact]
    public void Each_depth_exposes_only_its_own_pixels()
    {
        var eight = new DecodedImage(1, 1, Bytes);
        Assert.Equal(8, eight.BitDepth);
        Assert.Same(Bytes, eight.Pixels);
        Assert.Contains("use Pixels.", Assert.Throws<InvalidOperationException>(() => eight.Pixels16).Message);

        var sixteen = new DecodedImage(1, 1, Words);
        Assert.Equal(16, sixteen.BitDepth);
        Assert.Same(Words, sixteen.Pixels16);
        Assert.Contains("use Pixels16.", Assert.Throws<InvalidOperationException>(() => sixteen.Pixels).Message);
    }

    [Fact]
    public void Validate_checks_the_16_bit_length()
    {
        new DecodedImage(2, 1, new ushort[6]).Validate();
        // 12 is the length in bytes: the check counts samples.
        Assert.Contains("6 samples", Assert.Throws<ArgumentException>(() => new DecodedImage(2, 1, new ushort[12]).Validate()).Message);
        Assert.Throws<ArgumentException>(() => new DecodedImage(2, 1, new ushort[5]).Validate());
        Assert.Throws<ArgumentOutOfRangeException>(() => new DecodedImage(0, 1, new ushort[0]).Validate());
        Assert.Throws<ArgumentNullException>(() => new DecodedImage(1, 1, (ushort[])null!));
    }

    [Fact]
    public void ToString_works_at_both_depths()
    {
        Assert.Equal("DecodedImage { Width = 1, Height = 1, BitDepth = 8, ColorSpace = Srgb }", new DecodedImage(1, 1, Bytes).ToString());
        Assert.Equal("DecodedImage { Width = 1, Height = 1, BitDepth = 16, ColorSpace = Srgb }", new DecodedImage(1, 1, Words).ToString());
    }

    [Fact]
    public void Images_are_equal_when_size_and_pixel_array_are_the_same()
    {
        Assert.Equal(new DecodedImage(1, 1, Bytes), new DecodedImage(1, 1, Bytes));
        Assert.Equal(new DecodedImage(1, 1, Words), new DecodedImage(1, 1, Words));
        Assert.Equal(new DecodedImage(1, 1, Words).GetHashCode(), new DecodedImage(1, 1, Words).GetHashCode());
        Assert.NotEqual(new DecodedImage(1, 1, Words), new DecodedImage(1, 1, (ushort[])Words.Clone()));
        Assert.NotEqual(new DecodedImage(1, 1, Bytes), new DecodedImage(1, 1, Words));
    }

    [Fact]
    public void With_keeps_the_depth_unless_it_sets_the_pixels_of_the_other()
    {
        var sixteen = new DecodedImage(1, 1, Words);
        Assert.Same(Words, (sixteen with { Width = 2 }).Pixels16);
        Assert.Equal(new DecodedImage(1, 1, Bytes), sixteen with { Pixels = Bytes });
        Assert.Equal(sixteen, new DecodedImage(1, 1, Bytes) with { Pixels16 = Words });
    }

    [Fact]
    public void Colour_space_is_sRGB_by_default_and_part_of_equality_and_ToString()
    {
        var image = new DecodedImage(1, 1, Bytes);
        Assert.Equal(RgbColorSpace.Srgb, image.ColorSpace);
        Assert.Equal(RgbColorSpace.Srgb, new DecodedImage(1, 1, Words).ColorSpace);

        DecodedImage p3 = image with { ColorSpace = RgbColorSpace.DisplayP3 };
        Assert.Same(Bytes, p3.Pixels);
        Assert.NotEqual(image, p3);
        Assert.Equal(p3, new DecodedImage(1, 1, Bytes) { ColorSpace = RgbColorSpace.DisplayP3 });
        Assert.Equal("DecodedImage { Width = 1, Height = 1, BitDepth = 8, ColorSpace = DisplayP3 }", p3.ToString());
    }

    [Fact]
    public void With_keeps_the_colour_space()
    {
        var p3 = new DecodedImage(1, 1, Bytes) { ColorSpace = RgbColorSpace.DisplayP3 };
        Assert.Equal(RgbColorSpace.DisplayP3, (p3 with { Width = 2 }).ColorSpace);
        Assert.Equal(RgbColorSpace.DisplayP3, (p3 with { Pixels16 = Words }).ColorSpace);
    }

    [Fact]
    public void Deconstruction_gives_the_8_bit_pixels_and_fails_at_16_bits()
    {
        var (width, height, pixels) = new DecodedImage(1, 1, Bytes);
        Assert.Equal((1, 1), (width, height));
        Assert.Same(Bytes, pixels);
        Assert.Throws<InvalidOperationException>(() => { var (_, _, _) = new DecodedImage(1, 1, Words); });
    }

    [Fact]
    public void A_collection_expression_makes_an_8_bit_image() =>
        Assert.Equal(8, new DecodedImage(1, 1, [1, 2, 3]).BitDepth);
}
