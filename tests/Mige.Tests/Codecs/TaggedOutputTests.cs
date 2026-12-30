using System.Buffers.Binary;
using System.IO.Compression;
using BitMiracle.LibTiff.Classic;
using Mige.Codecs.Avif;
using Mige.Codecs.Common;
using Mige.Codecs.Jpegli;
using Mige.Codecs.JpegXl;
using Mige.Core;
using Mige.Tests.Support;
using SkiaSharp;

namespace Mige.Tests.Codecs;

/// <summary>
/// Every encoder says in its file which colour space the numbers are in, when that is not sRGB, and leaves the numbers
/// alone.
/// </summary>
[Collection(ToolPathCollection.Name)]
public sealed class TaggedOutputTests
{
    private const int Width = 37, Height = 21; // an odd number of bytes in the strip of a TIFF

    private static readonly EncodeOptions Options = new() { Quality = 90 };

    private static readonly RgbColorSpace[] Tagged = [.. Enum.GetValues<RgbColorSpace>().Where(s => s != RgbColorSpace.Srgb)];

    /// <summary>Colours that every space holds, in stripes, so that a lossy format keeps them well.</summary>
    private static readonly byte[][] Stripes = [[150, 110, 100], [90, 130, 95], [95, 100, 140], [150, 145, 110], [128, 128, 128]];

    public static TheoryData<string, int, RgbColorSpace> SkiaFormats()
    {
        var data = new TheoryData<string, int, RgbColorSpace>();
        foreach (RgbColorSpace space in Tagged)
        {
            foreach (string format in new[] { "jpg", "png", "webp", "lossless webp" }) data.Add(format, 8, space);
            data.Add("png", 16, space);
        }

        return data;
    }

    public static TheoryData<RgbColorSpace> Spaces => new(Enum.GetValues<RgbColorSpace>());

    public static TheoryData<int, RgbColorSpace> DepthsAndSpaces()
    {
        var data = new TheoryData<int, RgbColorSpace>();
        foreach (RgbColorSpace space in Enum.GetValues<RgbColorSpace>())
        {
            data.Add(8, space);
            data.Add(16, space);
        }

        return data;
    }

    [Theory, MemberData(nameof(SkiaFormats))]
    public void Jpeg_png_and_webp_carry_the_profile_and_the_same_numbers(string format, int depth, RgbColorSpace space)
    {
        DecodedImage image = Noise(depth);
        byte[] plain = Encode(format, image), file = Encode(format, image with { ColorSpace = space });

        Assert.Equal(IccProfile.For(space), Profile(file));

        // Skia reads the space, and the stored numbers, which it does not convert without a space in the request.
        var (skiaSpace, skiaNumbers) = SkiaRead(file);
        Assert.True(SKColorSpace.Equal(ColorConversion.Skia(space), skiaSpace));
        Assert.Equal(SkiaRead(plain).Numbers, skiaNumbers);

        // Mige reads it back: once in its own space, once converted to sRGB.
        var notes = new List<string>();
        DecodedImage kept = Decode(file, depth, wanted: null, notes), stored = Decode(plain, depth, RgbColorSpace.Srgb, notes);
        Assert.Equal((space, depth), (kept.ColorSpace, kept.BitDepth));
        Assert.Equal(Samples(stored), Samples(kept));
        Assert.Equal(
            Samples(ColorConversion.Convert(stored, ColorConversion.Skia(space), RgbColorSpace.Srgb)),
            Samples(Decode(file, depth, RgbColorSpace.Srgb, notes)));
        Assert.Empty(notes);
    }

    [Theory]
    [InlineData("jpg", 8)]
    [InlineData("png", 8)]
    [InlineData("png", 16)]
    [InlineData("webp", 8)]
    [InlineData("lossless webp", 8)]
    public void An_sRGB_file_has_the_bytes_that_Skia_gives_without_a_space(string format, int depth)
    {
        DecodedImage image = Noise(depth);
        using SKBitmap bitmap = depth == 16
            ? SkiaBitmapFactory.CreateFromRgb48(image.Pixels16, Width, Height)
            : SkiaBitmapFactory.CreateFromRgb24(image.Pixels, Width, Height);
        using var expected = new MemoryStream();
        var (kind, quality) = format switch
        {
            "jpg" => (SKEncodedImageFormat.Jpeg, 90),
            "png" => (SKEncodedImageFormat.Png, 100),
            "webp" => (SKEncodedImageFormat.Webp, 90),
            _ => (SKEncodedImageFormat.Webp, 100),
        };
        Assert.True(bitmap.Encode(expected, kind, quality));

        byte[] file = Encode(format, image);

        Assert.Equal(expected.ToArray(), file);
        Assert.Null(Profile(file));
    }

    // It must come after the JFIF segment, which some readers want to be the first.
    [Fact]
    public void The_profile_of_a_jpeg_follows_the_JFIF_segment()
    {
        byte[] file = Encode("jpg", Noise(8) with { ColorSpace = RgbColorSpace.DisplayP3 });

        Assert.Equal([0xFF, 0xD8, 0xFF, 0xE0], file[..4]);
        int next = 4 + BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(4));
        Assert.Equal([0xFF, 0xE2], file[next..(next + 2)]);
    }

    [Theory]
    [InlineData(1, 1)]
    [InlineData(1, 300)]
    [InlineData(16_383, 1)]
    public void A_tagged_webp_of_any_size_can_be_read(int width, int height)
    {
        var image = new DecodedImage(width, height, new byte[width * height * 3]) { ColorSpace = RgbColorSpace.AdobeRgb };
        foreach (string format in new[] { "webp", "lossless webp" })
        {
            byte[] file = Encode(format, image);

            Assert.Equal(file.Length - 8, BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4)));
            using var codec = SKCodec.Create(new MemoryStream(file));
            Assert.Equal((width, height), (codec.Info.Width, codec.Info.Height));
            Assert.Equal(image.Pixels, Decode(file, 8, null, []).Pixels);
        }
    }

    // One array of the file's size, as for a file of 100 MB or more a few of them are too many.
    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    [InlineData("webp")]
    public void The_file_is_copied_once_to_put_the_profile_in(string format)
    {
        var file = new byte[20_000_000];
        new Random(1).NextBytes(file);
        byte[] profile = IccProfile.For(RgbColorSpace.DisplayP3);
        Func<byte[], byte[]> add = format switch
        {
            "jpg" => f => ProfileTag.AddToJpeg(f, profile),
            "png" => f => ProfileTag.AddToPng(f, profile),
            _ => f => ProfileTag.AddToWebP(f, profile, 5000, 4000),
        };
        add(new byte[100]); // so that nothing is loaded in the measured call

        long before = GC.GetAllocatedBytesForCurrentThread();
        byte[] result = add(file);

        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, file.Length, file.Length + 1_000_000);
        // Only a piece is new: what follows it is the rest of the file.
        Assert.InRange(result.Length - file.Length, 1, 1000);
        Assert.True(result.AsSpan(1000).SequenceEqual(file.AsSpan(1000 - (result.Length - file.Length))));
    }

    [Theory, MemberData(nameof(DepthsAndSpaces))]
    public void A_tiff_carries_the_profile(int depth, RgbColorSpace space)
    {
        DecodedImage image = Noise(depth) with { ColorSpace = space };

        AssertTiff(new TiffImageEncoder().Encode(image, Options), image, space == RgbColorSpace.Srgb ? null : IccProfile.For(space));
    }

    // Mige's own profiles have a length that 4 divides.
    [Theory]
    [InlineData(8, 5)]
    [InlineData(16, 5)]
    [InlineData(8, 487)]
    [InlineData(16, 486)]
    [InlineData(8, 100_001)]
    public void A_tiff_takes_a_profile_of_any_length(int depth, int length)
    {
        var profile = new byte[length];
        new Random(length).NextBytes(profile);
        DecodedImage image = Noise(depth);

        AssertTiff(TiffImageEncoder.EncodeWithProfile(image, profile), image, profile);
    }

    [Fact]
    public void A_profile_counts_for_the_largest_tiff()
    {
        Assert.Equal(2_147_483_334, TiffImageEncoder.StripByteCount(357_913_889, 1, 16));
        Assert.Throws<MigeConversionException>(() => TiffImageEncoder.StripByteCount(357_913_889, 1, 16, profileBytes: 540));
    }

    // The stand-in puts the profile that it is given after its input, so the output shows that the file was there.
    [Theory, MemberData(nameof(DepthsAndSpaces))]
    public void Avifenc_gets_the_codes_or_the_profile(int depth, RgbColorSpace space)
    {
        DecodedImage image = Noise(depth) with { ColorSpace = space };
        using var tool = new WorkingTool();

        byte[] output = new AvifImageEncoder().Encode(image, Options);

        string[] run = Assert.Single(tool.Runs);
        string[] tag = space switch
        {
            RgbColorSpace.Srgb => [],
            RgbColorSpace.DisplayP3 => ["--cicp", "12/13/6"],
            RgbColorSpace.Rec2020 => ["--cicp", "9/1/6"],
            _ => ["--icc", run[^3]],
        };
        string[] deep = depth == 16 ? ["--depth", "12"] : [];
        Assert.Equal(["--qcolor", "90", "--qalpha", "90", .. deep, .. tag, run[^2], run[^1]], run);
        // The PNG has no tag, which avifenc would read or complain about.
        byte[] png = new PngImageEncoder().EncodeTemporary(image with { ColorSpace = RgbColorSpace.Srgb });
        Assert.Null(Profile(png));
        Assert.Equal([.. png, .. tag is ["--icc", _] ? IccProfile.For(space) : []], output);
        AssertDeleted(run);
    }

    [Theory, MemberData(nameof(Spaces))]
    public void Cjpegli_gets_the_profile(RgbColorSpace space)
    {
        DecodedImage image = Noise(8) with { ColorSpace = space };
        using var tool = new WorkingTool();

        byte[] output = new JpegliImageEncoder().Encode(image, Options);

        string[] run = Assert.Single(tool.Runs);
        Assert.Equal([run[0], run[1], "--quality=90", .. ProfileHint(space, run)], run);
        Assert.Equal([.. Ppm(image), .. space == RgbColorSpace.Srgb ? [] : IccProfile.For(space)], output);
        AssertDeleted(run);
    }

    [Theory, MemberData(nameof(DepthsAndSpaces))]
    public void Cjxl_gets_the_name_of_P3_or_the_profile(int depth, RgbColorSpace space)
    {
        DecodedImage image = Noise(depth) with { ColorSpace = space };
        using var tool = new WorkingTool();

        byte[] output = new JpegXlImageEncoder().Encode(image, Options);

        string[] run = Assert.Single(tool.Runs);
        bool named = space == RgbColorSpace.DisplayP3;
        Assert.Equal([run[0], run[1], "-q", "90", .. named ? ["-x", "color_space=DisplayP3"] : ProfileHint(space, run)], run);
        Assert.Equal([.. Ppm(image), .. named || space == RgbColorSpace.Srgb ? [] : IccProfile.For(space)], output);
        AssertDeleted(run);
    }

    [Theory]
    [InlineData("avif")]
    [InlineData("jpegli")]
    [InlineData("jxl")]
    public void The_profile_is_deleted_after_an_error(string format)
    {
        DecodedImage image = Noise(8) with { ColorSpace = RgbColorSpace.ProPhotoRgb };
        using var folder = new TemporaryFolder(); // another test run writes to the usual one
        string noProgram = Path.Combine(folder.Path, "not-a-program.exe");
        File.WriteAllText(noProgram, "not a program");
        try
        {
            // The stand-in as it is fails with exit code 3. The second cannot start.
            foreach (string program in new[] { WorkingTool.Program, noProgram })
            {
                AvifEncLocator.ExplicitPath = CjpegliLocator.ExplicitPath = CjxlLocator.ExplicitPath = program;
                Exception? error = Record.Exception(() => Encoder(format).Encode(image, Options));
                Assert.EndsWith("NotAvailableException", error?.GetType().Name);
                Assert.Empty(Directory.GetFiles(folder.Path, "mige-*"));
            }

            using (new ExternalToolTests.ToolTimeout("1"))
            using (var tool = new WorkingTool("hang"))
            {
                ExternalToolTests.AssertTimedOut(Record.Exception(() => Encoder(format).Encode(image, Options)), 1);
                Assert.Contains(Assert.Single(tool.Runs), argument => argument.Contains(folder.Path) && argument.EndsWith(".icc"));
            }

            Assert.Empty(Directory.GetFiles(folder.Path, "mige-*"));
        }
        finally
        {
            AvifEncLocator.ExplicitPath = CjpegliLocator.ExplicitPath = CjxlLocator.ExplicitPath = null;
        }
    }

    [Theory]
    [InlineData("avif")]
    [InlineData("jpegli")]
    [InlineData("jxl")]
    public void Parallel_conversions_do_not_share_a_profile(string format)
    {
        RgbColorSpace[] spaces = [RgbColorSpace.AdobeRgb, RgbColorSpace.ProPhotoRgb];
        using var tool = new WorkingTool();
        var outputs = new byte[8][];

        Parallel.For(0, outputs.Length, new() { MaxDegreeOfParallelism = 4 },
            i => outputs[i] = Encoder(format).Encode(Noise(8) with { ColorSpace = spaces[i % 2] }, Options));

        for (int i = 0; i < outputs.Length; i++)
        {
            byte[] profile = IccProfile.For(spaces[i % 2]);
            Assert.Equal(profile, outputs[i][^profile.Length..]);
        }

        Assert.All(tool.Runs, AssertDeleted);
    }

    [RealToolTheory("avif"), MemberData(nameof(DepthsAndSpaces))]
    public void The_real_avif_says_the_space(int depth, RgbColorSpace space)
    {
        DecodedImage image = Striped(depth) with { ColorSpace = space };

        AvifContent file = ToolReaders.ReadAvif(new AvifImageEncoder().Encode(image, Options), Width, Height);

        Assert.Equal(depth == 16 ? 12 : 8, file.Depth);
        Assert.Equal(space switch
        {
            RgbColorSpace.Srgb => (1, 13, 6),
            RgbColorSpace.DisplayP3 => (12, 13, 6),
            RgbColorSpace.Rec2020 => (9, 1, 6),
            _ => (2, 2, 6), // the profile alone says it
        }, file.Codes);
        Assert.Equal(space is RgbColorSpace.AdobeRgb or RgbColorSpace.ProPhotoRgb ? IccProfile.For(space) : null, file.Icc);
        if (file.Icc is null && space != RgbColorSpace.Srgb)
        {
            using SKColorSpace? read = ColorConversion.FromCicp((byte)file.Codes.Primaries, (byte)file.Codes.Curve);
            Assert.Equal(space, ColorConversion.FromTagged(new DecodedImage(1, 1, new byte[3]), read, null, Assert.Fail).ColorSpace);
        }

        // Back with the numbers of matrix 6 (BT.601), worked out here.
        int max = (1 << file.Depth) - 1, middle = 1 << (file.Depth - 1), count = Width * Height;
        var rgb = new double[count * 3];
        for (int i = 0; i < count; i++)
        {
            double luma = file.Planes[i], blue = file.Planes[count + i] - middle, red = file.Planes[2 * count + i] - middle;
            rgb[3 * i] = (luma + 1.402 * red) / max;
            rgb[3 * i + 1] = (luma - (0.114 * 1.772 * blue + 0.299 * 1.402 * red) / 0.587) / max;
            rgb[3 * i + 2] = (luma + 1.772 * blue) / max;
        }

        AssertStripes(rgb, 3);
    }

    [RealToolTheory("jxl"), MemberData(nameof(DepthsAndSpaces))]
    public void The_real_jpeg_xl_says_the_space(int depth, RgbColorSpace space)
    {
        DecodedImage noise = Noise(depth) with { ColorSpace = space }, stripes = Striped(depth) with { ColorSpace = space };

        JxlContent lossless = ToolReaders.ReadJxl(new JpegXlImageEncoder().Encode(noise, new EncodeOptions { Quality = 100 }), Width, Height);
        JxlContent lossy = ToolReaders.ReadJxl(new JpegXlImageEncoder().Encode(stripes, Options), Width, Height);

        Assert.Equal(depth == 16 ? noise.Pixels16 : Array.ConvertAll(noise.Pixels, v => (ushort)(v * 257)), lossless.Samples);
        if (space == RgbColorSpace.Srgb) Assert.Equal((1, 13), lossless.Codes);
        else if (space == RgbColorSpace.DisplayP3) Assert.Equal((11, 13), lossless.Codes); // P3 with the curve of sRGB
        else Assert.Equal(IccProfile.For(space), lossless.Icc);

        // For a lossy file cjxl looks for codes itself, and finds those of Rec.2020 and of the gamma of Adobe RGB.
        foreach (JxlContent file in new[] { lossless, lossy })
            Assert.Equal(space, ReadAs(new DecodedImage(1, 1, new byte[3]), file.Codes, file.Icc, null).ColorSpace);

        // Such a file holds no RGB, and libjxl gives linear sRGB for a space that has no codes.
        DecodedImage given = ReadAs(new DecodedImage(Width, Height, lossy.Samples), lossy.DataCodes, lossy.DataIcc, space);
        AssertStripes([.. given.Pixels16.Select(v => v / 65535.0)], 6);
    }

    // By the codes where they are a space of mige's: Skia takes another curve for the profile that libjxl makes for 9/1.
    private static DecodedImage ReadAs(DecodedImage image, (int, int)? codes, byte[] icc, RgbColorSpace? wanted)
    {
        RgbColorSpace? named = codes switch
        {
            (1, 13) => RgbColorSpace.Srgb,
            (11, 13) => RgbColorSpace.DisplayP3,
            (9, 1) => RgbColorSpace.Rec2020,
            _ => null,
        };
        return named is { } space
            ? ColorConversion.FromTagged(image, ColorConversion.Skia(space), wanted, Assert.Fail)
            : ColorConversion.FromIcc(image, icc, wanted, Assert.Fail);
    }

    [RealToolTheory("jpegli"), MemberData(nameof(Spaces))]
    public void The_real_jpegli_carries_the_profile(RgbColorSpace space)
    {
        byte[] file = new JpegliImageEncoder().Encode(Striped(8) with { ColorSpace = space }, new EncodeOptions { Quality = 100 });

        Assert.Equal(space == RgbColorSpace.Srgb ? null : IccProfile.For(space), Profile(file));
        var (skiaSpace, _) = SkiaRead(file);
        Assert.True(SKColorSpace.Equal(ColorConversion.Skia(space), skiaSpace));
        var notes = new List<string>();
        DecodedImage kept = Decode(file, 8, wanted: null, notes);
        Assert.Equal(space, kept.ColorSpace);
        AssertStripes([.. kept.Pixels.Select(v => v / 255.0)], 6);
        Assert.Empty(notes);
    }

    [Theory]
    [InlineData("avif", "1.4.2", true)]
    [InlineData("avif", "1.4.3", false)]
    [InlineData("jxl", "11002", true)]
    [InlineData("jxl", "12000", false)]
    public void Only_the_library_whose_structs_are_known_is_read(string format, string version, bool known) =>
        Assert.Equal(known, ToolReaders.VersionProblem(format, version) is null);

    private static IImageEncoder Encoder(string format) => format switch
    {
        "jpg" => new JpegImageEncoder(),
        "png" => new PngImageEncoder(),
        "webp" or "lossless webp" => new WebPImageEncoder(),
        "avif" => new AvifImageEncoder(),
        "jpegli" => new JpegliImageEncoder(),
        "jxl" => new JpegXlImageEncoder(),
        _ => throw new ArgumentOutOfRangeException(nameof(format), format, null),
    };

    private static byte[] Encode(string format, DecodedImage image) =>
        Encoder(format).Encode(image, new EncodeOptions { Quality = 90, Lossless = format == "lossless webp" });

    private static DecodedImage Decode(byte[] file, int depth, RgbColorSpace? wanted, List<string> notes) =>
        new CommonImageDecoder(notes.Add).Decode(new MemoryStream(file), new DecodeContext(null, depth, wanted));

    private static Array Samples(DecodedImage image) => image.BitDepth == 16 ? image.Pixels16 : image.Pixels;

    private static (SKColorSpace? Space, byte[] Numbers) SkiaRead(byte[] file)
    {
        using var codec = SKCodec.Create(new MemoryStream(file));
        var info = new SKImageInfo(codec.Info.Width, codec.Info.Height, SKColorType.Rgba8888, SKAlphaType.Unpremul);
        var numbers = new byte[info.BytesSize];
        Assert.Equal(SKCodecResult.Success, codec.GetPixels(info, numbers));
        return (codec.Info.ColorSpace, numbers);
    }

    /// <summary>The ICC profile in a JPEG, PNG or WebP file, or null. Checks the pieces around it.</summary>
    private static byte[]? Profile(byte[] file)
    {
        if (file[0] == 0x89)
        {
            var chunks = PngReader.Chunks(file); // checks the checksums
            int index = chunks.FindIndex(c => c.Type == "iCCP");
            if (index < 0) return null;
            Assert.InRange(index, 1, chunks.FindIndex(c => c.Type == "IDAT") - 1);
            byte[] data = chunks[index].Data;
            int name = Array.IndexOf(data, (byte)0);
            Assert.InRange(name, 1, 79);
            using var zlib = new ZLibStream(new MemoryStream(data, name + 2, data.Length - name - 2), CompressionMode.Decompress);
            var profile = new MemoryStream();
            zlib.CopyTo(profile);
            return profile.ToArray();
        }

        bool jpeg = file[0] == 0xFF;
        int at = file.AsSpan().IndexOf(jpeg ? "ICC_PROFILE\0"u8 : "ICCP"u8);
        if (at < 0) return null;
        if (jpeg)
        {
            Assert.Equal([1, 1], file[(at + 12)..(at + 14)]); // piece 1 of 1
            return file[(at + 14)..(at - 2 + BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at - 2)))];
        }

        Assert.Equal(30, at); // right after the VP8X chunk
        return file[(at + 8)..(at + 8 + BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(at + 4)))];
    }

    private static void AssertTiff(byte[] file, DecodedImage expected, byte[]? profile)
    {
        // By hand: the places are even, the tags rise, and nothing overlaps or reaches past the end.
        int ifd = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(4));
        Assert.Equal(0, ifd % 2);
        int count = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(ifd));
        Assert.Equal(profile is null ? 13 : 14, count);
        Assert.Equal(file.Length, ifd + 2 + 12 * count + 4);
        int[] tags = [.. Enumerable.Range(0, count).Select(i => (int)BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(ifd + 2 + 12 * i)))];
        Assert.Equal(tags.Order(), tags);
        if (profile is not null)
        {
            byte[] entry = file[(ifd + 2 + 12 * 13)..(ifd + 2 + 12 * 14)];
            Assert.Equal((34675, 7, profile.Length), (BitConverter.ToUInt16(entry), BitConverter.ToUInt16(entry, 2), BitConverter.ToInt32(entry, 4)));
            Assert.Equal(0, BitConverter.ToInt32(entry, 8) % 2);
        }

        using var tiff = Tiff.ClientOpen("memory", "r", new MemoryStream(file), new TiffStream());
        Assert.NotNull(tiff);
        FieldValue[]? field = tiff.GetField(TiffTag.ICCPROFILE);
        Assert.Equal(profile, field?[1].ToByteArray());
        Assert.Equal(72, tiff.GetField(TiffTag.XRESOLUTION)[0].ToFloat());

        int stride = Width * 3 * expected.BitDepth / 8;
        var row = new byte[stride];
        var rows = new List<byte>();
        for (int y = 0; y < Height; y++)
        {
            Assert.True(tiff.ReadScanline(row, y));
            rows.AddRange(row);
        }

        var samples = new byte[stride * Height];
        Buffer.BlockCopy(Samples(expected), 0, samples, 0, samples.Length);
        Assert.Equal(samples, rows);
    }

    private static string[] ProfileHint(RgbColorSpace space, string[] run) =>
        space == RgbColorSpace.Srgb ? [] : ["-x", "icc_pathname=" + ProfilePath(run)];

    private static string? ProfilePath(string[] run) =>
        run.Select(a => a.StartsWith("icc_pathname=") ? a["icc_pathname=".Length..] : a).FirstOrDefault(a => a.EndsWith(".icc"));

    private static void AssertDeleted(string[] run)
    {
        string?[] files = [.. run.Where(Path.IsPathRooted), ProfilePath(run)];
        Assert.True(files.Length >= 3);
        Assert.All(files, file => Assert.False(File.Exists(file), $"{file} was left behind."));
    }

    /// <summary>Is the folder for temporary files, for the whole process, until disposed.</summary>
    private sealed class TemporaryFolder : IDisposable
    {
        private static readonly string[] Variables = ["TMP", "TEMP", "TMPDIR"];
        private readonly string?[] _before = Array.ConvertAll(Variables, Environment.GetEnvironmentVariable);

        public TemporaryFolder()
        {
            foreach (string variable in Variables) Environment.SetEnvironmentVariable(variable, Path);
        }

        public string Path { get; } = Directory.CreateTempSubdirectory("mige-test-tagged-").FullName;

        public void Dispose()
        {
            for (int i = 0; i < Variables.Length; i++) Environment.SetEnvironmentVariable(Variables[i], _before[i]);
            Directory.Delete(Path, recursive: true);
        }
    }

    private static byte[] Ppm(DecodedImage image)
    {
        using var stream = new MemoryStream();
        JpegXlImageEncoder.WritePpm(stream, image);
        return stream.ToArray();
    }

    private static DecodedImage Noise(int depth)
    {
        var bytes = new byte[Width * Height * 3 * depth / 8];
        new Random(5).NextBytes(bytes);
        if (depth == 8) return new DecodedImage(Width, Height, bytes);
        var samples = new ushort[bytes.Length / 2];
        Buffer.BlockCopy(bytes, 0, samples, 0, bytes.Length);
        return new DecodedImage(Width, Height, samples);
    }

    private static int Stripe(int x) => x * Stripes.Length / Width;

    private static DecodedImage Striped(int depth)
    {
        byte[] pixels = [.. Enumerable.Range(0, Width * Height).SelectMany(i => Stripes[Stripe(i % Width)])];
        return depth == 8 ? new(Width, Height, pixels) : new(Width, Height, Array.ConvertAll(pixels, v => (ushort)(v * 257)));
    }

    /// <summary>Compares samples from 0 to 1 with the stripes, away from their edges, in codes of 255.</summary>
    private static void AssertStripes(double[] samples, double tolerance)
    {
        for (int i = 0; i < samples.Length; i++)
        {
            int x = i / 3 % Width;
            if (Stripe(Math.Max(0, x - 2)) != Stripe(Math.Min(Width - 1, x + 2))) continue;
            Assert.InRange(samples[i] * 255, Stripes[Stripe(x)][i % 3] - tolerance, Stripes[Stripe(x)][i % 3] + tolerance);
        }
    }
}
