using BitMiracle.LibTiff.Classic;
using Mige.Codecs.Common;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Codecs;

/// <summary>PNG and TIFF keep every sample of a 16-bit image, read back by code other than the one that wrote it.</summary>
public sealed class SixteenBitEncoderTests
{
    /// <summary>The smallest image, single rows and columns, and odd sizes.</summary>
    public static TheoryData<int, int> SmallSizes => new() { { 1, 1 }, { 3, 1 }, { 1, 3 }, { 5, 7 }, { 97, 61 } };

    [Fact]
    public void Both_encoders_take_16_bits()
    {
        Assert.Equal(16, ((IImageEncoder)new PngImageEncoder()).MaxBitDepth);
        Assert.Equal(16, ((IImageEncoder)new TiffImageEncoder()).MaxBitDepth);
    }

    [Fact]
    public void Png_holds_every_16_bit_value()
    {
        var image = EveryValue();

        byte[] file = new PngImageEncoder().Encode(image, new EncodeOptions());

        byte[] header = PngReader.Chunks(file)[0].Data;
        Assert.Equal(16, header[8]);
        Assert.Equal(2, header[9]); // RGB, no alpha
        AssertSame(image, PngReader.ReadRgb16(file));
    }

    [Theory]
    [MemberData(nameof(SmallSizes))]
    public void Png_holds_small_and_odd_sizes(int width, int height)
    {
        var image = Noise(width, height);

        AssertSame(image, PngReader.ReadRgb16(new PngImageEncoder().Encode(image, new EncodeOptions())));
    }

    // A gamma, sRGB, iCCP or cICP chunk in only one of them would make a viewer show the two depths differently.
    [Fact]
    public void Png_has_no_colour_chunk_at_either_depth()
    {
        var encoder = new PngImageEncoder();

        byte[] sixteen = encoder.Encode(Noise(5, 7), new EncodeOptions());
        byte[] eight = encoder.Encode(new DecodedImage(5, 7, new byte[5 * 7 * 3]), new EncodeOptions());

        string[] plain = ["IHDR", "IDAT", "IEND"];
        Assert.Equal(plain, ChunkTypes(sixteen));
        // sBIT only repeats the depth; Skia writes it for its 8-bit layout without alpha.
        Assert.Equal(plain, ChunkTypes(eight).Where(type => type != "sBIT"));

        static IEnumerable<string> ChunkTypes(byte[] file) => PngReader.Chunks(file).Select(c => c.Type).Distinct();
    }

    [Fact]
    public void Tiff_holds_every_16_bit_value()
    {
        var image = EveryValue();

        AssertSame(image, ReadTiff(new TiffImageEncoder().Encode(image, new EncodeOptions())));
    }

    [Theory]
    [MemberData(nameof(SmallSizes))]
    public void Tiff_holds_small_and_odd_sizes(int width, int height)
    {
        var image = Noise(width, height);

        AssertSame(image, ReadTiff(new TiffImageEncoder().Encode(image, new EncodeOptions())));
    }

    [Fact]
    public void Tiff_samples_are_little_endian()
    {
        byte[] file = new TiffImageEncoder().Encode(
            new DecodedImage(1, 1, new ushort[] { 0x0102, 0x0304, 0x0506 }), new EncodeOptions());

        Assert.Equal("II"u8.ToArray(), file[..2]);
        Assert.Equal(new byte[] { 2, 1, 4, 3, 6, 5 }, file[8..14]);
    }

    // The size alone is checked, because such an image takes over 2 GB.
    [Fact]
    public void Tiff_refuses_an_image_too_large_for_its_buffer()
    {
        Assert.Equal(2_147_400_000, TiffImageEncoder.StripByteCount(35_790, 10_000, 16));

        var error = Assert.Throws<MigeConversionException>(() => TiffImageEncoder.StripByteCount(35_800, 10_000, 16));

        Assert.Equal("A 35800x10000 image with 16 bits per sample is too large for the TIFF writer.", error.Message);
        // The last size that fits, and the first that does not.
        Assert.Equal(2_147_483_334, TiffImageEncoder.StripByteCount(357_913_889, 1, 16));
        Assert.Throws<MigeConversionException>(() => TiffImageEncoder.StripByteCount(357_913_890, 1, 16));
        Assert.Equal(1_074_000_000, TiffImageEncoder.StripByteCount(35_800, 10_000, 8));
    }

    // 256 x 256: each channel holds every value once, in a different order, so swapped bytes or channels show.
    private static DecodedImage EveryValue()
    {
        var samples = new ushort[65536 * 3];
        for (int n = 0; n < 65536; n++)
        {
            samples[3 * n] = (ushort)n;
            samples[3 * n + 1] = (ushort)(40503 * n + 12345); // an odd factor permutes the 16-bit values
            samples[3 * n + 2] = (ushort)(25173 * n + 54321);
        }

        for (int c = 0; c < 3; c++) Assert.Equal(65536, samples.Where((_, i) => i % 3 == c).Distinct().Count());
        return new DecodedImage(256, 256, samples);
    }

    private static DecodedImage Noise(int width, int height)
    {
        var random = new Random(1);
        var samples = new ushort[width * height * 3];
        for (int i = 0; i < samples.Length; i++) samples[i] = (ushort)random.Next(65536);
        return new DecodedImage(width, height, samples);
    }

    private static void AssertSame(DecodedImage expected, DecodedImage actual)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        Assert.Equal(expected.Pixels16, actual.Pixels16);
    }

    private static DecodedImage ReadTiff(byte[] file)
    {
        using var stream = new MemoryStream(file);
        // "c": show the strips of the file, not LibTiff's division of a large one into smaller ones.
        using var tiff = Tiff.ClientOpen("memory", "rc", stream, new TiffStream());
        Assert.NotNull(tiff);
        int Field(TiffTag tag) => tiff.GetField(tag)[0].ToInt();

        int width = Field(TiffTag.IMAGEWIDTH), height = Field(TiffTag.IMAGELENGTH);
        Assert.Equal(16, Field(TiffTag.BITSPERSAMPLE));
        Assert.Equal(3, Field(TiffTag.SAMPLESPERPIXEL));
        Assert.Equal((int)Photometric.RGB, Field(TiffTag.PHOTOMETRIC));
        Assert.Equal(width * 6, tiff.ScanlineSize());
        Assert.Equal(width * height * 6, tiff.RawStripSize(0));

        // LibTiff gives the samples in the byte order of this machine.
        var row = new byte[width * 6];
        var samples = new ushort[width * height * 3];
        for (int y = 0; y < height; y++)
        {
            Assert.True(tiff.ReadScanline(row, y));
            Buffer.BlockCopy(row, 0, samples, y * row.Length, row.Length);
        }

        return new DecodedImage(width, height, samples);
    }
}
