using System.Buffers.Binary;
using System.IO.Compression;
using System.Text;
using Mige.Codecs.Common;
using Mige.Core;
using Mige.Tests.Support;
using SkiaSharp;

namespace Mige.Tests.Codecs;

/// <summary>
/// JPEG, PNG and WebP files that say in which colour space their numbers are. The tests put the profiles and the
/// colour chunks into the files themselves.
/// </summary>
public sealed class TaggedInputTests
{
    private const int Width = 61, Height = 43;
    private const string NotUsed = "colour profile not used: ";

    private static readonly byte[] P3 = IccProfile.For(RgbColorSpace.DisplayP3);
    private static readonly uint[] AdobeChroma = [31270, 32900, 64000, 33000, 21000, 71000, 15000, 6000];
    private static readonly uint[] SrgbChroma = [31270, 32900, 64000, 33000, 30000, 60000, 15000, 6000];

    private readonly List<string> _notes = [];

    public static TheoryData<string, int, RgbColorSpace> Tagged()
    {
        var data = new TheoryData<string, int, RgbColorSpace>();
        foreach (RgbColorSpace space in Enum.GetValues<RgbColorSpace>())
        {
            foreach (string format in new[] { "jpg", "png", "webp", "transparent png", "transparent webp" }) data.Add(format, 8, space);
            data.Add("png", 16, space);
        }

        return data;
    }

    [Theory, MemberData(nameof(Tagged))]
    public void A_profile_is_applied_once(string format, int depth, RgbColorSpace space)
    {
        byte[] plain = Plain(format, depth), file = WithProfile(plain, IccProfile.For(space));
        DecodedImage stored = Decode(plain, depth);
        Assert.Equal(depth, stored.BitDepth);

        AssertSame(ColorConversion.Convert(stored, ColorConversion.Skia(space), RgbColorSpace.Srgb), Decode(file, depth));
        AssertSame(ColorConversion.Convert(stored, ColorConversion.Skia(space), RgbColorSpace.Rec2020), Decode(file, depth, RgbColorSpace.Rec2020));
        AssertSame(stored with { ColorSpace = space }, Decode(file, depth, wanted: null));
        Assert.Empty(_notes);
        if (space != RgbColorSpace.Srgb) Assert.NotEqual(Samples(stored), Samples(Decode(file, depth)));
    }

    [Fact]
    public void A_P3_green_becomes_the_sRGB_green_that_looks_the_same()
    {
        byte[] file = Png(2, 8, [0, 60, 160, 70], 1, 1, Iccp(P3));

        Assert.Equal([0, 163, 55], Decode(file).Pixels);
        Assert.Equal([0, 163, 55], new CommonImageDecoder().Decode(new MemoryStream(file)).Pixels);
    }

    [Theory]
    [InlineData("jpg", 8)]
    [InlineData("png", 8)]
    [InlineData("png", 16)]
    [InlineData("webp", 8)]
    public void Untagged_and_sRGB_files_keep_their_bytes(string format, int depth)
    {
        byte[] plain = Plain(format, depth);
        Array stored = depth == 16 ? Samples16 : ExifOrientationTests.Plain(plain).Pixels;
        var files = new List<byte[]> { plain, WithProfile(plain, IccProfile.For(RgbColorSpace.Srgb)), WithProfile(plain, Icc("RGB ", SrgbTable)) };
        if (format == "png")
        {
            files.Add(WithChunks(plain, ("sRGB", [0])));
            // The others are the curves of cameras, but such pictures are meant for a display.
            foreach (byte curve in new byte[] { 13, 1, 6, 14, 15 }) files.Add(WithChunks(plain, ("cICP", [1, curve, 0, 1])));
            // The PNG standard gives these numbers to writers of sRGB. Some round them.
            files.AddRange([WithChunks(plain, Gama(45455), Chrm(SrgbChroma)), WithChunks(plain, Gama(45450), Chrm([.. SrgbChroma.Select(v => v + 4)]))]);
        }

        foreach (byte[] file in files)
        {
            foreach (RgbColorSpace? wanted in new RgbColorSpace?[] { RgbColorSpace.Srgb, null })
            {
                DecodedImage image = Decode(file, depth, wanted);
                Assert.Equal(stored, Samples(image));
                Assert.Equal(RgbColorSpace.Srgb, image.ColorSpace);
            }
        }

        Assert.Empty(_notes);
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    [InlineData("webp")]
    public void An_untagged_file_is_converted_from_sRGB_to_another_space(string format)
    {
        byte[] plain = Plain(format, 8);

        AssertSame(ColorConversion.Convert(Decode(plain), SKColorSpace.CreateSrgb(), RgbColorSpace.DisplayP3), Decode(plain, 8, RgbColorSpace.DisplayP3));
    }

    // sRGB primaries with gamma 2.2 are not sRGB: the dark numbers differ.
    [Theory]
    [InlineData("jpg", 8)]
    [InlineData("png", 8)]
    [InlineData("png", 16)]
    [InlineData("webp", 8)]
    public void Gamma_2_2_with_the_sRGB_primaries_is_converted(string format, int depth)
    {
        byte[] plain = Plain(format, depth);
        SKColorSpace gamma = SKColorSpace.CreateRgb(SKColorSpaceTransferFn.TwoDotTwo, SKColorSpaceXyz.Srgb);
        DecodedImage expected = ColorConversion.Convert(Decode(plain, depth), gamma, RgbColorSpace.Srgb);

        AssertNear(expected, Decode(WithProfile(plain, Icc("RGB ", Gamma22)), depth));
        Assert.NotEqual(Samples(Decode(plain, depth)), Samples(expected));
        Assert.Empty(_notes);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void The_colour_chunks_of_a_png_are_applied(int depth)
    {
        byte[] plain = Plain("png", depth);
        DecodedImage stored = Decode(plain, depth);

        AssertChunks(RgbColorSpace.DisplayP3, ("cICP", [12, 13, 0, 1]));
        AssertChunks(RgbColorSpace.AdobeRgb, Gama(45455), Chrm(AdobeChroma));
        AssertChunks(RgbColorSpace.AdobeRgb, Chrm(AdobeChroma), Gama(45455));
        // The sRGB primaries with another gamma are not sRGB.
        SKColorSpace gamma = SKColorSpace.CreateRgb(new SKColorSpaceTransferFn(1.8f, 1, 0, 0, 0, 0, 0), SKColorSpaceXyz.Srgb);
        AssertNear(ColorConversion.Convert(stored, gamma, RgbColorSpace.Srgb), Decode(WithChunks(plain, Gama(55556), Chrm(SrgbChroma)), depth));
        // All four codes of the SDR curve of Rec.709 and Rec.2020 mean the same curve.
        foreach (byte curve in new byte[] { 1, 6, 14, 15 }) AssertChunks(RgbColorSpace.Rec2020, ("cICP", [9, curve, 0, 1]));

        // As today: alone they say too little.
        AssertChunks(RgbColorSpace.Srgb, Gama(55556));
        AssertChunks(RgbColorSpace.Srgb, Chrm(AdobeChroma));
        Assert.Empty(_notes);

        void AssertChunks(RgbColorSpace space, params (string, byte[])[] chunks)
        {
            byte[] file = WithChunks(plain, chunks);
            AssertSame(stored with { ColorSpace = space }, Decode(file, depth, wanted: null));
            AssertNear(ColorConversion.Convert(stored, ColorConversion.Skia(space), RgbColorSpace.Srgb), Decode(file, depth));
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void The_chunk_that_says_most_goes_first(int depth)
    {
        byte[] plain = Plain("png", depth);
        (string, byte[]) cicp = ("cICP", [12, 13, 0, 1]), iccp = Iccp(IccProfile.For(RgbColorSpace.ProPhotoRgb)), srgb = ("sRGB", [0]);
        (string, byte[])[] gamma = [Gama(45455), Chrm(AdobeChroma)];

        AssertSpace(RgbColorSpace.DisplayP3, [cicp, iccp, srgb, .. gamma]);
        AssertSpace(RgbColorSpace.ProPhotoRgb, [iccp, srgb, .. gamma]);
        AssertSpace(RgbColorSpace.Srgb, [srgb, .. gamma]);
        AssertSpace(RgbColorSpace.AdobeRgb, gamma);
        // Codes that mige does not know say nothing.
        foreach (byte[] codes in new byte[][] { [2, 2, 0, 1], [12, 13, 1, 1], [12, 13, 0, 0], [12, 13] })
        {
            AssertSpace(RgbColorSpace.ProPhotoRgb, [("cICP", codes), iccp, srgb, .. gamma]);
            AssertSpace(RgbColorSpace.Srgb, [("cICP", codes), srgb, .. gamma]);
            AssertSpace(RgbColorSpace.AdobeRgb, [("cICP", codes), .. gamma]);
        }

        Assert.Empty(_notes);

        void AssertSpace(RgbColorSpace expected, (string, byte[])[] chunks)
        {
            Assert.Equal(expected, Decode(WithChunks(plain, chunks), depth, wanted: null).ColorSpace);
            Assert.Equal(expected, Decode(WithChunks(plain, [.. Enumerable.Reverse(chunks)]), depth, wanted: null).ColorSpace);
        }
    }

    /// <summary>Profiles that cannot be used for an RGB image, with a part of the reason.</summary>
    private static List<(byte[] Profile, string Reason)> Unusable()
    {
        byte[] other = [.. P3], notAProfile = [.. P3];
        "Lab "u8.CopyTo(other.AsSpan(16));
        notAProfile[36] = 0;
        return
        [
            (CmykProfile, "it is a CMYK one"),
            (other, "it does not fit"),
            (Icc("GRAY", Gamma22), "it does not fit"),
            (Icc("RGB ", Table(256, v => Math.Pow(v, 1.8))), "with a matrix and one curve"),
            (Icc("RGB ", curve: null), "it is damaged or incomplete"),
            (notAProfile, "it is damaged"),
            (Icc("RGB ", [.. Gamma22[..12], 0xFF, 0, 0, 0]), "it is damaged"), // gamma 255: all black
            (Icc("RGB ", [.. "para"u8, 0, 0, 0, 0, 0, 1, 0, 0, .. BigEndian(300 << 16), .. BigEndian(200 << 16), .. BigEndian(1 << 16)]), "it is damaged"), // infinite
            (Dark, "it is damaged"),
            .. new[] { 0, 1, 40, 131, 200, P3.Length - 1 }.Select(length => (P3[..length], "it is damaged")),
        ];
    }

    [Theory]
    [InlineData("jpg", 8)]
    [InlineData("png", 8)]
    [InlineData("png", 16)]
    [InlineData("webp", 8)]
    public void An_unusable_profile_leaves_the_numbers_with_a_note(string format, int depth)
    {
        byte[] plain = Plain(format, depth);
        foreach (var (profile, reason) in Unusable())
        {
            AssertUnusable(plain, WithProfile(plain, profile), depth, reason);
            if (depth == 16) AssertUnusable(plain, WithProfile(plain, profile), 8, reason);
        }
    }

    // Skia ignores these, so mige does too, but says so. With tables Skia would convert the transparent ones itself.
    [Theory]
    [InlineData("png")]
    [InlineData("webp")]
    [InlineData("transparent png")]
    [InlineData("transparent webp")]
    public void A_profile_that_the_file_does_not_announce_is_not_used(string format)
    {
        byte[] plain = Plain(format, 8);
        foreach (byte[] profile in new[] { P3, Icc("RGB ", Table(256, v => v * v)) })
        {
            if (format.EndsWith("png"))
            {
                AssertUnusable(plain, WithChunks(plain, ("iCCP", Iccp(profile).Data[1..])), 8, "it is damaged"); // no name
                AssertUnusable(plain, WithChunks(plain, ("iCCP", [.. new byte[79].Select(_ => (byte)'x'), .. Iccp(profile).Data])), 8, "it is damaged");
                continue;
            }

            byte[] file = WithProfile(plain, profile);
            file[20] &= 0xDF; // the flag in the VP8X chunk
            AssertUnusable(plain, file, 8, "the header of the file does not mention it");
        }
    }

    [Fact]
    public void A_raw_profile_follows_the_same_rules()
    {
        var image = new DecodedImage(1, 1, [60, 160, 70]);
        Assert.Same(image.Pixels, ColorConversion.FromIcc(image, null, RgbColorSpace.Srgb, _notes.Add).Pixels);
        Assert.Equal([0, 163, 55], ColorConversion.FromIcc(image, P3, RgbColorSpace.Srgb, _notes.Add).Pixels);
        Assert.Equal(RgbColorSpace.DisplayP3, ColorConversion.FromIcc(image, P3, null, _notes.Add).ColorSpace);
        Assert.Empty(_notes);

        foreach (var (profile, reason) in Unusable())
        {
            DecodedImage result = ColorConversion.FromIcc(image, profile, RgbColorSpace.DisplayP3, _notes.Add);
            string note = Assert.Single(_notes);
            Assert.StartsWith(NotUsed, note);
            Assert.True(note.Contains(reason), $"{note} ({reason})");
            Assert.Same(image.Pixels, result.Pixels);
            Assert.Equal(RgbColorSpace.Srgb, result.ColorSpace);
            _notes.Clear();
        }
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void Unusable_colour_chunks_of_a_png_leave_the_numbers_with_a_note(int depth)
    {
        byte[] plain = Plain("png", depth);
        byte[] whole = Iccp(P3).Data;

        AssertUnusable(plain, WithChunks(plain, ("cICP", [9, 16, 0, 1])), depth, "HDR");
        AssertUnusable(plain, WithChunks(plain, ("cICP", [9, 18, 0, 1]), Iccp(P3)), depth, "HDR");
        AssertUnusable(plain, WithChunks(plain, ("cICP", [2, 2, 0, 1])), depth, "cICP");
        AssertUnusable(plain, WithChunks(plain, ("cICP", [2, 2, 0, 1]), Gama(45455)), depth, "cICP");
        AssertUnusable(plain, WithChunks(plain, ("cICP", [2, 2, 0, 1]), ("iCCP", [])), depth, "damaged");
        AssertUnusable(plain, WithChunks(plain, ("cICP", [12, 13, 1, 1])), depth, "cICP"); // not RGB
        AssertUnusable(plain, WithChunks(plain, ("cICP", [12, 13, 0, 0])), depth, "cICP"); // not the full range
        AssertUnusable(plain, WithChunks(plain, ("cICP", [12, 13])), depth, "cICP");
        AssertUnusable(plain, WithChunks(plain, ("iCCP", whole[..40])), depth, "damaged");
        AssertUnusable(plain, WithChunks(plain, ("iCCP", [(byte)'x', 0])), depth, "damaged");
        AssertUnusable(plain, WithChunks(plain, ("iCCP", [(byte)'x', 0, 1, .. whole[3..]])), depth, "damaged"); // an unknown compression
        AssertUnusable(plain, WithChunks(plain, ("iCCP", new byte[100])), depth, "damaged");
        AssertUnusable(plain, WithChunks(plain, ("iCCP", [.. Enumerable.Repeat((byte)'x', 200)])), depth, "damaged"); // no end of the name
        AssertUnusable(plain, WithChunks(plain, ("iCCP", [])), depth, "damaged");
        AssertUnusable(plain, WithChunks(plain, Gama(0), Chrm(AdobeChroma)), depth, "damaged");
        AssertUnusable(plain, WithChunks(plain, Gama(45455), Chrm(new uint[8])), depth, "damaged");
        AssertUnusable(plain, WithChunks(plain, ("gAMA", [1]), Chrm(AdobeChroma)), depth, "damaged");
        // Numbers that make every picture black, white or wrong.
        foreach (uint gamma in new[] { 1u, 0xFFFFFFFF }) AssertUnusable(plain, WithChunks(plain, Gama(gamma), Chrm(SrgbChroma)), depth, "damaged");
        foreach (uint[] white in new uint[][] { [31270, 0], [0, 0], [31270, 1], [0, 32900], [90000, 90000] })
            AssertUnusable(plain, WithChunks(plain, Gama(45455), Chrm([.. white, .. SrgbChroma[2..]])), depth, "damaged");
        AssertUnusable(plain, WithChunks(plain, Gama(45455), Chrm([.. SrgbChroma[..2], 0xFFFFFFFF, .. SrgbChroma[3..]])), depth, "damaged");
    }

    [Fact]
    public void A_profile_that_unpacks_to_very_much_is_not_read_whole()
    {
        byte[] plain = Plain("png", 8), bomb = WithChunks(plain, Iccp(new byte[200_000_000]));

        long before = GC.GetAllocatedBytesForCurrentThread();
        AssertUnusable(plain, bomb, 8, "too large");
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 300_000_000); // three decodes
    }

    [Fact]
    public void A_note_without_a_file_name_names_only_the_decoder()
    {
        byte[] file = WithProfile(Plain("png", 8), P3[..200]);
        new CommonImageDecoder(_notes.Add).Decode(new MemoryStream(file), new DecodeContext());

        Assert.StartsWith("Common decoder: " + NotUsed, Assert.Single(_notes));
        new CommonImageDecoder().Decode(new MemoryStream(file)); // nobody listens
    }

    [Fact]
    public void Without_a_callback_the_converter_says_that_the_space_is_another()
    {
        string dir = Directory.CreateTempSubdirectory("mige-test-tagged-").FullName;
        try
        {
            string input = Path.Combine(dir, "a.png");
            File.WriteAllBytes(input, WithProfile(Plain("png", 8), P3[..200]));
            var encoders = new EncoderRegistry();
            encoders.Register(new PngImageEncoder());
            List<string> Notes(CommonImageDecoder decoder)
            {
                var decoders = new DecoderRegistry();
                decoders.Register(decoder);
                var notes = new List<string>();
                new ImageConverter(decoders, encoders).Convert(
                    input, Path.Combine(dir, "b.png"), null, new EncodeOptions(ColorSpace: RgbColorSpace.DisplayP3), notes.Add);
                return notes;
            }

            Assert.Equal(["a.png: not converted to Display P3, so the output is in sRGB"], Notes(new CommonImageDecoder()));
            Assert.Empty(Notes(new CommonImageDecoder(_notes.Add)));
            Assert.Single(_notes);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    [Fact]
    public void A_jpeg_profile_in_several_pieces_is_put_together()
    {
        byte[] plain = Plain("jpg", 8);
        // Longer than one segment holds. The header says how long the profile is, so the zeros belong to it.
        byte[] large = [.. P3, .. new byte[150_000]];
        BinaryPrimitives.WriteInt32BigEndian(large, large.Length);
        byte[][] pieces = [.. large.Chunk(60_000)];
        Assert.Equal(3, pieces.Length);

        AssertP3(Segment(1, 3, pieces[0]), Segment(2, 3, pieces[1]), Segment(3, 3, pieces[2]));
        AssertP3(Segment(3, 3, pieces[2]), Segment(1, 3, pieces[0]), Segment(2, 3, pieces[1]));
        // Other APP2 data, and fill bytes before a marker.
        AssertP3([0xFF, 0xE2, 0, 6, .. "MPF\0"u8], [0xFF, 0xFF, .. Segment(1, 1, P3)]);

        AssertUnusable(plain, With(Segment(1, 3, pieces[0]), Segment(3, 3, pieces[2])), 8, "damaged");
        AssertUnusable(plain, With(Segment(1, 2, P3), Segment(1, 2, P3)), 8, "damaged");
        AssertUnusable(plain, With(Segment(0, 1, P3)), 8, "damaged");
        AssertUnusable(plain, With(Segment(1, 1, P3), Segment(1, 1, P3)), 8, "damaged");

        // More pieces than there are numbers for: only the first are kept.
        byte[] many = With([.. Enumerable.Range(1, 3000).Select(i => Segment((byte)i, 255, new byte[60_000]))]);
        long before = GC.GetAllocatedBytesForCurrentThread();
        AssertUnusable(plain, many, 8, "damaged");
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 100_000_000); // three decodes

        byte[] With(params byte[][] segments) => [.. plain[..2], .. segments.SelectMany(s => s), .. plain[2..]];
        void AssertP3(params byte[][] segments) =>
            AssertSame(Decode(plain) with { ColorSpace = RgbColorSpace.DisplayP3 }, Decode(With(segments), 8, wanted: null));
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("png")]
    public void A_grey_image_uses_the_curve_of_a_grey_profile(string format)
    {
        byte[] plain = format == "jpg"
            ? SkiaImageReaderTests.Encode(SKColorType.Gray8, SKEncodedImageFormat.Jpeg, null)
            : Png(0, 8, [.. Enumerable.Range(0, 256).Prepend(0).Select(v => (byte)v)], 256, 1);
        DecodedImage stored = Decode(plain);

        SKColorSpace gamma = SKColorSpace.CreateRgb(SKColorSpaceTransferFn.TwoDotTwo, SKColorSpaceXyz.Srgb);
        DecodedImage image = Decode(WithProfile(plain, Icc("GRAY", Gamma22)));
        AssertNear(ColorConversion.Convert(stored, gamma, RgbColorSpace.Srgb), image);
        Assert.NotEqual(stored.Pixels, image.Pixels);
        Assert.All(image.Pixels.Chunk(3), p => Assert.True(p[0] == p[1] && p[1] == p[2]));

        // The curve of sRGB keeps the bytes; an RGB profile is taken too.
        Assert.Equal(stored.Pixels, Decode(WithProfile(plain, Icc("GRAY", SrgbTable)), 8, wanted: null).Pixels);
        Assert.Equal(RgbColorSpace.DisplayP3, Decode(WithProfile(plain, P3), 8, wanted: null).ColorSpace);
        Assert.Empty(_notes);
        AssertUnusable(plain, WithProfile(plain, P3[..200]), 8, "damaged");
    }

    // Skia converts these to sRGB itself (not the usual photo, whose numbers it gives as they are), so a note that
    // the numbers were kept would be wrong. The grey profiles of Photoshop are such ones.
    [Theory]
    [InlineData("grey jpg")]
    [InlineData("grey png")]
    [InlineData("transparent png")]
    [InlineData("transparent webp")]
    public void A_profile_with_tables_that_Skia_uses_itself_is_not_applied_again(string kind)
    {
        byte[] plain = Plain(kind, 8);
        byte[] table = Table(256, v => v * v), file = WithProfile(plain, Icc(kind.StartsWith("grey") ? "GRAY" : "RGB ", table));
        DecodedImage today = ExifOrientationTests.Plain(file);
        Assert.NotEqual(ExifOrientationTests.Plain(plain).Pixels, today.Pixels);

        AssertSame(today, Decode(file));
        AssertSame(today, Decode(file, 8, wanted: null));
        AssertSame(ColorConversion.Convert(today, SKColorSpace.CreateSrgb(), RgbColorSpace.DisplayP3), Decode(file, 8, RgbColorSpace.DisplayP3));
        Assert.Empty(_notes);

        // Skia does not know a cICP, so the tables come first here.
        if (kind.EndsWith("png"))
        {
            foreach (byte[] codes in new byte[][] { [12, 13, 0, 1], [9, 16, 0, 1], [2, 2, 0, 1] }) AssertSame(today, Decode(WithChunks(file, ("cICP", codes))));
            Assert.Empty(_notes);
        }

        // Skia ignores an RGB profile in a grey PNG, which the standard forbids.
        if (kind == "grey png") AssertUnusable(plain, WithProfile(plain, Icc("RGB ", table)), 8, "with a matrix and one curve");
    }

    // A profile changes neither black nor white, so there is nothing to say, also when Skia ignores it.
    [Theory]
    [InlineData(0, "GRAY")]
    [InlineData(0, "RGB ")]
    [InlineData(6, "RGB ")]
    public void A_black_and_white_picture_needs_no_note_about_tables(int colourType, string kind)
    {
        // Black and white, and with alpha also a colour that cannot be seen, and a white that can be seen in part.
        byte[] row = colourType == 0 ? [0, 0, 255, 255, 0] : [0, 0, 0, 0, 255, 255, 255, 255, 255, 60, 160, 70, 0, 255, 255, 255, 128];
        byte[] file = Png(colourType, 8, row, 4, 1, Iccp(Icc(kind, Table(256, v => v * v))));

        Assert.Equal(colourType == 0 ? [0, 0, 0, 255, 255, 255, 255, 255, 255, 0, 0, 0] : [0, 0, 0, 255, 255, 255, 0, 0, 0, 255, 255, 255], Decode(file).Pixels);
        Assert.Empty(_notes);
    }

    [Fact]
    public void A_cmyk_jpeg_keeps_its_pixels()
    {
        byte[] plain = SkiaImageReaderTests.Cmyk(SkiaImageReaderTests.Encode(SKColorType.Gray8, SKEncodedImageFormat.Jpeg, null));
        Assert.Equal(ExifOrientationTests.Plain(plain).Pixels, Decode(plain).Pixels);
        Assert.Empty(_notes);

        AssertUnusable(plain, WithProfile(plain, CmykProfile), 8, "CMYK");
        AssertUnusable(plain, WithProfile(plain, P3), 8, "CMYK");
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("webp")]
    public void A_turned_photo_with_a_profile_is_turned_and_converted_once(string format)
    {
        for (int orientation = 1; orientation <= 8; orientation++)
        {
            byte[] plain = OrientedImages.Create(format, 37, 21, orientation);
            DecodedImage upright = ExifOrientationTests.Turned(ExifOrientationTests.Plain(plain), orientation);

            AssertSame(ColorConversion.Convert(upright, ColorConversion.Skia(RgbColorSpace.AdobeRgb), RgbColorSpace.Srgb),
                Decode(WithProfile(plain, IccProfile.For(RgbColorSpace.AdobeRgb))));
        }

        Assert.Empty(_notes);
    }

    [Theory]
    [InlineData("jpg", 8)]
    [InlineData("png", 8)]
    [InlineData("png", 16)]
    [InlineData("webp", 8)]
    [InlineData("grey jpg", 8, "GRAY")]
    [InlineData("grey png", 8, "GRAY")]
    [InlineData("transparent png", 8, "RGB ")]
    [InlineData("transparent png", 8, "RGB ", true)]
    [InlineData("transparent webp", 8, "RGB ")]
    public void Any_stream_gives_the_same_image(string format, int depth, string? tables = null, bool cicp = false)
    {
        byte[] file = WithProfile(Plain(format, depth), tables is null ? P3 : Icc(tables, Table(256, v => v * v)));
        if (cicp) file = WithChunks(file, ("cICP", [12, 13, 0, 1]));
        DecodedImage expected = Decode(file, depth);
        Assert.NotEqual(Samples(Decode(Plain(format, depth), depth)), Samples(expected));

        AssertSame(expected, Decode(new ExifOrientationTests.ForwardOnly(file), depth));
        AssertSame(expected, Decode(new MemoryStream([1, 2, 3, .. file]) { Position = 3 }, depth));
        Assert.Empty(_notes);
    }

    // The colour is read before the image, so it must not meet a damaged file with an error of its own.
    [Theory]
    [InlineData("jpg", 8)]
    [InlineData("png", 8)]
    [InlineData("png", 16)]
    [InlineData("webp", 8)]
    public void A_cut_off_file_is_an_image_or_the_usual_error(string format, int depth)
    {
        byte[] plain = Plain(format, depth), file = WithProfile(plain, P3);
        for (int length = 0; length < file.Length - plain.Length + 100; length++)
        {
            byte[] cut = file[..length];
            DecodedImage? before = Try(() => SkiaImageReader.Decode(new MemoryStream(cut), depth));
            DecodedImage? now = Try(() => Decode(cut, depth));
            Assert.Equal(before is null, now is null);
        }

        static DecodedImage? Try(Func<DecodedImage> decode)
        {
            try { return decode(); }
            catch (MigeConversionException) { return null; }
        }
    }

    // heif-dec's PNG goes this way; its colour is the business of the HEIF decoder.
    [Fact]
    public void The_reader_without_a_context_leaves_the_numbers()
    {
        byte[] plain = Plain("png", 8);
        Assert.Equal(Decode(plain).Pixels, SkiaImageReader.Decode(new MemoryStream(WithProfile(plain, P3)), 8).Pixels);
    }

    [Fact]
    public async Task A_batch_converts_each_file_from_its_own_space()
    {
        string dir = Directory.CreateTempSubdirectory().FullName;
        try
        {
            RgbColorSpace[] spaces = Enum.GetValues<RgbColorSpace>();
            var decoders = new DecoderRegistry();
            decoders.Register(new CommonImageDecoder(note => { lock (_notes) _notes.Add(note); }));
            var encoders = new EncoderRegistry();
            encoders.Register(new PngImageEncoder());
            var items = new List<BatchWorkItem>();
            byte[] plain = Plain("png", 8);
            foreach (RgbColorSpace space in spaces)
            {
                File.WriteAllBytes(Path.Combine(dir, $"{space}.png"), WithProfile(plain, IccProfile.For(space)));
                items.Add(new BatchWorkItem(Path.Combine(dir, $"{space}.png"), Path.Combine(dir, "out", $"{space}.png")));
            }

            Directory.CreateDirectory(Path.Combine(dir, "out"));
            BatchResult result = await new BatchConverter(decoders, encoders).ConvertBatchAsync(items, "png");

            Assert.Empty(result.Failures);
            Assert.Empty(_notes);
            DecodedImage stored = Decode(plain);
            foreach (RgbColorSpace space in spaces)
            {
                Assert.Equal(ColorConversion.Convert(stored, ColorConversion.Skia(space), RgbColorSpace.Srgb).Pixels,
                    Decode(File.ReadAllBytes(Path.Combine(dir, "out", $"{space}.png"))).Pixels);
            }
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }

    private DecodedImage Decode(byte[] file, int depth = 8, RgbColorSpace? wanted = RgbColorSpace.Srgb) => Decode(new MemoryStream(file), depth, wanted);

    private DecodedImage Decode(Stream stream, int depth, RgbColorSpace? wanted = RgbColorSpace.Srgb) =>
        new CommonImageDecoder(_notes.Add).Decode(stream, new DecodeContext(Path.Combine("folder", "photo.x"), depth, wanted));

    private void AssertUnusable(byte[] plain, byte[] file, int depth, string reason)
    {
        Array stored = Samples(Decode(plain, depth));
        Assert.Empty(_notes);
        foreach (RgbColorSpace? wanted in new RgbColorSpace?[] { RgbColorSpace.Srgb, RgbColorSpace.DisplayP3, null })
        {
            DecodedImage image = Decode(file, depth, wanted);
            string note = Assert.Single(_notes);
            Assert.StartsWith("Common decoder: photo.x: " + NotUsed, note);
            Assert.True(note.Contains(reason), $"{note} ({reason})");
            Assert.EndsWith("; the numbers are kept as they are, as sRGB", note);
            Assert.Equal(stored, Samples(image));
            Assert.Equal(RgbColorSpace.Srgb, image.ColorSpace);
            _notes.Clear();
        }
    }

    private static Array Samples(DecodedImage image) => image.BitDepth == 16 ? image.Pixels16 : image.Pixels;

    internal static void AssertSame(DecodedImage expected, DecodedImage actual)
    {
        Assert.Equal(expected.ToString(), actual.ToString()); // size, depth and space
        Assert.Equal(Samples(expected), Samples(actual));
    }

    // A chunk or a profile rounds the numbers of the space: at most 1 code of 255, and 128 of 65535, near black.
    private static void AssertNear(DecodedImage expected, DecodedImage actual)
    {
        Assert.Equal(expected.ToString(), actual.ToString());
        int worst = Samples(expected).Cast<IConvertible>()
            .Zip(Samples(actual).Cast<IConvertible>(), (e, a) => Math.Abs(e.ToInt32(null) - a.ToInt32(null))).Max();
        Assert.True(worst <= (expected.BitDepth == 16 ? 128 : 1), $"{worst} codes");
    }

    private static readonly ushort[] Samples16 = [.. Enumerable.Range(0, Width * Height * 3).Select(i => (ushort)(i * 40503L))];

    private static byte[] Plain(string format, int depth) => format switch
    {
        "png" when depth == 16 => Png(2, 16, Rows16(), Width, Height),
        "png" => SkiaImageReaderTests.Encode(SKColorType.Rgba8888, SKEncodedImageFormat.Png, null),
        "jpg" => SkiaImageReaderTests.Encode(SKColorType.Rgba8888, SKEncodedImageFormat.Jpeg, null),
        "grey png" => SkiaImageReaderTests.Encode(SKColorType.Gray8, SKEncodedImageFormat.Png, null),
        "grey jpg" => SkiaImageReaderTests.Encode(SKColorType.Gray8, SKEncodedImageFormat.Jpeg, null),
        "transparent png" => Transparent(SKEncodedImageFormat.Png),
        "transparent webp" => Transparent(SKEncodedImageFormat.Webp),
        _ => OrientedImages.Create("webp", Width, Height, 1), // already an extended file
    };

    // WebP without a loss, so that it has a VP8L chunk; the test makes an extended file of it.
    internal static byte[] Transparent(SKEncodedImageFormat format)
    {
        using var bitmap = new SKBitmap(new SKImageInfo(Width, Height, SKColorType.Rgba8888, SKAlphaType.Unpremul));
        for (int i = 0; i < Width * Height; i++) bitmap.SetPixel(i % Width, i / Width, new SKColor((byte)(i * 7), (byte)(i * 13), (byte)(i * 29), (byte)(i | 128)));
        using SKData data = bitmap.Encode(format, 100);
        byte[] file = data.ToArray();
        if (format == SKEncodedImageFormat.Png || file[15] == 'X') return file;
        byte[] body = [.. "WEBPVP8X"u8, 10, 0, 0, 0, 0x10, 0, 0, 0, Width - 1, 0, 0, Height - 1, 0, 0, .. file[12..]];
        return [.. "RIFF"u8, .. BitConverter.GetBytes(body.Length), .. body];
    }

    // Each row starts with its filter, none.
    private static byte[] Rows16() =>
        [.. Samples16.Chunk(Width * 3).SelectMany(row => row.SelectMany(s => new[] { (byte)(s >> 8), (byte)s }).Prepend((byte)0))];

    private static byte[] WithProfile(byte[] file, byte[] profile)
    {
        if (file[0] == 0xFF) return [.. file[..2], .. Segment(1, 1, profile), .. file[2..]];
        if (file[0] == 0x89) return WithChunks(file, Iccp(profile));

        // The profile comes right after the VP8X chunk, whose first byte says that there is one.
        byte[] chunk = [.. "ICCP"u8, .. BitConverter.GetBytes(profile.Length), .. profile, .. new byte[profile.Length % 2]];
        byte[] result = [.. file[..30], .. chunk, .. file[30..]];
        result[20] |= 0x20;
        BitConverter.GetBytes(result.Length - 8).CopyTo(result, 4);
        return result;
    }

    // An APP2 segment.
    private static byte[] Segment(byte number, byte count, byte[] piece)
    {
        int length = piece.Length + 16;
        return [0xFF, 0xE2, (byte)(length >> 8), (byte)length, .. "ICC_PROFILE\0"u8, number, count, .. piece];
    }

    internal static byte[] WithChunks(byte[] png, params (string Type, byte[] Data)[] chunks) =>
        [.. png[..33], .. chunks.SelectMany(c => Chunk(c.Type, c.Data)), .. png[33..]];

    internal static (string Type, byte[] Data) Iccp(byte[] profile) => ("iCCP", [(byte)'x', 0, 0, .. Compress(profile)]);

    private static (string Type, byte[] Data) Gama(uint value) => ("gAMA", BigEndian(value));

    private static (string Type, byte[] Data) Chrm(uint[] values) => ("cHRM", [.. values.SelectMany(BigEndian)]);

    internal static byte[] Png(int colourType, int depth, byte[] rows, int width, int height, params (string, byte[])[] chunks) => WithChunks(
    [
        0x89, .. "PNG\r\n"u8, 0x1A, (byte)'\n',
        .. Chunk("IHDR", [.. BigEndian((uint)width), .. BigEndian((uint)height), (byte)depth, (byte)colourType, 0, 0, 0]),
        .. Chunk("IDAT", Compress(rows)), .. Chunk("IEND", []),
    ], chunks);

    private static byte[] Chunk(string type, byte[] data)
    {
        byte[] body = [.. Encoding.ASCII.GetBytes(type), .. data];
        return [.. BigEndian((uint)data.Length), .. body, .. BigEndian(PngReader.Crc32(body))];
    }

    private static byte[] Compress(byte[] bytes)
    {
        var data = new MemoryStream();
        using (var zlib = new ZLibStream(data, CompressionLevel.Optimal)) zlib.Write(bytes);
        return data.ToArray();
    }

    private static byte[] BigEndian(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

    private static byte[] CmykProfile => [.. P3[..16], .. "CMYK"u8, .. P3[20..]];

    // Its three colours, from byte 236 on, are a thousandth of what they should be.
    private static byte[] Dark
    {
        get
        {
            byte[] icc = Icc("RGB ", Gamma22);
            for (int at = 236; at < 296; at += 20)
            {
                Assert.True(icc.AsSpan(at).StartsWith("XYZ "u8));
                for (int i = at + 8; i < at + 20; i += 4) BigEndian(BinaryPrimitives.ReadUInt32BigEndian(icc.AsSpan(i)) / 1000).CopyTo(icc, i);
            }

            return icc;
        }
    }

    private static byte[] Gamma22 => [.. "curv"u8, 0, 0, 0, 0, 0, 0, 0, 1, 2, 0x33, 0, 0];

    // The sRGB profile that most programs embed has its curve as a table of 1024 numbers.
    private static byte[] SrgbTable => Table(1024, v => v <= 0.04045 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4));

    internal static byte[] Table(int count, Func<double, double> curve) =>
    [
        .. "curv"u8, 0, 0, 0, 0, .. BigEndian((uint)count),
        .. Enumerable.Range(0, count).Select(i => (int)Math.Round(65535 * curve(i / (count - 1.0)))).SelectMany(v => new[] { (byte)(v >> 8), (byte)v }),
    ];

    /// <summary>A version 2 profile with the sRGB primaries, of the kind "RGB " or "GRAY". Without a curve it has only a white.</summary>
    internal static byte[] Icc(string kind, byte[]? curve)
    {
        var tags = new List<(string Name, byte[] Data)> { ("wtpt", Xyz(0xF6D6, 0x10000, 0xD32D)) };
        if (curve is not null && kind == "GRAY") tags.Add(("kTRC", curve));
        if (curve is not null && kind != "GRAY")
        {
            tags.AddRange([("rXYZ", Xyz(0x6FA2, 0x38F5, 0x0390)), ("gXYZ", Xyz(0x6299, 0xB785, 0x18DA)), ("bXYZ", Xyz(0x24A0, 0x0F84, 0xB6CF))]);
            tags.AddRange([("rTRC", curve), ("gTRC", curve), ("bTRC", curve)]);
        }

        var table = new List<byte>(BigEndian((uint)tags.Count));
        var data = new List<byte>();
        int start = 128 + 4 + 12 * tags.Count;
        foreach (var (name, bytes) in tags)
        {
            table.AddRange([.. Encoding.ASCII.GetBytes(name), .. BigEndian((uint)(start + data.Count)), .. BigEndian((uint)bytes.Length)]);
            data.AddRange(bytes);
        }

        var header = new byte[128];
        BigEndian((uint)(start + data.Count)).CopyTo(header, 0);
        header[8] = 2;
        Encoding.ASCII.GetBytes($"mntr{kind}XYZ ").CopyTo(header, 12);
        "acsp"u8.CopyTo(header.AsSpan(36));
        Xyz(0xF6D6, 0x10000, 0xD32D)[8..].CopyTo(header, 68);
        return [.. header, .. table, .. data];

        static byte[] Xyz(uint x, uint y, uint z) => [.. "XYZ "u8, 0, 0, 0, 0, .. BigEndian(x), .. BigEndian(y), .. BigEndian(z)];
    }
}
