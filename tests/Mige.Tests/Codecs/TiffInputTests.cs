using System.Buffers.Binary;
using BitMiracle.LibTiff.Classic;
using Mige.Cli;
using Mige.Codecs.Common;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Core;
using Mige.Tests.Cli;
using Mige.Tests.Dng;
using Mige.Tests.Support;
using static Mige.Tests.Support.TiffPart;

namespace Mige.Tests.Codecs;

/// <summary>Ordinary TIFF files as input, made byte by byte or with LibTiff.NET.</summary>
public sealed class TiffInputTests : IDisposable
{
    private const int White = 0, Black = 1, Rgb = 2, Palette = 3, Mask = 4, Separated = 5, YCbCr = 6, Cfa = 32803, LinearRaw = 34892;
    private const ushort Subfile = 254, OldSubfile = 255, Orientation = 274, Planar = 284, ColorMap = 320, ExtraSamples = 338, SampleFormat = 339, Icc = 34675;
    private const string Damaged = "damaged";

    private readonly string _folder = Directory.CreateTempSubdirectory("mige-test-tiff-").FullName;
    private readonly List<string> _notes = [];

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private DecodedImage Decode(byte[] file, int depth = 8, RgbColorSpace? wanted = RgbColorSpace.Srgb)
    {
        AssertOneDecoder(file);
        return new TiffImageDecoder(_notes.Add).Decode(new MemoryStream(file), new DecodeContext(Path.Combine("folder", "scan.tif"), depth, wanted));
    }

    private static void AssertOneDecoder(byte[] file)
    {
        Assert.True(((IImageDecoder)new TiffImageDecoder()).CanDecode(new MemoryStream(file)));
        Assert.False(new DngImageDecoder().CanDecode(new MemoryStream(file)));
    }

    private void AssertRefused(byte[] file, params string[] words)
    {
        string message = Assert.Throws<MigeConversionException>(() => Decode(file)).Message;
        Assert.StartsWith("Tiff decoder: ", message);
        Assert.All(words, word => Assert.Contains(word, message, StringComparison.OrdinalIgnoreCase));
    }

    private static byte Scale(long value, long max) => (byte)Math.Round(value * 255.0 / max, MidpointRounding.AwayFromZero);
    private static byte[] Grey(IEnumerable<byte> values) => [.. values.SelectMany(v => new[] { v, v, v })];
    private static ushort[] Random(int count, int bits, int seed = 1)
    {
        var random = new Random(seed);
        return [.. Enumerable.Range(0, count).Select(_ => (ushort)random.Next(1 << bits))];
    }

    /// <summary>A picture that is smooth enough for a JPEG.</summary>
    private static ushort[] Smooth(int width, int height, int channels) =>
        [.. from y in Enumerable.Range(0, height) from x in Enumerable.Range(0, width) from c in Enumerable.Range(0, channels)
            select (ushort)(60 + x + y / 2 + 20 * c)];

    private static void AssertPixels(ushort[] samples, int bits, DecodedImage image)
    {
        if (image.BitDepth == 16) Assert.Equal(samples, image.Pixels16);
        else Assert.Equal(samples.Select(s => Scale(s, (1 << bits) - 1)), image.Pixels);
    }

    // ---- What is read ----

    [Theory]
    [InlineData(1, false)]
    [InlineData(1, true)]
    [InlineData(2, false)]
    [InlineData(2, true)]
    [InlineData(4, false)]
    [InlineData(4, true)]
    [InlineData(8, false)]
    [InlineData(8, true)]
    public void Grey_of_1_to_8_bits_is_spread_over_0_to_255(int bits, bool whiteIsZero)
    {
        const int width = 13, height = 21; // the rows end within a byte
        ushort[] values = [.. Enumerable.Range(0, width * height).Select(i => (ushort)(i % (1 << bits)))];
        byte[][] rows = [.. values.Chunk(width).Select(row => TiffFiles.Pack(bits, row))];
        byte[] file = TiffFiles.Build(TiffPart.Picture(width, height, bits, 1, whiteIsZero ? White : Black, [.. rows.Chunk(5).Select(r => r.SelectMany(b => b).ToArray())]));
        int max = (1 << bits) - 1;

        foreach (int depth in new[] { 8, 16 })
        {
            DecodedImage image = Decode(file, depth);
            Assert.Equal((width, height, 8), (image.Width, image.Height, image.BitDepth)); // never a padded one
            Assert.Equal(Grey(values.Select(v => Scale(whiteIsZero ? max - v : v, max))), image.Pixels);
        }

        Assert.Empty(_notes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Grey_of_16_bits_is_exact(bool whiteIsZero)
    {
        ushort[] values = [0, 1, 127, 128, 129, 385, 386, 32768, 65407, 65408, 65534, 65535];
        byte[] file = TiffFiles.Build(TiffPart.Picture(4, 3, 16, 1, whiteIsZero ? White : Black, TiffFiles.Pack(16, values, big: false)));
        ushort[] expected = [.. values.SelectMany(v => Enumerable.Repeat((ushort)(whiteIsZero ? 65535 - v : v), 3))];

        Assert.Equal(expected, Decode(file, 16).Pixels16);
        Assert.Equal(expected.Select(v => Scale(v, 65535)), Decode(file).Pixels);
    }

    [Theory]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    public void Rgb_in_both_byte_orders_and_in_planes(bool big, bool bigTiff, bool planar)
    {
        foreach (int bits in new[] { 8, 16 })
        {
            const int width = 5, height = 7;
            ushort[] samples = Random(width * height * 3, bits);
            // Three strips, or three of each plane.
            IEnumerable<ushort[]> parts = planar
                ? Enumerable.Range(0, 3).SelectMany(c => samples.Where((_, i) => i % 3 == c).ToArray().Chunk(3 * width))
                : samples.Chunk(3 * width * 3);
            TiffPart part = TiffPart.Picture(width, height, bits, 3, Rgb, [.. parts.Select(p => TiffFiles.Pack(bits, p, big))]);
            part.Set(278, Short, 3).Set(Planar, Short, planar ? 2 : 1);
            byte[] file = TiffFiles.Build(big, bigTiff, part);

            if (big && bigTiff)
            {
                AssertRefused(file, "BigTIFF", "big-endian");
                continue;
            }

            Assert.Equal((width, height), (Decode(file).Width, Decode(file).Height));
            AssertPixels(samples, bits, Decode(file));
            DecodedImage deep = Decode(file, 16);
            Assert.Equal(bits, deep.BitDepth);
            AssertPixels(samples, bits, deep);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(8)]
    public void A_palette_gives_its_colours_rounded(int bits)
    {
        int colours = 1 << bits, width = 11, height = 30;
        ushort[] map = Random(3 * colours, 16);
        map[0] = 65535; // not a map of 8-bit numbers
        ushort[] values = [.. Enumerable.Range(0, width * height).Select(i => (ushort)(i % colours))];
        TiffPart part = TiffPart.Picture(width, height, bits, 1, Palette, [.. values.Chunk(width).SelectMany(row => TiffFiles.Pack(bits, row))]);
        byte[] file = TiffFiles.Build(part.Set(ColorMap, Short, [.. map.Select(v => (long)v)]));

        DecodedImage image = Decode(file, 16);
        Assert.Equal(values.SelectMany(v => new[] { v, colours + v, 2 * colours + v }.Select(i => Scale(map[i], 65535))), image.Pixels);
    }

    [Fact]
    public void A_palette_with_8_bit_numbers_is_not_black()
    {
        TiffPart part = TiffPart.Picture(2, 1, 1, 1, Palette, [0b0100_0000]);
        Assert.Equal([10, 30, 50, 255, 40, 60], Decode(TiffFiles.Build(part.Set(ColorMap, Short, 10, 255, 30, 40, 50, 60))).Pixels);
        AssertRefused(TiffFiles.Build(part.Set(ColorMap, Short, 10, 255, 30, 40, 50)), "palette");
        AssertRefused(TiffFiles.Build(part.Set(ColorMap, Short)), "palette");
    }

    public static TheoryData<Compression, int, bool, int, string> Lossless()
    {
        var data = new TheoryData<Compression, int, bool, int, string>();
        foreach (var compression in new[] { Compression.NONE, Compression.LZW, Compression.DEFLATE, Compression.ADOBE_DEFLATE, Compression.PACKBITS })
        {
            foreach (int bits in new[] { 8, 16 })
            {
                foreach (bool planar in new[] { false, true })
                {
                    foreach (int tile in new[] { 0, 16 }) data.Add(compression, bits, planar, tile, tile == 0 ? "w" : "wb");
                    data.Add(compression, bits, planar, 0, "wb");
                }

                data.Add(compression, bits, false, 16, "w8");
            }
        }

        return data;
    }

    [Theory, MemberData(nameof(Lossless))]
    public void Lossless_compressions_are_exact(Compression compression, int bits, bool planar, int tile, string mode)
    {
        const int width = 37, height = 23;
        ushort[] samples = Random(width * height * 3, bits);
        for (int i = 0; i < 900; i++) samples[i] = samples[0]; // something to compress
        bool predicts = compression is not (Compression.NONE or Compression.PACKBITS);
        foreach (bool predict in predicts ? new[] { false, true } : [false])
        {
            byte[] file = TiffFiles.Compressed(width, height, 3, bits, samples, compression, Photometric.RGB, planar, tile, 7, mode, predict);
            AssertPixels(samples, bits, Decode(file, 16));
            AssertPixels(samples, bits, Decode(file));
        }
    }

    [Theory]
    [InlineData(Compression.CCITTFAX3, 0)]
    [InlineData(Compression.CCITTFAX3, 1)] // with rows that refer to the one above
    [InlineData(Compression.CCITTFAX4, 0)]
    public void Fax_compressions_are_exact(Compression compression, int options)
    {
        const int width = 77, height = 50;
        ushort[] samples = [.. Enumerable.Range(0, width * height).Select(i => (ushort)((i % width / 9 + i / width / 6) % 2))];
        foreach (int tile in new[] { 0, 32 })
        {
            foreach (var photometric in new[] { Photometric.MINISWHITE, Photometric.MINISBLACK })
            {
                foreach (FillOrder order in Enum.GetValues<FillOrder>())
                {
                    byte[] file = TiffFiles.Compressed(width, height, 1, 1, samples, compression, photometric, tile: tile, rowsPerStrip: 20, more: tiff =>
                    {
                        tiff.SetField(TiffTag.FILLORDER, order);
                        if (options != 0) tiff.SetField(TiffTag.GROUP3OPTIONS, (Group3Opt)options);
                    });
                    Assert.Equal(Grey(samples.Select(s => (byte)((s == 1) == (photometric == Photometric.MINISBLACK) ? 255 : 0))), Decode(file).Pixels);
                }
            }
        }
    }

    [Fact]
    public void Bits_in_reverse_order_are_put_right()
    {
        TiffPart part = TiffPart.Picture(8, 1, 1, 1, Black, [0b0000_1011]).Set(266, Short, 2);
        Assert.Equal(Grey([255, 255, 0, 255, 0, 0, 0, 0]), Decode(TiffFiles.Build(part)).Pixels);
    }

    [Theory]
    [InlineData(Photometric.RGB, false, 0)]
    [InlineData(Photometric.RGB, true, 0)]
    [InlineData(Photometric.RGB, false, 32)]
    [InlineData(Photometric.MINISBLACK, false, 0)]
    [InlineData(Photometric.YCBCR, false, 0)]
    [InlineData(Photometric.YCBCR, false, 32)]
    [InlineData(Photometric.YCBCR, false, 0, true)]
    public void Jpeg_is_near(Photometric photometric, bool planar, int tile, bool wrongTag = false)
    {
        const int width = 61, height = 43;
        int channels = photometric == Photometric.MINISBLACK ? 1 : 3;
        ushort[] samples = Smooth(width, height, channels);
        byte[] file = TiffFiles.Compressed(width, height, channels, 8, samples, Compression.JPEG, photometric, planar, tile, 16, more: tiff =>
        {
            tiff.SetField(TiffTag.JPEGQUALITY, 100);
            if (photometric == Photometric.YCBCR)
            {
                tiff.SetField(TiffTag.JPEGCOLORMODE, JpegColorMode.RGB);
                tiff.SetField(TiffTag.YCBCRSUBSAMPLING, 2, 2);
            }
        });
        // Many files do not say how the JPEG is subsampled, or say it wrongly.
        if (wrongTag) SetShorts(file, 530, 1, 1);

        DecodedImage image = Decode(file, 16);
        Assert.Equal((width, height, 8), (image.Width, image.Height, image.BitDepth));
        byte[] expected = channels == 1 ? Grey(samples.Select(s => (byte)s)) : [.. samples.Select(s => (byte)s)];
        Assert.InRange(expected.Zip(image.Pixels, (e, a) => Math.Abs(e - a)).Max(), 0, 3);
    }

    /// <summary>Changes two SHORTs of a tag in a little-endian file.</summary>
    private static void SetShorts(byte[] file, ushort tag, byte first, byte second)
    {
        int at = Enumerable.Range(0, file.Length - 12).Last(i =>
            file.AsSpan(i).StartsWith((ReadOnlySpan<byte>)[(byte)tag, (byte)(tag >> 8), 3, 0, 2, 0, 0, 0]));
        (file[at + 8], file[at + 10]) = (first, second);
    }

    [Fact]
    public void Ycbcr_without_a_jpeg_uses_the_numbers_of_the_file()
    {
        byte[] pixels = [128, 128, 128, 76, 85, 255, 200, 100, 140, 30, 180, 90];
        TiffPart part = TiffPart.Picture(4, 1, 8, 3, YCbCr, pixels).Set(530, Short, 1, 1);
        Assert.Equal(Expected(0.299, 0.114), Decode(TiffFiles.Build(part)).Pixels);
        Assert.Equal([128, 128, 128, 254, 0, 0], Decode(TiffFiles.Build(part)).Pixels[..6]);

        part.Set(529, Rational, 2126, 10000, 7152, 10000, 722, 10000);
        Assert.Equal(Expected(0.2126, 0.0722), Decode(TiffFiles.Build(part)).Pixels);

        part.Tags[Planar] = (Short, [2]);
        var planes = new TiffPart([.. Enumerable.Range(0, 3).Select(c => pixels.Where((_, i) => i % 3 == c).ToArray())]);
        foreach (var (tag, value) in part.Tags) planes.Tags.Add(tag, value);
        Assert.Equal(Expected(0.2126, 0.0722), Decode(TiffFiles.Build(planes)).Pixels);

        // The numbers of video: black at 16, white at 235.
        TiffPart video = TiffPart.Picture(2, 1, 8, 3, YCbCr, [16, 128, 128, 235, 128, 128]).Set(530, Short, 1, 1)
            .Set(532, Rational, 16, 1, 235, 1, 128, 1, 240, 1, 128, 1, 240, 1);
        Assert.Equal([0, 0, 0, 255, 255, 255], Decode(TiffFiles.Build(video)).Pixels);

        byte[] Expected(double red, double blue) => [.. pixels.Chunk(3).SelectMany(p =>
        {
            double r = p[0] + (2 - 2 * red) * (p[2] - 128), b = p[0] + (2 - 2 * blue) * (p[1] - 128);
            double g = (p[0] - red * r - blue * b) / (1 - red - blue);
            return new[] { r, g, b }.Select(v => (byte)Math.Clamp(Math.Round(v), 0, 255));
        })];
    }

    [Fact]
    public void Old_style_lzw_is_read()
    {
        // The codes start with their lowest bit: clear, the four samples, end.
        int[] codes = [256, 10, 200, 30, 40, 257];
        byte[] packed = new byte[7];
        for (int bit = 0; bit < codes.Length * 9; bit++) packed[bit / 8] |= (byte)((codes[bit / 9] >> (bit % 9) & 1) << (bit % 8));
        TiffPart part = TiffPart.Picture(4, 1, 8, 1, Black, packed).Set(259, Short, 5);
        Assert.Equal(Grey([10, 200, 30, 40]), Decode(TiffFiles.Build(part)).Pixels);
    }

    [Fact]
    public void A_file_without_the_optional_tags_is_read()
    {
        // No RowsPerStrip, and StripByteCounts is missing: one strip with the whole picture.
        TiffPart part = TiffPart.Picture(3, 2, 8, 1, Black, [1, 2, 3, 4, 5, 6]).Set(278, Long);
        Assert.Equal(Grey([1, 2, 3, 4, 5, 6]), Decode(TiffFiles.Build(part)).Pixels);
        Assert.Equal(Grey([1, 2, 3, 4, 5, 6]), Decode(TiffFiles.Build(part.Set(278, Long, uint.MaxValue))).Pixels);
        Assert.Equal(Grey([1, 2, 3, 4, 5, 6]), Decode(TiffFiles.Build(part.Set(279, Long, 0))).Pixels);
        // One bit per sample, no compression.
        TiffPart fax = TiffPart.Picture(8, 1, 1, 1, Black, [0b1010_0000]).Set(258, Short).Set(259, Short).Set(277, Short);
        Assert.Equal(Grey([255, 0, 255, 0, 0, 0, 0, 0]), Decode(TiffFiles.Build(fax)).Pixels);
        // A tag with nonsense that the picture does not need: a resolution of 0/0 far outside, and one of an unknown type.
        part.Set(282, Rational, 0, 0).Set(50000, 99, 7).Set(279, Long);
        part = TiffPart.Picture(3, 2, 8, 1, Black, [1, 2, 3, 4, 5, 6]).Set(282, Rational, 0, 0).Set(50000, 99, 7);
        Assert.Equal(Grey([1, 2, 3, 4, 5, 6]), Decode(TiffFiles.Build(part)).Pixels);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void A_tiff_that_mige_wrote_comes_back(int depth)
    {
        ushort[] samples = Random(41 * 29 * 3, depth);
        foreach (RgbColorSpace space in Enum.GetValues<RgbColorSpace>())
        {
            var image = (depth == 16 ? new DecodedImage(41, 29, samples) : new DecodedImage(41, 29, [.. samples.Select(s => (byte)s)])) with { ColorSpace = space };
            byte[] file = new TiffImageEncoder().Encode(image, new EncodeOptions());
            TaggedInputTests.AssertSame(image, Decode(file, depth, wanted: null));
            TaggedInputTests.AssertSame(image, Decode(file, depth, space));
        }

        Assert.Empty(_notes);
    }

    // The mark of a Canon CR2 is where mige, and others, put the first pixel.
    [Fact]
    public void A_picture_whose_first_pixel_looks_like_a_CR2_is_no_camera_raw()
    {
        var image = new DecodedImage(2, 1, [(byte)'C', (byte)'R', 2, 0, 0, 0]);
        TaggedInputTests.AssertSame(image, Decode(new TiffImageEncoder().Encode(image, new EncodeOptions())));
    }

    // ---- Colour ----

    [Theory]
    [InlineData(8, RgbColorSpace.DisplayP3)]
    [InlineData(16, RgbColorSpace.DisplayP3)]
    [InlineData(8, RgbColorSpace.AdobeRgb)]
    [InlineData(16, RgbColorSpace.AdobeRgb)]
    public void A_profile_gives_the_numbers_of_the_same_png(int depth, RgbColorSpace space)
    {
        ushort[] samples = Random(31 * 17 * 3, depth);
        var image = (depth == 16 ? new DecodedImage(31, 17, samples) : new DecodedImage(31, 17, [.. samples.Select(s => (byte)s)])) with { ColorSpace = space };
        byte[] png = new PngImageEncoder().Encode(image, new EncodeOptions(BitDepth: depth));
        byte[] tiff = TiffFiles.Compressed(31, 17, 3, depth, samples, Compression.LZW, Photometric.RGB, mode: "wb", predict: true, more: file =>
        {
            byte[] icc = IccProfile.For(space);
            file.SetField(TiffTag.ICCPROFILE, icc.Length, icc);
        });

        foreach (RgbColorSpace? wanted in new RgbColorSpace?[] { RgbColorSpace.Srgb, RgbColorSpace.Rec2020, null })
        {
            var context = new DecodeContext(null, depth, wanted);
            DecodedImage expected = new CommonImageDecoder().Decode(new MemoryStream(png), context);
            TaggedInputTests.AssertSame(expected, Decode(tiff, depth, wanted));
        }

        Assert.NotEqual(Decode(tiff, depth, null).ToString(), Decode(tiff, depth).ToString());
        Assert.Empty(_notes);
    }

    [Fact]
    public void Sixteen_bits_are_reduced_after_the_colour_conversion()
    {
        ushort[] samples = Random(900, 16);
        var image = new DecodedImage(30, 10, samples) { ColorSpace = RgbColorSpace.ProPhotoRgb };
        byte[] file = new TiffImageEncoder().Encode(image, new EncodeOptions());

        ushort[] converted = ColorConversion.Convert(image, ColorConversion.Skia(RgbColorSpace.ProPhotoRgb), RgbColorSpace.Srgb).Pixels16;
        Assert.Equal(converted.Select(v => Scale(v, 65535)), Decode(file).Pixels);
    }

    [Fact]
    public void A_profile_that_cannot_be_used_gives_one_note()
    {
        byte[] good = IccProfile.For(RgbColorSpace.DisplayP3);
        TiffPart Part(byte[] icc) => TiffPart.Picture(2, 1, 8, 3, Rgb, [1, 2, 3, 60, 160, 70]).Set(Icc, icc);
        byte[] cmyk = [.. good[..16], .. "CMYK"u8, .. good[20..]];
        // The last one is longer than the file.
        byte[] cut = TiffFiles.Build(Part(good));
        int length = Enumerable.Range(0, cut.Length - 12).Last(i => cut.AsSpan(i).StartsWith((ReadOnlySpan<byte>)[0x73, 0x87, 7, 0]));
        cut[length + 6] = 8;

        foreach (var (file, reason) in new[]
        {
            (TiffFiles.Build(Part(good[..200])), "damaged"), (TiffFiles.Build(Part([1])), "damaged"), (TiffFiles.Build(Part(cmyk)), "CMYK"),
            (TiffFiles.Build(Part(TaggedInputTests.Icc("GRAY", TaggedInputTests.Table(256, v => v * v)))), "does not fit"), (cut, "damaged"),
        })
        {
            foreach (RgbColorSpace? wanted in new RgbColorSpace?[] { RgbColorSpace.Srgb, RgbColorSpace.DisplayP3, null })
            {
                DecodedImage image = Decode(file, 8, wanted);
                Assert.Equal([1, 2, 3, 60, 160, 70], image.Pixels);
                Assert.Equal((RgbColorSpace.Srgb, true), (image.ColorSpace, image.ColorSpaceNoted));
                string note = Assert.Single(_notes);
                Assert.StartsWith("Tiff decoder: scan.tif: colour profile not used: ", note);
                Assert.Contains(reason, note);
                _notes.Clear();
            }
        }

        new TiffImageDecoder().Decode(new MemoryStream(cut)); // nobody listens
    }

    [Fact]
    public void A_profile_for_grey_works_as_in_a_png()
    {
        byte[] ramp = [.. Enumerable.Range(0, 256).Select(v => (byte)v)];
        byte[] icc = TaggedInputTests.Icc("GRAY", [.. "curv"u8, 0, 0, 0, 0, 0, 0, 0, 1, 2, 0x33, 0, 0]); // gamma 2.2
        byte[] png = TaggedInputTests.Png(0, 8, [0, .. ramp], 256, 1, TaggedInputTests.Iccp(icc));
        byte[] tiff = TiffFiles.Build(TiffPart.Picture(256, 1, 8, 1, Black, ramp).Set(Icc, icc));

        DecodedImage image = Decode(tiff);
        TaggedInputTests.AssertSame(new CommonImageDecoder().Decode(new MemoryStream(png)), image);
        Assert.NotEqual(Grey(ramp), image.Pixels);
        Assert.Empty(_notes);
    }

    // ---- Orientation, extra samples, pages ----

    [Theory]
    [InlineData(1), InlineData(2), InlineData(3), InlineData(4), InlineData(5), InlineData(6), InlineData(7), InlineData(8), InlineData(0), InlineData(9)]
    public void A_turned_picture_is_put_upright(int orientation)
    {
        byte[] pixels = [.. Enumerable.Range(1, 18).Select(v => (byte)(v * 10))];
        DecodedImage upright = ExifOrientationTests.Turned(new DecodedImage(3, 2, pixels), orientation is 0 or 9 ? 1 : orientation);

        DecodedImage image = Decode(TiffFiles.Build(TiffPart.Picture(3, 2, 8, 3, Rgb, pixels).Set(Orientation, Short, orientation)));
        TaggedInputTests.AssertSame(upright, image);

        byte[] deep = TiffFiles.Pack(16, pixels.Select(v => (ushort)(v * 257)), big: false);
        image = Decode(TiffFiles.Build(TiffPart.Picture(3, 2, 16, 3, Rgb, deep).Set(Orientation, Short, orientation)), 16);
        Assert.Equal((upright.Width, upright.Height), (image.Width, image.Height));
        Assert.Equal(upright.Pixels.Select(v => (ushort)(v * 257)), image.Pixels16);
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(8, true)]
    [InlineData(16, false)]
    [InlineData(16, true)]
    public void Extra_samples_are_dropped(int bits, bool planar)
    {
        // R, G, B, something, alpha: full, half, none, and a colour that is more than its alpha.
        int max = (1 << bits) - 1, half = max / 2 + 1;
        ushort[] samples = [.. new[] { 10, 20, max, 9, max, 10, 20, half, 9, half, 10, 20, 30, 9, 0, max, 20, 30, 9, 40 }.Select(v => (ushort)v)];
        IEnumerable<ushort>[] parts = planar ? [.. Enumerable.Range(0, 5).Select(c => samples.Where((_, i) => i % 5 == c))] : [samples];
        TiffPart part = TiffPart.Picture(4, 1, bits, 5, Rgb, [.. parts.Select(p => TiffFiles.Pack(bits, p, big: false))]);
        part.Set(278, Long, 1).Set(Planar, Short, planar ? 2 : 1);

        ushort[] stored = [.. samples.Where((_, i) => i % 5 < 3)];
        AssertPixels(stored, bits, Decode(TiffFiles.Build(part), 16)); // no word about them
        AssertPixels(stored, bits, Decode(TiffFiles.Build(part.Set(ExtraSamples, Short, 0, 2)), 16)); // alpha, not multiplied

        ushort Divided(int colour, int alpha) => (ushort)Math.Min(max, Math.Round(colour * (double)max / alpha, MidpointRounding.AwayFromZero));
        ushort[] expected = [10, 20, (ushort)max, Divided(10, half), Divided(20, half), (ushort)max, 0, 0, 0, (ushort)max, Divided(20, 40), Divided(30, 40)];
        AssertPixels(expected, bits, Decode(TiffFiles.Build(part.Set(ExtraSamples, Short, 0, 1)), 16));
    }

    [Fact]
    public void Extra_samples_of_a_grey_picture_are_dropped()
    {
        TiffPart part = TiffPart.Picture(3, 1, 8, 2, Black, [50, 100, 50, 0, 50, 255]);
        Assert.Equal(Grey([50, 50, 50]), Decode(TiffFiles.Build(part)).Pixels);
        Assert.Equal(Grey([128, 0, 50]), Decode(TiffFiles.Build(part.Set(ExtraSamples, Short, 1))).Pixels);
        part.Set(262, Short, White);
        Assert.Equal(Grey([127, 0, 205]), Decode(TiffFiles.Build(part)).Pixels);
    }

    private static TiffPart Flat(byte grey, int width = 2) => TiffPart.Picture(width, 1, 8, 1, Black, [.. Enumerable.Repeat(grey, width)]);

    private List<(int Index, int Count, DecodedImage Image)> DecodeAll(byte[] file)
    {
        var images = new List<(int Index, int Count, DecodedImage Image)>();
        int count = new TiffImageDecoder(_notes.Add).DecodeAll(new MemoryStream(file), new DecodeContext("scan.tif"), (i, n, image) => images.Add((i, n, image)));
        Assert.Equal(count, images.Count);
        return images;
    }

    [Fact]
    public void Small_copies_and_masks_are_passed_over()
    {
        byte[] file = TiffFiles.Build(
            Flat(1).Set(Subfile, Long, 1), Flat(2).Set(Subfile, Long, 4), Flat(3).Set(OldSubfile, Short, 2), Flat(4).Set(262, Short, Mask),
            Flat(5, 7), Flat(6).Set(Subfile, Long, 2), Flat(7).Set(Subfile, Long, 1), Flat(8).Set(OldSubfile, Short, 3));

        DecodedImage image = Decode(file);
        Assert.Equal(7, image.Width);
        Assert.Equal(5, image.Pixels[0]);
        Assert.Equal("Tiff decoder: scan.tif: the file holds 3 images; converted the first one", Assert.Single(_notes));

        _notes.Clear();
        Assert.Equal([(1, 3, 5), (2, 3, 6), (3, 3, 8)], DecodeAll(file).Select(i => (i.Index, i.Count, (int)i.Image.Pixels[0])));
        Assert.Empty(_notes);
        Assert.Equal((1, 1), DecodeAll(TiffFiles.Build(Flat(1).Set(Subfile, Long, 1), Flat(9))).Select(i => (i.Index, i.Count)).Single());
    }

    [Fact]
    public void All_images_are_checked_before_the_first_is_given()
    {
        byte[] file = TiffFiles.Build(Flat(1), Flat(2).Set(259, Short, 50000));
        var seen = new List<int>();
        var ex = Assert.Throws<MigeConversionException>(() =>
            new TiffImageDecoder().DecodeAll(new MemoryStream(file), new DecodeContext(), (i, _, _) => seen.Add(i)));
        Assert.Contains("compression 50000", ex.Message);
        Assert.Contains("image 2", ex.Message);
        Assert.Empty(seen);
        Assert.Equal(1, Decode(file).Pixels[0]); // the first one alone is good
    }

    [Fact]
    public void All_images_get_numbers_only_when_there_are_several()
    {
        var (decoders, encoders) = Registries();
        var converter = new ImageConverter(decoders, encoders);
        string one = Write("one.tif", TiffFiles.Build(Flat(1))), two = Write("two.tif", TiffFiles.Build(Flat(1), Flat(2)));
        Assert.Equal([Path.Combine(_folder, "a.png")], converter.ConvertAll(one, Path.Combine(_folder, "a.png")));
        Assert.Equal([Path.Combine(_folder, "b-1.png"), Path.Combine(_folder, "b-2.png")], converter.ConvertAll(two, Path.Combine(_folder, "b.png")));
    }

    // ---- What is refused ----

    public static TheoryData<int, int, int, string[]> OtherInks => new()
    {
        { Separated, 8, 4, ["CMYK"] }, { 8, 8, 3, ["CIELab"] }, { 9, 8, 3, ["ICCLab"] }, { 10, 8, 3, ["ITULab"] },
        { 32844, 16, 1, ["LogL"] }, { 32845, 16, 3, ["LogLuv"] }, { 777, 8, 3, ["photometric interpretation 777"] },
        { Cfa, 16, 1, ["camera RAW"] }, { LinearRaw, 16, 3, ["camera RAW"] },
        { Black, 3, 1, ["3 bits"] }, { Black, 12, 1, ["12 bits"] }, { Black, 32, 1, ["32 bits"] }, { Rgb, 4, 3, ["4 bits"] },
        { Rgb, 32, 3, ["32 bits"] }, { Palette, 16, 1, ["16 bits"] }, { YCbCr, 16, 3, ["16 bits"] },
        { Rgb, 8, 2, ["2 samples"] }, { YCbCr, 8, 2, ["2 samples"] },
    };

    [Theory, MemberData(nameof(OtherInks))]
    public void Other_kinds_are_refused_by_name(int photometric, int bits, int channels, string[] words) =>
        AssertRefused(TiffFiles.Build(TiffPart.Picture(2, 2, bits, channels, photometric, new byte[64])), words);

    [Fact]
    public void Other_tags_are_refused_by_name()
    {
        TiffPart Part() => TiffPart.Picture(2, 2, 8, 3, Rgb, new byte[64]);
        void Refused(TiffPart part, params string[] words) => AssertRefused(TiffFiles.Build(part), words);

        Refused(Part().Set(258, Short, 8, 8, 16), "different depths");
        Refused(Part().Set(262, Short), "photometric interpretation");
        Refused(Part().Set(262, Short, Separated).Set(332, Short, 2), "inks");
        Refused(Part().Set(SampleFormat, Short, 2, 2, 2), "signed");
        Refused(Part().Set(SampleFormat, Short, 3), "floating point");
        Refused(Part().Set(SampleFormat, Short, 1, 3, 1), "floating point");
        Refused(Part().Set(SampleFormat, Short, 5, 5, 5), "sample format 5");
        Refused(Part().Set(Planar, Short, 3), "planar configuration 3");
        foreach (var (code, name) in new[] { (2, ""), (6, "old-style JPEG"), (34712, "JPEG 2000"), (34887, "LERC"), (50000, "Zstandard"), (50001, "WebP"), (50002, "JPEG XL"), (61000, "") })
        {
            Refused(Part().Set(259, Short, code), $"compression {code}", name);
        }

        Refused(Part().Set(259, Short, 5).Set(317, Short, 3), "predictor 3");
        Refused(TiffPart.Picture(2, 2, 4, 1, Black, new byte[4]).Set(259, Short, 5).Set(317, Short, 2), "predictor", "4 bits");
        Refused(TiffPart.Picture(2, 2, 16, 1, Black, new byte[8]).Set(259, Short, 7), "JPEG", "16 bits");
        // Without a JPEG only YCbCr with all its samples is read; 2x2 is what it means when the tag is missing.
        Refused(Part().Set(262, Short, YCbCr), "YCbCr", "subsampl");
        Refused(Part().Set(262, Short, YCbCr).Set(530, Short, 2, 1), "YCbCr", "subsampl");
        Refused(TiffPart.Picture(2, 2, 8, 1, Black, new byte[4]).Set(259, Short, 4), "fax", "1 bit");
    }

    [Theory]
    [InlineData("cfa")]
    [InlineData("linear")]
    [InlineData("cr2")]
    [InlineData("reduced")]
    [InlineData("later")]
    public void A_camera_raw_without_a_name_is_refused_and_not_its_preview(string kind)
    {
        TiffPart Preview(params TiffPart[] subs)
        {
            var preview = new TiffPart(new byte[12]) { SubIfds = subs };
            foreach (var (tag, value) in TiffPart.Picture(2, 2, 8, 3, Rgb, new byte[12]).Tags) preview.Tags.Add(tag, value);
            return preview;
        }

        TiffPart Raw(int photometric) => TiffPart.Picture(4, 4, 16, 1, photometric, new byte[32]).Set(259, Short, 34713);
        byte[] file = kind switch
        {
            // Nikon and Sony: the sensor data is in a SubIFD, beside a larger preview.
            "cfa" => TiffFiles.Build(Preview(Preview().Set(Subfile, Long, 1), Raw(Cfa))),
            "linear" => TiffFiles.Build(Preview(Raw(LinearRaw))),
            "later" => TiffFiles.Build(Preview(), Raw(Cfa)),
            "reduced" => TiffFiles.Build(Preview().Set(Subfile, Long, 1)),
            // Canon: a mark after the header, and the first IFD right behind it.
            _ => Cr2(),
        };
        AssertRefused(file, "camera RAW");
        var ex = Assert.Throws<MigeConversionException>(() => DecodeAll(file));
        Assert.Contains("camera RAW", ex.Message);

        string path = Write("photo", file); // no extension
        var (decoders, encoders) = Registries();
        ex = Assert.Throws<MigeConversionException>(() => new ImageConverter(decoders, encoders).Convert(path, Path.Combine(_folder, "x.png")));
        Assert.Contains("camera RAW", ex.Message);
        Assert.False(File.Exists(Path.Combine(_folder, "x.png")));
    }

    private static byte[] Cr2()
    {
        byte[] plain = TiffFiles.Build(Flat(1).Set(273, Long, 8));
        int ifd = BitConverter.ToInt32(plain, 4);
        // The entries hold all their values, so the IFD can move.
        return [.. "II*\0"u8, 16, 0, 0, 0, .. "CR"u8, 2, 0, 0, 0, 0, 0, .. plain[ifd..]];
    }

    // ---- Damage ----

    [Fact]
    public void A_header_that_asks_for_a_huge_picture_fails_at_once()
    {
        TiffPart Huge(int compression, int bits, int channels, int photometric, long width = 60000, long height = 60000) =>
            TiffPart.Picture(1, 1, bits, channels, photometric, new byte[100]).Set(256, Long, width).Set(257, Long, height)
                .Set(278, Long, height).Set(259, Short, compression);
        long before = GC.GetAllocatedBytesForCurrentThread();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        foreach (int compression in new[] { 1, 5, 7, 8, 32773, 32946 })
        {
            AssertRefused(TiffFiles.Build(Huge(compression, 8, 3, Rgb)), Damaged);
            AssertRefused(TiffFiles.Build(Huge(compression, 16, 3, Rgb)), compression == 7 ? "16 bits" : Damaged);
            AssertRefused(TiffFiles.Build(Huge(compression, 8, 1, Black, uint.MaxValue, uint.MaxValue)));
            AssertRefused(TiffFiles.Build(Huge(compression, 8, 1, Black, 0)), Damaged);
            // As many strips as rows, and a tile that is larger than all memory.
            AssertRefused(TiffFiles.Build(Huge(compression, 8, 3, Rgb).Set(278, Long, 1)), Damaged);
            AssertRefused(TiffFiles.Build(Huge(compression, 8, 3, Rgb).Set(278, Long, 0)), Damaged);
            AssertRefused(TiffFiles.Build(Huge(compression, 8, 3, Rgb, 10, 10).Set(322, Long, 1 << 30).Set(323, Long, 1 << 30)), Damaged);
            AssertRefused(TiffFiles.Build(Huge(compression, 8, 3, Rgb, 10, 10).Set(322, Long, 0).Set(323, Long, 16)), Damaged);
            AssertRefused(TiffFiles.Build(Huge(compression, 8, 3, Rgb, 10, 10).Set(279, Long, int.MaxValue)), Damaged);
        }

        AssertRefused(TiffFiles.Build(Huge(4, 1, 1, White)), Damaged);
        AssertRefused(TiffFiles.Build(Huge(4, 1, 1, White, 2_000_000_000, 1)));
        // An IFD, a tag and a list of images that go on for ever.
        AssertRefused([.. "II+\0"u8, 8, 0, 0, 0, 16, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0x7F, .. new byte[50]], Damaged);
        AssertRefused(TiffFiles.Build(Flat(1).Set(259, Short, 5).Set(JpegTables, Undefined, 1)).Replace([91, 1, 7, 0, 1, 0, 0, 0], [91, 1, 7, 0, 255, 255, 255, 127]), Damaged);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 5);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 50_000_000);
    }

    private const ushort JpegTables = 347;

    /// <summary>Little-endian IFDs with these entries behind a header and <paramref name="data"/>, which starts at 8.</summary>
    private static byte[] Chain(byte[] data, int count, params (int Tag, int Type, int Count, int Value)[] entries)
    {
        var file = new MemoryStream();
        var writer = new BinaryWriter(file);
        int first = 8 + data.Length, size = 6 + 12 * entries.Length;
        writer.Write("II*\0"u8);
        writer.Write(first);
        writer.Write(data);
        for (int i = 0; i < count; i++)
        {
            writer.Write((ushort)entries.Length);
            foreach (var (tag, type, values, value) in entries)
            {
                writer.Write((ushort)tag);
                writer.Write((ushort)type);
                writer.Write(values);
                writer.Write(value);
            }

            writer.Write(i == count - 1 ? 0 : first + (i + 1) * size);
        }

        return file.ToArray();
    }

    /// <summary>The limits are generous, for a slow machine: the decoder needs a small part of them.</summary>
    private static void AssertCheap(Action action)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var watch = System.Diagnostics.Stopwatch.StartNew();
        action();
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 60_000_000);
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 5);
    }

    [Fact]
    public void Many_images_that_share_long_values_are_read_quickly()
    {
        const int million = 1_000_000;
        // One black pixel. Each tag that is not needed as a whole has a million values, all of them 0.
        (int, int, int, int)[] entries =
        [
            (254, 1, million, 8), (255, 1, million, 8), (256, 4, 1, 1), (257, 4, 1, 1), (258, 3, 1, 8), (259, 3, 1, 1), (262, 1, million, 8),
            (273, 4, 1, 8), (274, 1, million, 8), (277, 3, 1, 1), (279, 4, 1, 1), (330, 1, million, 8), (338, 1, million, 8),
        ];
        byte[] file = Chain(new byte[million], 200, entries);
        AssertCheap(() => Assert.Equal([255, 255, 255], Decode(file).Pixels)); // 0 in tag 262 is "white is zero"
        AssertCheap(() => Assert.Equal(200, DecodeAll(file).Count));

        // As many depths as the picture has samples are needed, and no more.
        entries[4] = (258, 1, million, 8);
        AssertCheap(() => AssertRefused(Chain(new byte[million], 200, entries), "0 bits"));
    }

    [Fact]
    public void Directories_that_overlap_are_refused()
    {
        const int count = 40, entries = 65535;
        byte[] file = new byte[8 + 12 * count + 2 + 12 * entries + 4];
        "II*\0\u0008\0\0\0"u8.CopyTo(file);
        for (int i = 0; i < entries + count; i++)
        {
            int at = 10 + 12 * i;
            // The tag. 50706 would make it a DNG.
            if (at + 2 <= file.Length && i != 50706) BitConverter.TryWriteBytes(file.AsSpan(at), (ushort)i);
        }

        // Each directory starts in the last two bytes of an entry of the one before.
        for (int i = 0; i < count; i++)
        {
            BitConverter.TryWriteBytes(file.AsSpan(8 + 12 * i), (ushort)entries);
            BitConverter.TryWriteBytes(file.AsSpan(10 + 12 * i + 12 * entries), i == count - 1 ? 0 : 8 + 12 * (i + 1));
        }

        AssertCheap(() => AssertRefused(file, Damaged));
        AssertCheap(() => Assert.Contains("overlap", Assert.Throws<MigeConversionException>(() => DecodeAll(file)).Message));
    }

    [Fact]
    public void A_list_of_very_many_images_ends()
    {
        byte[] file = TiffFiles.Build(Flat(5));
        int at = file.Length;
        // Behind the picture, 100,000 empty directories.
        file = [.. file, .. Enumerable.Range(1, 100_000).SelectMany(i => (byte[])[0, 0, .. BitConverter.GetBytes(i == 100_000 ? 0 : at + 6 * i)])];
        BitConverter.GetBytes(at).CopyTo(file, at - 4);
        Assert.Equal(Grey([5, 5]), Decode(file).Pixels);
        Assert.Contains("more than 65535 images", Assert.Single(_notes));
        Assert.Contains("more than 65535 images", Assert.Throws<MigeConversionException>(() => DecodeAll(file)).Message);
    }

    public static TheoryData<string, uint, string> BadLinks => new()
    {
        { "after the end", 99999999, "not complete" }, { "to itself", 0, "no end" }, { "to the second", 1, "no end" }, { "to the header", 4, "" },
    };

    [Theory, MemberData(nameof(BadLinks))]
    public void A_bad_link_ends_the_list_after_a_full_image(string kind, uint link, string reason)
    {
        byte[] Linked(params TiffPart[] parts)
        {
            byte[] file = TiffFiles.Build(parts);
            int first = BitConverter.ToInt32(file, 4);
            uint second = BitConverter.ToUInt32(file, first + 2 + 12 * BitConverter.ToUInt16(file, first));
            BitConverter.GetBytes(link == 0 ? (uint)first : link == 1 && second != 0 ? second : link).CopyTo(file, file.Length - 4);
            return file;
        }

        byte[] three = Linked(Flat(1), Flat(2), Flat(3));
        Assert.Equal(Grey([1, 1]), Decode(three).Pixels);
        string note = Assert.Single(_notes);
        Assert.StartsWith("Tiff decoder: scan.tif: ", note);
        Assert.Contains("converted the first one", note);
        Assert.Contains(reason, note);
        Assert.Contains(Damaged, Assert.Throws<MigeConversionException>(() => DecodeAll(three)).Message);
        _notes.Clear();

        Assert.Equal(Grey([9, 9]), Decode(Linked(Flat(1).Set(Subfile, Long, 1), Flat(9))).Pixels);
        AssertRefused(Linked(Flat(1), Flat(2).Set(262, Short, Cfa)), "camera RAW"); // also with a list that is damaged
        if (kind != "to the header") AssertRefused(Linked(Flat(1).Set(Subfile, Long, 1), Flat(2).Set(Subfile, Long, 1)), Damaged);
    }

    // ---- Oddities of good files ----

    private static TiffPart Packed(int compression, int bits, int channels, int photometric, int tile = 0)
    {
        const int width = 24, height = 20, rows = 8;
        ushort[] samples = bits == 1 ? [.. Enumerable.Range(0, width * height).Select(i => (ushort)(i / 5 % 2))] : Smooth(width, height, channels);
        byte[] file = TiffFiles.Compressed(width, height, channels, bits, samples, (Compression)compression, (Photometric)photometric, tile: tile, rowsPerStrip: rows);
        using var tiff = Tiff.ClientOpen("test", "r", new MemoryStream(file), new TiffStream());
        byte[][] units = [.. Enumerable.Range(0, tile > 0 ? tiff.NumberOfTiles() : tiff.NumberOfStrips()).Select(i =>
        {
            byte[] unit = new byte[tile > 0 ? tiff.RawTileSize(i) : tiff.RawStripSize(i)];
            Assert.Equal(unit.Length, tile > 0 ? tiff.ReadRawTile(i, unit, 0, unit.Length) : tiff.ReadRawStrip(i, unit, 0, unit.Length));
            return unit;
        })];
        TiffPart part = TiffPart.Picture(width, height, bits, channels, photometric, units).Set(259, Short, compression).Set(278, Long, rows);
        if (tile > 0) part.Set(278, Long).Set(322, Long, tile).Set(323, Long, tile);
        if (compression == 7) part.Set(JpegTables, tiff.GetField(TiffTag.JPEGTABLES)[1].GetBytes());
        return part;
    }

    public static TheoryData<int, int, ushort, long[]> Oddities()
    {
        var data = new TheoryData<int, int, ushort, long[]>();
        foreach (int compression in new[] { 3, 4, 5, 7, 8, 32773 })
        {
            if (compression is not (5 or 8)) data.Add(compression, Short, 317, [1]); // Predictor
            else data.Add(compression, Long, 317, [1]);
            if (compression != 3) data.Add(compression, Long, 292, [0]); // T4Options
            if (compression != 4) data.Add(compression, Long, 293, [0]); // T6Options
            if (compression != 7) data.Add(compression, Undefined, JpegTables, [1, 2, 3, 4, 5, 6]);
            data.Add(compression, Short, ColorMap, [1, 2, 3, 4, 5]);
            data.Add(compression, Long, Planar, [1]);
            data.Add(compression, Long, 266, [1]); // FillOrder
            data.Add(compression, Short, 530, [2, 2]);
            data.Add(compression, 0, 273, []);
            data.Add(compression, Short, 258, compression is 3 or 4 ? [1, 1] : [8, 8, 8, 8]);
        }

        return data;
    }

    [Theory, MemberData(nameof(Oddities))]
    public void A_tag_that_the_picture_does_not_need_does_no_harm(int compression, int type, ushort tag, long[] values)
    {
        bool fax = compression is 3 or 4;
        TiffPart Part() => Packed(compression, fax ? 1 : 8, fax ? 1 : 3, fax ? White : Rgb);
        byte[] expected = fax ? Grey(Enumerable.Range(0, 480).Select(i => (byte)(i / 5 % 2 == 1 ? 0 : 255))) : [.. Smooth(24, 20, 3).Select(s => (byte)s)];
        DecodedImage plain = Decode(TiffFiles.Build(Part()));
        if (compression == 7) Assert.InRange(expected.Zip(plain.Pixels, (e, a) => Math.Abs(e - a)).Max(), 0, 12);
        else Assert.Equal(expected, plain.Pixels);

        TiffPart part = Part();
        if (tag == 273) part = part.With([1, 2, 3, 4]); // one strip more than the picture needs
        else part.Set(tag, (ushort)type, values);
        TaggedInputTests.AssertSame(plain, Decode(TiffFiles.Build(part)));
        Assert.Empty(_notes);
    }

    /// <summary>A file with nothing but zeros between its start and its end, which are the only parts in memory.</summary>
    private sealed class SparseStream(byte[] start, long endAt, byte[] end) : Stream
    {
        public override long Position { get; set; }
        public override long Length => endAt + end.Length;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;

        public override int Read(byte[] buffer, int offset, int count)
        {
            count = (int)Math.Min(count, Length - Position);
            for (int i = 0; i < count; i++, Position++)
            {
                buffer[offset + i] = Position < start.Length ? start[Position] : Position >= endAt ? end[Position - endAt] : (byte)0;
            }

            return Math.Max(count, 0);
        }

        public override long Seek(long offset, SeekOrigin origin) =>
            Position = offset + (origin == SeekOrigin.Begin ? 0 : origin == SeekOrigin.Current ? Position : Length);

        public override void Flush() => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    [Theory]
    [InlineData(4, 0)]
    [InlineData(4, 16)]
    [InlineData(5, 0)]
    [InlineData(5, 16)]
    [InlineData(7, 0)]
    [InlineData(7, 16)]
    [InlineData(8, 0)]
    [InlineData(8, 16)]
    public void Data_after_the_first_5_gigabytes_is_read(int compression, int tile)
    {
        const long far = 5L << 30;
        bool fax = compression == 4;
        TiffPart part = Packed(compression, fax ? 1 : 8, fax ? 1 : 3, fax ? White : Rgb, tile);
        DecodedImage expected = Decode(TiffFiles.Build(part));

        long next = far;
        long[] offsets = [.. part.Units.Select(unit => (next += unit.Length) - unit.Length)];
        part.Set((ushort)(tile > 0 ? 324 : 273), Long8, offsets);
        part.Set((ushort)(tile > 0 ? 325 : 279), Long8, [.. part.Units.Select(unit => (long)unit.Length)]);
        using var file = new SparseStream(TiffFiles.Build(false, true, part), far, [.. part.Units.SelectMany(unit => unit)]);
        TaggedInputTests.AssertSame(expected, new TiffImageDecoder().Decode(file));
    }

    [Theory]
    [InlineData(32773)]
    [InlineData(8)]
    public void Strips_that_share_much_data_are_refused_quickly(int compression)
    {
        // Each strip is one pixel, and says that it needs all of the data.
        const int count = 100_000;
        byte[] data = new byte[1_000_000];
        using (var packed = new MemoryStream(data))
        {
            // Good data for one pixel, and much behind it.
            if (compression == 32773) packed.Write([0, 77]);
            else using (var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionMode.Compress, leaveOpen: true)) zlib.WriteByte(77);
        }

        TiffPart part = TiffPart.Picture(1, count, 8, 1, Black, data).Set(259, Short, compression).Set(278, Long, 1);
        part.Set(273, Long, [.. Enumerable.Repeat(8L, count)]).Set(279, Long, [.. Enumerable.Repeat((long)data.Length, count)]);
        byte[] file = TiffFiles.Build(part);
        AssertCheap(() => AssertRefused(file, Damaged, "share"));
    }

    [Fact]
    public void The_most_that_strips_can_share_is_read_quickly()
    {
        // One pixel each, and 1000 bytes that say it.
        const int count = 200_000;
        byte[] data = new byte[1000];
        data[1] = 77;
        TiffPart part = TiffPart.Picture(1, count, 8, 1, Black, data).Set(259, Short, 32773).Set(278, Long, 1);
        part.Set(273, Long, [.. Enumerable.Repeat(8L, count)]).Set(279, Long, [.. Enumerable.Repeat(1000L, count)]);
        byte[] file = TiffFiles.Build(part);
        var watch = System.Diagnostics.Stopwatch.StartNew();
        Assert.All(Decode(file).Pixels, v => Assert.Equal(77, v));
        Assert.InRange(watch.Elapsed.TotalSeconds, 0, 10);
    }

    [Theory]
    [InlineData(64)]
    [InlineData(1024)] // the blank tile has 16 KB
    public void Blank_tiles_can_share_their_data(int tile)
    {
        const int across = 6;
        byte[] blank = [.. Enumerable.Repeat((byte[])[0x81, 200], tile * tile / 128).SelectMany(run => run)];
        byte[] other = [.. Enumerable.Range(0, tile * tile / 128).SelectMany(i => (byte[])[0x81, (byte)i])];
        TiffPart part = TiffPart.Picture(across * tile, across * tile, 8, 1, Black, blank, other).Set(259, Short, 32773).Set(278, Long);
        part.Set(322, Long, tile).Set(323, Long, tile);
        long[] offsets = [.. Enumerable.Repeat(8L, across * across)];
        offsets[8] = 8 + blank.Length; // the third of the second row
        part.Set(324, Long, offsets).Set(325, Long, [.. Enumerable.Repeat((long)blank.Length, offsets.Length)]);
        byte[] file = TiffFiles.Build(part);
        Assert.True(blank.Length * offsets.Length > file.Length);

        byte[] pixels = Decode(file).Pixels;
        int width = across * tile;
        for (int y = 0; y < width; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int inX = x - 2 * tile, inY = y - tile;
                bool isOther = inX >= 0 && inX < tile && inY >= 0 && inY < tile;
                int expected = isOther ? (byte)((inY * tile + inX) / 128) : 200;
                if (pixels[(y * width + x) * 3] != expected) Assert.Fail($"{x}, {y}: {pixels[(y * width + x) * 3]} instead of {expected}");
            }
        }
    }

    [Fact]
    public void A_predictor_of_another_type_is_still_used()
    {
        // 10, and then the differences; as codes of old-style LZW a file by hand would be long, so Deflate.
        using var packed = new MemoryStream();
        using (var zlib = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionMode.Compress, leaveOpen: true)) zlib.Write([10, 5, 5, 250]);
        TiffPart part = TiffPart.Picture(4, 1, 8, 1, Black, packed.ToArray()).Set(259, Short, 8).Set(317, Long, 2);
        Assert.Equal(Grey([10, 15, 20, 14]), Decode(TiffFiles.Build(part)).Pixels);
    }

    [Fact]
    public void Wrong_numbers_that_do_not_matter_are_put_right()
    {
        TiffPart Part() => TiffPart.Picture(3, 2, 8, 1, Black, [1, 2, 3, 4, 5, 6]);
        byte[] expected = Grey([1, 2, 3, 4, 5, 6]);
        Assert.Equal(expected, Decode(TiffFiles.Build(Part().Set(279, Long, 1_000_000))).Pixels); // the size of its data
        Assert.Equal(expected, Decode(TiffFiles.Build(Part().Set(278, Long, 0))).Pixels); // rows per strip
        AssertRefused(TiffFiles.Build(Part().Set(279, Long, 5)), Damaged);

        // No number of samples, but three depths.
        TiffPart rgb = TiffPart.Picture(2, 1, 8, 3, Rgb, [1, 2, 3, 4, 5, 6]).Set(277, Short);
        Assert.Equal([1, 2, 3, 4, 5, 6], Decode(TiffFiles.Build(rgb)).Pixels);
        AssertRefused(TiffFiles.Build(rgb.Set(258, Short, 8, 8, 16)), "different depths");
    }

    [Fact]
    public void A_packbits_run_past_the_end_of_the_strip_is_cut()
    {
        TiffPart Part(params byte[] data) => TiffPart.Picture(4, 1, 8, 1, Black, data).Set(259, Short, 32773);
        Assert.Equal(Grey([7, 7, 7, 7]), Decode(TiffFiles.Build(Part(0xFB, 7))).Pixels); // six times 7
        Assert.Equal(Grey([1, 2, 3, 4]), Decode(TiffFiles.Build(Part(5, 1, 2, 3, 4, 5, 6))).Pixels);
        AssertRefused(TiffFiles.Build(Part(0xFE, 7)), Damaged); // three times 7

        // A strip that is unpacked in pieces, with runs that go over the ends of rows and pieces.
        const int width = 5000, height = 4000;
        byte[] runs = [.. Enumerable.Range(0, width * height / 125).SelectMany(i => (byte[])[0x84, (byte)i])];
        DecodedImage large = Decode(TiffFiles.Build(TiffPart.Picture(width, height, 8, 1, Black, [1, 0, 0, .. runs]).Set(259, Short, 32773)));
        Assert.True(Enumerable.Range(2, width * height - 2).All(i => large.Pixels[i * 3] == (byte)((i - 2) / 125)));
    }

    [Fact]
    public void A_tif_that_is_no_tiff_always_gives_the_same_error()
    {
        var (decoders, encoders) = Registries();
        byte[] png = new PngImageEncoder().Encode(new DecodedImage(1, 1, [1, 2, 3]), new EncodeOptions());
        foreach (byte[] file in new[] { png, [], [.. "II"u8], [.. "II*\0"u8], new byte[100] })
        {
            foreach (string name in new[] { "a.tif", "a.TIFF" })
            {
                string path = Write(name, file);
                var ex = Assert.Throws<MigeConversionException>(() => new ImageConverter(decoders, encoders).Convert(path, Path.Combine(_folder, "x.png")));
                Assert.Equal("Tiff decoder: this is not a TIFF file", ex.Message);
            }
        }

        Assert.IsType<CommonImageDecoder>(decoders.Resolve(Write("png", png))); // the TIFF decoder does not take it
    }

    [Fact]
    public async Task A_folder_with_dngs_and_tiffs_is_converted_in_parallel()
    {
        var (decoders, encoders) = Registries();
        byte[] dng = SyntheticDng.LinearRaw(2, 2, [.. Enumerable.Repeat((ushort)30000, 12)]);
        var items = new List<BatchWorkItem>();
        for (int i = 0; i < 40; i++)
        {
            var (name, file) = (i % 4) switch
            {
                0 => ("a.dng", dng),
                1 => ("b.tif", dng),
                2 => ("c.tif", TiffFiles.Build(Flat((byte)i, 5))),
                _ => ("d.tiff", i % 8 == 3 ? TiffFiles.Build(Flat(1).Set(259, Short, 50000)) : TiffFiles.Build(Flat((byte)i, 5))),
            };
            Assert.Equal(i % 4 < 2 ? typeof(DngImageDecoder) : typeof(TiffImageDecoder), decoders.Resolve(Write($"{i}{name}", file))!.GetType());
            items.Add(new BatchWorkItem(Path.Combine(_folder, $"{i}{name}"), Path.Combine(_folder, $"{i}.png")));
        }

        BatchResult result = await new BatchConverter(decoders, encoders).ConvertBatchAsync(items, "png", maxDegreeOfParallelism: 8);
        Assert.Equal([3, 11, 19, 27, 35], result.Failures.Select(f => items.IndexOf(f.Item)).Order());
        for (int i = 0; i < 40; i++)
        {
            if (i % 8 == 3) continue;
            DecodedImage image = SkiaImageReader.DecodeToRgb24(File.OpenRead(items[i].OutputPath));
            Assert.Equal(i % 4 < 2 ? 2 : 5, image.Width);
            if (i % 4 >= 2) Assert.Equal(i, image.Pixels[0]);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_large_picture_in_one_strip_takes_no_third_copy(bool compressed)
    {
        const int width = 2000, height = 2000; // 24 MB
        ushort[] samples = Random(width * height * 3, 16);
        byte[] file = compressed
            ? TiffFiles.Compressed(width, height, 3, 16, samples, Compression.ADOBE_DEFLATE, Photometric.RGB, rowsPerStrip: height)
            : new TiffImageEncoder().Encode(new DecodedImage(width, height, samples), new EncodeOptions());
        AssertOneDecoder(file);
        long before = GC.GetAllocatedBytesForCurrentThread();
        DecodedImage image = new TiffImageDecoder().Decode(new MemoryStream(file), new DecodeContext(null, 16));
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(samples, image.Pixels16);
        // The result, and the strip as it is stored; an uncompressed one is read in pieces.
        Assert.InRange(allocated, 24_000_000, compressed ? 52_000_000 : 28_000_000);
    }

    private string Write(string name, byte[] bytes)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static (DecoderRegistry, EncoderRegistry) Registries()
    {
        var (decoders, encoders) = (new DecoderRegistry(), new EncoderRegistry());
        Program.RegisterBuiltIns(decoders, encoders, null, DngDecodeOptions.Default);
        return (decoders, encoders);
    }
}

/// <summary>Damaged TIFF files: an image or a clean error, and nothing on the console, which these tests replace.</summary>
[Collection(ConsoleCollection.Name)]
public sealed class DamagedTiffTests : IDisposable
{
    private readonly TextWriter _out = Console.Out, _error = Console.Error;
    private readonly StringWriter _console = new();

    public DamagedTiffTests()
    {
        Console.SetOut(_console);
        Console.SetError(_console);
    }

    public void Dispose()
    {
        Console.SetOut(_out);
        Console.SetError(_error);
    }

    public static TheoryData<string> Kinds => ["none", "lzw", "deflate", "packbits", "g3", "g4", "jpeg", "ycbcr", "tiles", "palette", "big"];

    private static byte[] File(string kind)
    {
        const int width = 24, height = 20;
        ushort[] Smooth(int channels, int max) => [.. Enumerable.Range(0, width * height * channels).Select(i => (ushort)(i / channels * (i / channels) / 500 % max))];
        byte[] Make(Compression compression, int channels, int bits, Photometric photometric, int tile = 0, string mode = "w", Action<Tiff>? more = null) =>
            TiffFiles.Compressed(width, height, channels, bits, Smooth(channels, 1 << Math.Min(bits, 8)), compression, photometric, false, tile, 8, mode, more: more);
        return kind switch
        {
            "none" => Make(Compression.NONE, 3, 16, Photometric.RGB),
            "lzw" => Make(Compression.LZW, 3, 8, Photometric.RGB, more: t => t.SetField(TiffTag.PREDICTOR, Predictor.HORIZONTAL)),
            "deflate" => Make(Compression.ADOBE_DEFLATE, 3, 16, Photometric.RGB, mode: "wb"),
            "packbits" => Make(Compression.PACKBITS, 1, 4, Photometric.MINISBLACK),
            "g3" => Make(Compression.CCITTFAX3, 1, 1, Photometric.MINISWHITE),
            "g4" => Make(Compression.CCITTFAX4, 1, 1, Photometric.MINISWHITE),
            "jpeg" => Make(Compression.JPEG, 3, 8, Photometric.RGB),
            "ycbcr" => Make(Compression.JPEG, 3, 8, Photometric.YCBCR, 16, more: t => t.SetField(TiffTag.JPEGCOLORMODE, JpegColorMode.RGB)),
            "tiles" => Make(Compression.DEFLATE, 4, 8, Photometric.RGB, 16),
            "palette" => Make(Compression.LZW, 1, 2, Photometric.PALETTE, more: t => t.SetField(TiffTag.COLORMAP, new ushort[4], new ushort[4], new ushort[4])),
            _ => Make(Compression.LZW, 3, 8, Photometric.RGB, mode: "w8"),
        };
    }

    private static DecodedImage? Try(byte[] file)
    {
        try
        {
            DecodedImage image = new TiffImageDecoder().Decode(new MemoryStream(file), new DecodeContext(null, 16));
            image.Validate();
            return image;
        }
        catch (MigeConversionException)
        {
            return null;
        }
    }

    [Theory, MemberData(nameof(Kinds))]
    public void A_cut_file_is_never_half_a_picture(string kind)
    {
        byte[] file = File(kind);
        DecodedImage whole = Try(file)!;
        Assert.NotNull(whole);
        for (int length = 0; length < file.Length; length++)
        {
            // Only bytes that no picture needs, such as the offset 0 of the next IFD, can be missing.
            if (Try(file[..length]) is { } image) TaggedInputTests.AssertSame(whole, image);
        }

        Assert.Empty(_console.ToString());
    }

    [Theory, MemberData(nameof(Kinds))]
    public void Data_that_ends_early_is_an_error(string kind)
    {
        // The size of the last strip or tile becomes smaller, as if a program had stopped writing.
        byte[] file = File(kind);
        DecodedImage whole = Try(file)!;
        Span<byte> entry = LastSize(file);
        bool big = file[0] == 'M';
        int size = big ? BinaryPrimitives.ReadInt32BigEndian(entry) : BinaryPrimitives.ReadInt32LittleEndian(entry);
        Assert.InRange(size, 9, file.Length);
        int kept = 0;
        for (int cut = 1; cut < size; cut++)
        {
            if (big) BinaryPrimitives.WriteInt32BigEndian(entry, cut);
            else BinaryPrimitives.WriteInt32LittleEndian(entry, cut);
            if (Try(file) is not { } image) continue;
            // Only what comes after the samples, such as a code for the end or a checksum, can be missing.
            TaggedInputTests.AssertSame(whole, image);
            Assert.InRange(cut, size - 8, size);
            kept++;
        }

        Assert.InRange(kept, 0, 8);
        Assert.Empty(_console.ToString());
    }

    /// <summary>The number in the file with the size of the last strip or tile. LibTiff.NET writes LONGs.</summary>
    private static Span<byte> LastSize(byte[] file)
    {
        bool big = file[0] == 'M', bigTiff = file[2] == 43;
        int slot = bigTiff ? 8 : 4, entrySize = 4 + 2 * slot;
        int ifd = At(bigTiff ? 8 : 4), entries = big ? file[ifd] << 8 | file[ifd + 1] : file[ifd] | file[ifd + 1] << 8;
        for (int i = 0; i < entries; i++)
        {
            int at = ifd + (bigTiff ? 8 : 2) + i * entrySize, tag = big ? file[at] << 8 | file[at + 1] : file[at] | file[at + 1] << 8;
            if (tag is not (279 or 325)) continue;
            int count = At(at + 4), type = file[at + (big ? 3 : 2)], width = type == TiffPart.Long8 ? 8 : 4;
            Assert.True(type is TiffPart.Long or TiffPart.Long8);
            return file.AsSpan((count * width > slot ? At(at + 4 + slot) : at + 4 + slot) + (count - 1) * width, 4);
        }

        throw new InvalidOperationException("no sizes");

        int At(int at) => big ? BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(at)) : BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at));
    }

    [Theory, MemberData(nameof(Kinds))]
    public void Random_changes_give_a_picture_or_an_error(string kind)
    {
        byte[] file = File(kind);
        var random = new Random(27);
        for (int i = 0; i < 200; i++)
        {
            byte[] changed = [.. file];
            for (int n = random.Next(1, 6); n > 0; n--) changed[random.Next(changed.Length)] = (byte)random.Next(256);
            Try(changed);
        }

        Assert.Empty(_console.ToString());
    }

    [Fact]
    public void Files_that_are_read_at_once_do_not_mix_their_messages()
    {
        byte[] good = File("lzw"), bad = File("g4");
        bad.AsSpan(8, 20).Fill(0); // its first strip
        DecodedImage expected = Try(good)!;
        Parallel.For(0, 400, new ParallelOptions { MaxDegreeOfParallelism = 8 }, i =>
        {
            DecodedImage? image = Try(i % 2 == 0 ? good : bad);
            if (i % 2 == 0) TaggedInputTests.AssertSame(expected, image!);
            else Assert.Null(image);
        });
        Assert.Empty(_console.ToString());
    }

    // Another part of the program can use LibTiff.NET too: its messages still go where they went.
    [Fact]
    public void Messages_that_are_not_from_the_decoder_are_passed_on()
    {
        Try(File("lzw"));
        Assert.Null(Tiff.ClientOpen("other", "r", new MemoryStream(new byte[20]), new TiffStream()));
        Assert.Contains("other", _console.ToString());
    }

    private sealed class HostHandler(TiffErrorHandler? next) : TiffErrorHandler
    {
        public override void ErrorHandler(Tiff tif, string method, string format, params object[] args) => next?.ErrorHandler(tif, method, format, args);
        public override void WarningHandler(Tiff tif, string method, string format, params object[] args) => next?.WarningHandler(tif, method, format, args);
        public override void ErrorHandlerExt(Tiff tif, object clientData, string method, string format, params object[] args) { }
        public override void WarningHandlerExt(Tiff tif, object clientData, string method, string format, params object[] args) { }
    }

    // This class runs alone, so no other test sees the handlers.
    [Fact]
    public void Without_its_messages_nothing_compressed_is_read()
    {
        byte[] good = File("lzw"), cut = File("lzw"), stored = File("none");
        Span<byte> size = LastSize(cut);
        BinaryPrimitives.WriteInt32LittleEndian(size, BinaryPrimitives.ReadInt32LittleEndian(size) / 2);
        DecodedImage expected = Try(good)!; // mige's handler is in place now
        TiffErrorHandler mige = Tiff.SetErrorHandler(new HostHandler(null));
        try
        {
            foreach (byte[] file in new[] { good, cut })
            {
                var ex = Assert.Throws<MigeConversionException>(() => new TiffImageDecoder().Decode(new MemoryStream(file)));
                Assert.Contains("error handler of LibTiff.NET", ex.Message);
            }

            Assert.NotNull(Try(stored)); // the library is not used for it

            // One that passes them on does no harm.
            Tiff.SetErrorHandler(new HostHandler(mige));
            TaggedInputTests.AssertSame(expected, Try(good)!);
            Assert.Null(Try(cut));
        }
        finally
        {
            Tiff.SetErrorHandler(mige);
        }

        TaggedInputTests.AssertSame(expected, Try(good)!);
        Assert.Empty(_console.ToString());
    }
}
