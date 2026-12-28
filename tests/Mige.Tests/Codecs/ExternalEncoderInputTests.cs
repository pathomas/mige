using Mige.Codecs.Avif;
using Mige.Codecs.JpegXl;
using Mige.Core;

namespace Mige.Tests.Codecs;

/// <summary>What the AVIF and JPEG XL encoders give their tools, checked without the tools.</summary>
public sealed class ExternalEncoderInputTests
{
    [Fact]
    public void Avif_holds_12_bits_and_jpeg_xl_16()
    {
        Assert.Equal(12, ((IImageEncoder)new AvifImageEncoder()).MaxBitDepth);
        Assert.Equal(16, ((IImageEncoder)new JpegXlImageEncoder()).MaxBitDepth);
    }

    [Fact]
    public void Avif_arguments_ask_for_12_bits_only_for_a_16_bit_image()
    {
        var options = new EncodeOptions { Quality = 73 };

        Assert.Equal(
            ["--qcolor", "73", "--qalpha", "73", "in.png", "out.avif"],
            AvifImageEncoder.Arguments("in.png", "out.avif", options, 8));
        Assert.Equal(
            ["--qcolor", "73", "--qalpha", "73", "--depth", "12", "in.png", "out.avif"],
            AvifImageEncoder.Arguments("in.png", "out.avif", options, 16));
    }

    [Fact]
    public void Ppm_16_bit_is_big_endian_with_maxval_65535()
    {
        // Two rows that differ, so a row written twice or left out shows.
        var image = new DecodedImage(1, 2, new ushort[] { 0x1234, 0x0001, 0xFF00, 0xABCD, 0x0000, 0xFFFF });

        Assert.Equal(
            [.. "P6\n1 2\n65535\n"u8, 0x12, 0x34, 0x00, 0x01, 0xFF, 0x00, 0xAB, 0xCD, 0x00, 0x00, 0xFF, 0xFF],
            Ppm(image));
    }

    [Fact]
    public void Ppm_8_bit_is_unchanged()
    {
        var image = new DecodedImage(2, 1, new byte[] { 1, 2, 3, 253, 254, 255 });

        Assert.Equal([.. "P6\n2 1\n255\n"u8, 1, 2, 3, 253, 254, 255], Ppm(image));
    }

    private static byte[] Ppm(DecodedImage image)
    {
        using var stream = new MemoryStream();
        JpegXlImageEncoder.WritePpm(stream, image);
        return stream.ToArray();
    }
}
