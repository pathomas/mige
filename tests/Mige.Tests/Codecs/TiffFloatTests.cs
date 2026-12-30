using System.Buffers.Binary;
using System.IO.Compression;
using BitMiracle.LibTiff.Classic;
using Mige.Codecs.Common;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Codecs;

/// <summary>TIFF pictures with floating point samples, which are linear light unless a profile says otherwise.</summary>
public sealed class TiffFloatTests
{
    private const ushort Short = TiffPart.Short, Long = TiffPart.Long;
    private const int WhiteIsZero = 0, Black = 1, Rgb = 2;

    private readonly List<string> _notes = [];

    private DecodedImage Decode(byte[] file, int depth = 16, RgbColorSpace? wanted = RgbColorSpace.Srgb) =>
        new TiffImageDecoder(_notes.Add).Decode(new MemoryStream(file), new DecodeContext(Path.Combine("folder", "sky.tif"), depth, wanted));

    /// <summary>The curve of sRGB, written down once more.</summary>
    private static ushort Curve(double light)
    {
        double v = Math.Clamp(light, 0, 1);
        return (ushort)Math.Round(65535 * (v <= 0.0031308 ? v * 12.92 : 1.055 * Math.Pow(v, 1 / 2.4) - 0.055), MidpointRounding.AwayFromZero);
    }

    private static ushort Straight(double value) => (ushort)Math.Round(65535 * Math.Clamp(value, 0, 1), MidpointRounding.AwayFromZero);

    /// <summary>Values that a half holds exactly, many of them dark.</summary>
    private static float[] Values(int count, int seed = 1)
    {
        var random = new Random(seed);
        return [.. Enumerable.Range(0, count).Select(_ => (float)(Half)Math.Pow(random.NextDouble(), 4))];
    }

    private static byte[] Bytes(IEnumerable<float> values, int bits = 32, bool big = false) => [.. values.SelectMany(v =>
    {
        byte[] b = bits == 32 ? BitConverter.GetBytes(v) : BitConverter.GetBytes((Half)v);
        if (big) Array.Reverse(b);
        return b;
    })];

    private static TiffPart Picture(int width, int height, int bits, int channels, int photometric, params byte[][] strips) =>
        TiffPart.Picture(width, height, bits, channels, photometric, strips).Set(339, Short, [.. Enumerable.Repeat(3L, channels)]);

    private static byte[] Zip(byte[] data)
    {
        var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionMode.Compress, leaveOpen: true)) zlib.Write(data);
        return packed.ToArray();
    }

    /// <summary>Predictor 3: the highest bytes of a row first, then the next ones, and of all that the differences.</summary>
    private static byte[] Predict3(float[] values, int perRow, int bits, int step) => [.. values.Chunk(perRow).SelectMany(row =>
    {
        byte[] bytes = Bytes(row, bits, big: true);
        int size = bits / 8;
        byte[] planes = [.. Enumerable.Range(0, size).SelectMany(p => Enumerable.Range(0, row.Length).Select(i => bytes[i * size + p]))];
        return planes.Select((b, i) => (byte)(i < step ? b : b - planes[i - step]));
    })];

    /// <summary>Predictor 2: the differences of the samples as whole numbers.</summary>
    private static byte[] Predict2(float[] values, int perRow, int bits, int step, bool big) => [.. values.Chunk(perRow).SelectMany(row =>
        row.SelectMany((_, i) =>
        {
            uint Bits(int at) => at < 0 ? 0 : bits == 32 ? BitConverter.SingleToUInt32Bits(row[at]) : BitConverter.HalfToUInt16Bits((Half)row[at]);
            uint difference = Bits(i) - Bits(i - step);
            byte[] b = bits == 32 ? BitConverter.GetBytes(difference) : BitConverter.GetBytes((ushort)difference);
            if (big) Array.Reverse(b);
            return b;
        }))];

    [Theory]
    [InlineData(16, false)]
    [InlineData(16, true)]
    [InlineData(32, false)]
    [InlineData(32, true)]
    public void Linear_light_gets_the_curve_of_srgb(int bits, bool big)
    {
        float[] values = Values(13 * 7 * 3);
        byte[] file = TiffFiles.Build(big, false, Picture(13, 7, bits, 3, Rgb,
            Bytes(values[..(13 * 4 * 3)], bits, big), Bytes(values[(13 * 4 * 3)..], bits, big)));

        DecodedImage image = Decode(file);
        Assert.Equal(values.Select(v => Curve(v)), image.Pixels16);
        Assert.Equal(RgbColorSpace.Srgb, image.ColorSpace);
        Assert.Equal(values.Select(v => (byte)((Curve(v) + 128) / 257)), Decode(file, 8).Pixels);
        Assert.Empty(_notes);
    }

    [Fact]
    public void Very_dark_values_stay_apart()
    {
        // The steps of 1 of 65535 of a stacked picture of the sky; twelve codes each.
        float[] values = [.. Enumerable.Range(0, 60).Select(i => i / 65535f)];
        ushort[] red = [.. Decode(TiffFiles.Build(Picture(60, 1, 32, 1, Black, Bytes(values)))).Pixels16.Where((_, i) => i % 3 == 0)];
        Assert.Equal(values.Select(v => Curve(v)), red);
        Assert.Equal(60, red.Distinct().Count());
    }

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    public void Planes_tiles_and_a_turn_are_read(int bits)
    {
        // Two tiles of 16x16 for each colour, turned by half a turn.
        float[] values = Values(20 * 9 * 3);
        float At(int x, int y, int c) => x < 20 && y < 9 ? values[(y * 20 + x) * 3 + c] : 0;
        byte[][] tiles = [.. from c in Enumerable.Range(0, 3) from left in new[] { 0, 16 }
            select Bytes(from y in Enumerable.Range(0, 16) from x in Enumerable.Range(left, 16) select At(x, y, c), bits)];
        TiffPart part = Picture(20, 9, bits, 3, Rgb, tiles).Set(278, Long).Set(322, Long, 16).Set(323, Long, 16).Set(284, Short, 2).Set(274, Short, 3);
        Assert.Equal(from y in Enumerable.Range(0, 9) from x in Enumerable.Range(0, 20) from c in Enumerable.Range(0, 3) select Curve(At(19 - x, 8 - y, c)),
            Decode(TiffFiles.Build(part)).Pixels16);
    }

    [Theory]
    [InlineData(16, 2, false)]
    [InlineData(16, 2, true)]
    [InlineData(32, 2, false)]
    [InlineData(32, 2, true)]
    [InlineData(16, 3, false)]
    [InlineData(16, 3, true)]
    [InlineData(32, 3, false)]
    [InlineData(32, 3, true)]
    public void Both_predictors_are_undone(int bits, int predictor, bool big)
    {
        float[] values = Values(11 * 5 * 3);
        byte[] data = predictor == 3 ? Predict3(values, 33, bits, 3) : Predict2(values, 33, bits, 3, big);
        byte[] file = TiffFiles.Build(big, false, Picture(11, 5, bits, 3, Rgb, Zip(data)).Set(259, Short, 8).Set(317, Short, predictor));
        Assert.Equal(values.Select(v => Curve(v)), Decode(file).Pixels16);
    }

    [Theory]
    [InlineData(Compression.LZW, 0)]
    [InlineData(Compression.ADOBE_DEFLATE, 16)]
    public void Files_of_LibTiff_with_the_floating_point_predictor_are_read(Compression compression, int tile)
    {
        const int width = 32, height = 16;
        float[] values = Values(width * height * 3);
        var stream = new MemoryStream();
        using (var tiff = Tiff.ClientOpen("test", "w", stream, new TiffStream()))
        {
            tiff.SetField(TiffTag.IMAGEWIDTH, width);
            tiff.SetField(TiffTag.IMAGELENGTH, height);
            tiff.SetField(TiffTag.BITSPERSAMPLE, 32);
            tiff.SetField(TiffTag.SAMPLESPERPIXEL, 3);
            tiff.SetField(TiffTag.SAMPLEFORMAT, SampleFormat.IEEEFP);
            tiff.SetField(TiffTag.PHOTOMETRIC, Photometric.RGB);
            tiff.SetField(TiffTag.PLANARCONFIG, PlanarConfig.CONTIG);
            tiff.SetField(TiffTag.COMPRESSION, compression);
            tiff.SetField(TiffTag.PREDICTOR, Predictor.FLOATINGPOINT);
            if (tile == 0)
            {
                tiff.SetField(TiffTag.ROWSPERSTRIP, height);
                byte[] data = Bytes(values);
                Assert.True(tiff.WriteEncodedStrip(0, data, data.Length) > 0);
            }
            else
            {
                tiff.SetField(TiffTag.TILEWIDTH, tile);
                tiff.SetField(TiffTag.TILELENGTH, tile);
                for (int t = 0; t < 2; t++)
                {
                    byte[] data = Bytes(from y in Enumerable.Range(0, 16) from i in Enumerable.Range(0, 48) select values[y * width * 3 + t * 48 + i]);
                    Assert.True(tiff.WriteEncodedTile(t, data, data.Length) > 0);
                }
            }

            Assert.True(tiff.WriteDirectory());
        }

        Assert.Equal(values.Select(v => Curve(v)), Decode(stream.ToArray()).Pixels16);
    }

    [Fact]
    public void Values_that_are_too_light_are_cut_with_a_note()
    {
        float[] values = [1.5f, 0.5f, float.PositiveInfinity, -0.25f, float.NaN, float.NegativeInfinity, 1, 1.0000001f, 0, 0, 0, 0];
        DecodedImage image = Decode(TiffFiles.Build(Picture(4, 1, 32, 3, Rgb, Bytes(values))));
        Assert.Equal([65535, Curve(0.5), 65535, 0, 0, 0, 65535, 65535, 0, 0, 0, 0], image.Pixels16);
        string note = Assert.Single(_notes);
        Assert.StartsWith("Tiff decoder: sky.tif: ", note);
        Assert.Contains("16.7% of its samples", note);
        Assert.Contains("cut to 1", note);

        // A few in a large picture are not "0%".
        _notes.Clear();
        float[] many = new float[30000];
        many[7] = 2;
        Decode(TiffFiles.Build(Picture(100, 100, 32, 3, Rgb, Bytes(many))));
        Assert.Contains("less than 0.1% of its samples", Assert.Single(_notes));
        new TiffImageDecoder().Decode(new MemoryStream(TiffFiles.Build(Picture(100, 100, 32, 3, Rgb, Bytes(many))))); // nobody listens
    }

    [Fact]
    public void White_is_zero_is_turned_round_as_light()
    {
        DecodedImage image = Decode(TiffFiles.Build(Picture(3, 1, 32, 1, WhiteIsZero, Bytes([0, 0.75f, 1]))));
        Assert.Equal([65535, 65535, 65535, Curve(0.25), Curve(0.25), Curve(0.25), 0, 0, 0], image.Pixels16);
        Assert.Empty(_notes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Colours_multiplied_by_their_alpha_are_divided_by_it(bool planar)
    {
        float[] values = [0.25f, 0.125f, 0, 0.5f, 0.3f, 0.2f, 0.1f, 0, 0.6f, 0.7f, 0.8f, 1];
        byte[][] strips = planar ? [.. Enumerable.Range(0, 4).Select(c => Bytes(values.Where((_, i) => i % 4 == c)))] : [Bytes(values)];
        TiffPart part = Picture(3, 1, 32, 4, Rgb, strips).Set(278, Long, 1).Set(284, Short, planar ? 2 : 1);

        // 1 is multiplied, 2 is not; a colour without any alpha is black.
        Assert.Equal([Curve(0.5), Curve(0.25), 0, 0, 0, 0, Curve(0.6f), Curve(0.7f), Curve(0.8f)], Decode(TiffFiles.Build(part.Set(338, Short, 1))).Pixels16);
        Assert.Equal(values.Where((_, i) => i % 4 < 3).Select(v => Curve(v)), Decode(TiffFiles.Build(part.Set(338, Short, 2))).Pixels16);
        Assert.Empty(_notes);
    }

    private static byte[] LinearProfile(RgbColorSpace space) => Profile(RgbNumbers.Of(space).ToXyz, 1);

    /// <param name="m">The matrix to XYZ.</param>
    /// <param name="gamma">1 is a straight line.</param>
    /// <param name="cicp">The code of a curve that goes before the others; 0 for none.</param>
    private static byte[] Profile(double[] m, double gamma, byte cicp = 0)
    {
        byte[] Column(int c) => [.. "XYZ "u8, 0, 0, 0, 0, .. new[] { m[c], m[c + 3], m[c + 6] }.SelectMany(v =>
        {
            byte[] b = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(b, (int)Math.Round(v * 65536));
            return b;
        })];
        int power = (int)Math.Round(gamma * 256);
        // Without entries it is the value itself.
        byte[] curve = gamma == 1 ? [.. "curv"u8, 0, 0, 0, 0, 0, 0, 0, 0] : [.. "curv"u8, 0, 0, 0, 0, 0, 0, 0, 1, (byte)(power >> 8), (byte)power, 0, 0];
        (string Tag, byte[] Data)[] tags = [("rXYZ", Column(0)), ("gXYZ", Column(1)), ("bXYZ", Column(2)), ("rTRC", curve), ("gTRC", curve), ("bTRC", curve)];
        if (cicp != 0) tags = [.. tags, ("cicp", [.. "cicp"u8, 0, 0, 0, 0, 9, cicp, 0, 1])];
        int at = 128 + 4 + tags.Length * 12;
        var table = new List<byte>();
        var body = new List<byte>();
        void Add(List<byte> list, int v)
        {
            byte[] b = new byte[4];
            BinaryPrimitives.WriteInt32BigEndian(b, v);
            list.AddRange(b);
        }

        Add(table, tags.Length);
        foreach (var (tag, data) in tags)
        {
            table.AddRange(System.Text.Encoding.ASCII.GetBytes(tag));
            Add(table, at + body.Count);
            Add(table, data.Length);
            body.AddRange(data);
        }

        byte[] header = new byte[128];
        BinaryPrimitives.WriteInt32BigEndian(header, at + body.Count);
        header[8] = 2;
        "mntrRGB XYZ "u8.CopyTo(header.AsSpan(12));
        "acsp"u8.CopyTo(header.AsSpan(36));
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(68), 0xF6D6);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(72), 0x10000);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(76), 0xD32D);
        return [.. header, .. table, .. body];
    }

    [Fact]
    public void A_linear_profile_keeps_the_dark_values_apart()
    {
        // Such as Photoshop writes. As 16-bit numbers without a curve these would be 0 to 3.
        float[] values = [.. Enumerable.Range(0, 60).Select(i => i / 1200000f)];
        TiffPart part = Picture(20, 1, 32, 3, Rgb, Bytes(values));
        Assert.Equal(Decode(TiffFiles.Build(part)).Pixels16, Decode(TiffFiles.Build(part.Set(34675, LinearProfile(RgbColorSpace.Srgb)))).Pixels16);
        Assert.Equal(RgbColorSpace.Srgb, Decode(TiffFiles.Build(part), wanted: null).ColorSpace);
        Assert.Empty(_notes);
    }

    [Fact]
    public void The_colours_of_a_linear_profile_are_converted()
    {
        float[] values = Values(300);
        byte[] file = TiffFiles.Build(Picture(20, 5, 32, 3, Rgb, Bytes(values)).Set(34675, LinearProfile(RgbColorSpace.Rec2020)));
        double[] matrix = RgbNumbers.Of(RgbColorSpace.Rec2020).MatrixTo(RgbNumbers.Of(RgbColorSpace.Srgb));
        ushort[] pixels = Decode(file).Pixels16;
        for (int i = 0; i < 300; i++)
        {
            int pixel = i / 3 * 3, row = i % 3 * 3;
            double light = Enumerable.Range(0, 3).Sum(c => matrix[row + c] * values[pixel + c]);
            Assert.InRange(pixels[i] - Curve(light), -12, 12); // the profile has 16 bits for each number of the matrix
        }

        Assert.Empty(_notes);
        Assert.Equal(RgbColorSpace.Srgb, Decode(file, wanted: null).ColorSpace);
        Assert.Contains("none that mige can keep", Assert.Single(_notes));
    }

    [Theory]
    [InlineData(RgbColorSpace.Srgb)]
    [InlineData(RgbColorSpace.AdobeRgb)]
    public void With_a_profile_that_has_a_curve_the_values_are_not_light(RgbColorSpace space)
    {
        float[] values = Values(300);
        byte[] file = TiffFiles.Build(Picture(20, 5, 32, 3, Rgb, Bytes(values)).Set(34675, IccProfile.For(space)));
        DecodedImage image = Decode(file, wanted: null);
        Assert.Equal(space, image.ColorSpace);
        Assert.Equal(values.Select(v => Straight(v)), image.Pixels16);
        Assert.Empty(_notes);
    }

    public static TheoryData<string, string> Unusable => new()
    {
        { "bytes", "it is damaged" }, { "gamma", "it is damaged" }, { "matrix", "it is damaged" }, { "large", "it is too large" },
        { "pq", "it is an HDR one" }, { "hlg", "it is an HDR one" }, { "grey", "it does not fit" },
    };

    [Theory, MemberData(nameof(Unusable))]
    public void A_profile_that_cannot_be_used_leaves_linear_light(string kind, string reason)
    {
        double[] srgb = RgbNumbers.Of(RgbColorSpace.Srgb).ToXyz;
        byte[] icc = kind switch
        {
            "bytes" => [1, 2, 3],
            "gamma" => Profile(srgb, 10),
            "matrix" => Profile([.. srgb.Select(v => v * 4)], 1),
            "large" => new byte[(16 << 20) + 1],
            "grey" => TaggedInputTests.Icc("GRAY", TaggedInputTests.Table(256, v => v * v)),
            _ => Profile(srgb, 2.2, kind == "pq" ? (byte)16 : (byte)18),
        };
        float[] values = Values(30);
        TiffPart part = Picture(10, 1, 32, 3, Rgb, Bytes(values));
        byte[] file;
        if (kind == "large")
        {
            // The profile goes behind the file, because making a file of that many single numbers takes long.
            file = TiffFiles.Build(part.Set(34675, TiffPart.Undefined, [.. new long[8]]));
            byte[] entry = [0x73, 0x87, 7, 0, 8, 0, 0, 0];
            int at = file.AsSpan().IndexOf(entry);
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(at + 4), icc.Length);
            BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(at + 8), file.Length);
            file = [.. file, .. icc];
        }
        else
        {
            file = TiffFiles.Build(part.Set(34675, icc));
        }

        DecodedImage image = Decode(file, wanted: RgbColorSpace.DisplayP3);
        Assert.Equal(values.Select(v => Curve(v)), image.Pixels16);
        Assert.Equal((RgbColorSpace.Srgb, true), (image.ColorSpace, image.ColorSpaceNoted));
        string note = Assert.Single(_notes);
        Assert.Contains("colour profile not used: " + reason, note);
        Assert.Contains("linear light", note);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void A_profile_for_grey_is_used_for_grey(double gamma)
    {
        float[] values = Values(40);
        int power = (int)(gamma * 256);
        byte[] icc = TaggedInputTests.Icc("GRAY", [.. "curv"u8, 0, 0, 0, 0, 0, 0, 0, 1, (byte)(power >> 8), (byte)power, 0, 0]);
        ushort[] pixels = Decode(TiffFiles.Build(Picture(40, 1, 32, 1, Black, Bytes(values)).Set(34675, icc))).Pixels16;
        for (int i = 0; i < pixels.Length; i++)
        {
            // At gamma 2 the value is first one of 65536 numbers, which the curve of sRGB makes up to 13 times wider near black.
            Assert.InRange(pixels[i] - Curve(Math.Pow(values[i / 3], gamma)), -8, 8);
        }

        Assert.Empty(_notes);
    }

    [Theory]
    [InlineData(16, false)]
    [InlineData(32, false)]
    [InlineData(32, true)]
    public void The_floating_point_predictor_works_in_planes_and_with_more_samples(int bits, bool planar)
    {
        float[] values = Values(9 * 4 * 4);
        byte[][] strips = planar ? [.. Enumerable.Range(0, 4).Select(c => Zip(Predict3([.. values.Where((_, i) => i % 4 == c)], 9, bits, 1)))] : [Zip(Predict3(values, 36, bits, 4))];
        TiffPart part = Picture(9, 4, bits, 4, Rgb, strips).Set(278, Long, 4).Set(284, Short, planar ? 2 : 1).Set(259, Short, 8).Set(317, Short, 3);
        Assert.Equal(values.Where((_, i) => i % 4 < 3).Select(v => Curve(v)), Decode(TiffFiles.Build(part)).Pixels16);
    }

    [Fact]
    public void Reversed_bits_and_a_quarter_turn_are_put_right()
    {
        float[] values = Values(12);
        byte[] reversed = [.. Bytes(values).Select(b => (byte)Enumerable.Range(0, 8).Sum(i => (b >> i & 1) << (7 - i)))];
        TiffPart part = Picture(4, 3, 32, 1, Black, reversed).Set(266, Short, 2).Set(274, Short, 6); // the left column is the top row, from below
        DecodedImage image = Decode(TiffFiles.Build(part));
        Assert.Equal((3, 4), (image.Width, image.Height));
        Assert.Equal(from y in Enumerable.Range(0, 4) from x in Enumerable.Range(0, 3) from c in Enumerable.Range(0, 3) select Curve(values[(2 - x) * 4 + y]), image.Pixels16);
    }

    [Fact]
    public void All_images_can_be_of_different_kinds()
    {
        var images = new List<DecodedImage>();
        byte[] file = TiffFiles.Build(Picture(1, 1, 32, 3, Rgb, Bytes([0.5f, 0, 1])), TiffPart.Picture(1, 1, 8, 3, Rgb, [1, 2, 3]));
        Assert.Equal(2, new TiffImageDecoder().DecodeAll(new MemoryStream(file), new DecodeContext(null, 16), (_, _, image) => images.Add(image)));
        Assert.Equal([Curve(0.5), 0, 65535], images[0].Pixels16);
        Assert.Equal([1, 2, 3], images[1].Pixels);
    }

    [Theory]
    [InlineData(64, 3, Rgb, "64-bit floating point")]
    [InlineData(24, 3, Rgb, "24-bit floating point")]
    [InlineData(8, 3, Rgb, "8-bit floating point")]
    [InlineData(32, 1, 3, "a palette picture with floating point samples")]
    [InlineData(32, 3, 6, "a YCbCr picture with floating point samples")]
    public void Other_kinds_are_refused_by_name(int bits, int channels, int photometric, string words)
    {
        byte[] file = TiffFiles.Build(Picture(2, 2, bits, channels, photometric, new byte[128]));
        Assert.Contains(words, Assert.Throws<MigeConversionException>(() => Decode(file)).Message);
    }

    [Fact]
    public void The_floating_point_predictor_is_only_for_such_samples()
    {
        byte[] file = TiffFiles.Build(TiffPart.Picture(2, 2, 16, 3, Rgb, Zip(new byte[24])).Set(259, Short, 8).Set(317, Short, 3));
        Assert.Contains("predictor 3", Assert.Throws<MigeConversionException>(() => Decode(file)).Message);
    }

    [Theory]
    [InlineData(16)]
    [InlineData(32)]
    public void A_cut_or_changed_file_is_a_picture_or_an_error(int bits)
    {
        byte[] file = TiffFiles.Build(Picture(11, 5, bits, 3, Rgb, Zip(Predict3(Values(165), 33, bits, 3))).Set(259, Short, 8).Set(317, Short, 3));
        ushort[] whole = Decode(file).Pixels16;
        var random = new Random(3);
        for (int i = 0; i < file.Length + 400; i++)
        {
            byte[] bad = i < file.Length ? file[..i] : [.. file];
            if (i >= file.Length) bad[random.Next(bad.Length)] = (byte)random.Next(256);
            try
            {
                DecodedImage image = Decode(bad);
                image.Validate();
                if (i < file.Length) Assert.Equal(whole, image.Pixels16);
            }
            catch (MigeConversionException)
            {
            }
        }
    }
}
