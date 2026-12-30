using System.Buffers.Binary;
using System.Text;
using Mige.Codecs.Common;
using Mige.Codecs.Heif;
using Mige.Core;
using Mige.Tests.Support;
using SkiaSharp;
using HeifExampleFactAttribute = Mige.Tests.Codecs.HeifMainImageTests.HeifExampleFactAttribute;

namespace Mige.Tests.Codecs;

/// <summary>The colour boxes of a HEIC, with the stand-in for heif-dec, and with the real one where it is.</summary>
[Collection(ToolPathCollection.Name)]
public sealed class HeifColourTests : IDisposable
{
    private const string Kept = "; the numbers are kept as they are, as sRGB";
    private const string NotRead = "the colour boxes of the file cannot be read: ";

    private static readonly byte[] P3 = IccProfile.For(RgbColorSpace.DisplayP3);
    private static readonly byte[] Adobe = IccProfile.For(RgbColorSpace.AdobeRgb);
    private static readonly byte[] P3Box = HeifBoxes.Nclx(12, 13);
    private static readonly byte[] Rec2020Box = HeifBoxes.Nclx(9, 14, 9);

    // Three pixels, the first one the P3 green that is (0, 163, 55) in sRGB.
    private static readonly byte[] Png8 = TaggedInputTests.Png(2, 8, [0, 60, 160, 70, 200, 40, 90, 12, 130, 250], 3, 1);

    // The low bytes differ from the high ones, so a way through 8 bits shows.
    private static readonly byte[] Png16 = TaggedInputTests.Png(
        2, 16, [0, 60, 7, 160, 91, 70, 200, 200, 3, 40, 77, 90, 145, 12, 33, 130, 201, 250, 18], 3, 1);

    private readonly string _folder = Directory.CreateTempSubdirectory("mige-test-heif-colour-").FullName;
    private readonly List<string> _notes = [];

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    public static TheoryData<string, RgbColorSpace> Usable => new()
    {
        { "prof", RgbColorSpace.AdobeRgb },
        { "rICC", RgbColorSpace.AdobeRgb },
        { "prof sRGB", RgbColorSpace.Srgb },
        { "12/13", RgbColorSpace.DisplayP3 },
        { "nclc 12/13", RgbColorSpace.DisplayP3 },
        { "12/2", RgbColorSpace.DisplayP3 }, // an unspecified half is that of sRGB
        { "9/1", RgbColorSpace.Rec2020 },
        { "9/14", RgbColorSpace.Rec2020 },
        { "9/15", RgbColorSpace.Rec2020 },
        { "1/13", RgbColorSpace.Srgb },
        { "2/13", RgbColorSpace.Srgb },
        { "1/2", RgbColorSpace.Srgb },
        { "1/1", RgbColorSpace.Srgb }, // the curves of cameras, for pictures that are meant for a display
        { "1/6", RgbColorSpace.Srgb },
        { "1/14", RgbColorSpace.Srgb },
        { "1/15", RgbColorSpace.Srgb },
        { "2/2", RgbColorSpace.Srgb },
        { "none", RgbColorSpace.Srgb },
    };

    [Theory, MemberData(nameof(Usable))]
    public void The_colour_box_is_applied(string box, RgbColorSpace space)
    {
        byte[][] properties = box switch
        {
            "prof" or "rICC" => [HeifBoxes.Icc(Adobe, box)],
            "prof sRGB" => [HeifBoxes.Icc(IccProfile.For(RgbColorSpace.Srgb))],
            "none" => [],
            _ => [Codes(box)],
        };
        foreach (var (png, depth) in new[] { (Png8, 8), (Png16, 16) })
        {
            foreach (bool wide in new[] { false, true })
            {
                string path = Write(png, wide, properties);

                AssertNear(Converted(png, depth, space, RgbColorSpace.Srgb), Decode(path, depth));
                AssertNear(Converted(png, depth, space, RgbColorSpace.Rec2020), Decode(path, depth, RgbColorSpace.Rec2020));
                TaggedInputTests.AssertSame(Stored(png, depth) with { ColorSpace = space }, Decode(path, depth, wanted: null));
            }
        }

        Assert.Empty(_notes);

        static byte[] Codes(string box)
        {
            string[] codes = box.Split(' ')[^1].Split('/');
            return HeifBoxes.Nclx(int.Parse(codes[0]), int.Parse(codes[1]), kind: box.StartsWith("nclc") ? "nclc" : "nclx");
        }
    }

    [Fact]
    public void A_P3_green_becomes_the_sRGB_green_that_looks_the_same() =>
        Assert.Equal([0, 163, 55], Decode(Write(Png8, false, P3Box)).Pixels[..3]);

    [Theory]
    [InlineData(9, 16, "it is an HDR one (PQ or HLG)")]
    [InlineData(9, 18, "it is an HDR one (PQ or HLG)")]
    [InlineData(12, 99, "mige does not know the nclx codes 12/99")]
    [InlineData(268, 13, "mige does not know the nclx codes 268/13")] // 12 in its low byte
    [InlineData(12, 269, "mige does not know the nclx codes 12/269")]
    public void Codes_that_cannot_be_used_leave_the_numbers_with_a_note(int primaries, int curve, string reason)
    {
        AssertKept(HeifBoxes.Nclx(primaries, curve), $"colour profile not used: {reason}{Kept}");
    }

    // heif-dec leaves a profile that it finds wrong out of its PNG.
    [Fact]
    public void A_profile_that_cannot_be_used_leaves_the_numbers_with_a_note()
    {
        AssertKept(HeifBoxes.Icc(new byte[200]), $"colour profile not used: it is damaged{Kept}");
        AssertKept(HeifBoxes.Icc([]), $"colour profile not used: it is damaged{Kept}");
        AssertKept(HeifBoxes.Icc([.. P3[..16], .. "CMYK"u8, .. P3[20..]]), $"colour profile not used: it is a CMYK one{Kept}");
    }

    private void AssertKept(byte[] box, string note)
    {
        foreach (var (png, depth) in new[] { (Png8, 8), (Png16, 16) })
        {
            _notes.Clear();
            TaggedInputTests.AssertSame(Stored(png, depth), Decode(Write(png, false, box), depth));
            Assert.Equal(["Heif decoder: photo.heic: " + note], _notes);
        }
    }

    [Fact]
    public void The_profile_wins_over_the_codes()
    {
        byte[] icc = HeifBoxes.Icc(Adobe);
        DecodedImage expected = Converted(Png8, 8, RgbColorSpace.AdobeRgb, RgbColorSpace.Srgb);

        TaggedInputTests.AssertSame(expected, Decode(Write(Png8, false, P3Box, icc)));
        TaggedInputTests.AssertSame(expected, Decode(Write(Png8, false, icc, P3Box)));
        Assert.Empty(_notes);
    }

    // heif-dec takes the matrix from the last one, so the rest must come from there too.
    [Fact]
    public void Of_two_boxes_of_one_kind_the_last_counts()
    {
        Assert.Equal(RgbColorSpace.DisplayP3, Decode(Write(Png8, false, Rec2020Box, P3Box), wanted: null).ColorSpace);
        Assert.Equal(RgbColorSpace.Rec2020, Decode(Write(Png8, false, P3Box, Rec2020Box), wanted: null).ColorSpace);
    }

    // heif-dec copies the profile into its PNG, and a newer one can write the codes there.
    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void A_colour_in_the_png_too_is_applied_once(int depth)
    {
        byte[] plain = depth == 8 ? Png8 : Png16;
        byte[] withIcc = TaggedInputTests.WithChunks(plain, TaggedInputTests.Iccp(P3));
        byte[] withCodes = TaggedInputTests.WithChunks(plain, ("cICP", [12, 13, 0, 1]));
        DecodedImage expected = Converted(plain, depth, RgbColorSpace.DisplayP3, RgbColorSpace.Srgb);

        AssertNear(expected, Decode(Write(withIcc, false, HeifBoxes.Icc(P3)), depth));
        AssertNear(expected, Decode(Write(withCodes, false, P3Box), depth));
        // Without a box, what the PNG says counts.
        AssertNear(expected, Decode(Write(withIcc, false), depth));
        AssertNear(expected, Decode(Write(withCodes, false), depth));
        Assert.Empty(_notes);
    }

    // Skia converts such a picture itself, so its numbers are sRGB already and no note may say that they are not.
    [Fact]
    public void A_transparent_image_with_a_profile_with_tables_is_converted_once()
    {
        byte[] tables = TaggedInputTests.Icc("RGB ", TaggedInputTests.Table(256, v => Math.Pow(v, 1.8)));
        byte[] png = TaggedInputTests.WithChunks(TaggedInputTests.Transparent(SKEncodedImageFormat.Png), TaggedInputTests.Iccp(tables));

        TaggedInputTests.AssertSame(SkiaImageReader.Decode(new MemoryStream(png), 8), Decode(Write(png, false, HeifBoxes.Icc(tables))));
        Assert.Empty(_notes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void The_main_of_several_images_has_its_own_colour(bool wide)
    {
        string path = WriteSeveral(main: 2, wide);
        using var tool = new WorkingTool("images");

        AssertNear(Converted(Png8, 8, RgbColorSpace.Rec2020, RgbColorSpace.Srgb), DecodeFile(path));

        Assert.Equal(["Heif decoder: photo.heic: the file holds 4 images; converted the main one"], _notes);
        Assert.Equal(2, tool.Runs.Length);
    }

    // heif-dec gives the images by their ids, whatever the order in the file, without hidden ones and thumbnails.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Each_of_all_images_has_its_own_colour(bool wide)
    {
        List<DecodedImage> images = DecodeAll(WriteSeveral(main: 7, wide), wanted: null);

        Assert.Equal([RgbColorSpace.Rec2020, RgbColorSpace.Srgb, RgbColorSpace.DisplayP3, RgbColorSpace.Srgb], images.Select(image => image.ColorSpace));
        Assert.Equal([$"Heif decoder: photo.heic: image 4: colour profile not used: it is an HDR one (PQ or HLG){Kept}"], _notes);
    }

    /// <summary>Items 2 (Rec.2020), 5 (no colour), 7 (P3) and 300 (PQ), in another order, and some that do not count.</summary>
    private string WriteSeveral(uint main, bool wide) => WriteFile(main, wide,
        [
            new(300, 0, Png: Png8), new(7, 0, Png: Png8), new(1, 10, Hidden: true), new(5, 0, Png: Png8), new(2, 0, Png: Png8),
            new(3, null, Type: "Exif"), new(4, null, Type: "mime"), new(6, null, Type: "tmap"),
        ],
        HeifBoxes.Iprp([HeifBoxes.Box("ispe", new byte[12]), P3Box, Rec2020Box, HeifBoxes.Nclx(9, 16)], wide,
            (1, [1, 4]), (2, [1, 3]), (5, [1]), (7, [2, 1]), (300, [1, 4])));

    // The stand-in writes a thumbnail that is not hidden too, so the list of the images is asked for itself.
    [Theory]
    [InlineData("thmb")]
    [InlineData("auxl")]
    public void A_thumbnail_or_an_auxiliary_image_is_not_counted(string reference)
    {
        byte[] file = HeifFile(1, false, [new(1, 10), new(2, 20), new(3, 30)],
            HeifBoxes.Iprp([P3Box, Rec2020Box], false, (1, [1]), (3, [2])), HeifBoxes.Iref(false, ("cdsc", 3, [1]), (reference, 2, [1])));

        Assert.Equal(9, HeifColour.Read(new MemoryStream(file), index: 2, count: 2)!.Primaries);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_grid_without_a_colour_has_that_of_its_first_tile(bool wide)
    {
        byte[] iref = HeifBoxes.Iref(wide, ("thmb", 4, [1]), ("dimg", 1, [2, 3]));
        HeifItem[] items = [new(1, 0, Type: "grid", Png: Png8), new(2, 10, Hidden: true), new(3, 10, Hidden: true), new(4, 10, Hidden: true)];

        string tile = WriteFile(1, wide, items, HeifBoxes.Iprp([P3Box, Rec2020Box], wide, (2, [1]), (3, [2])), iref);
        Assert.Equal(RgbColorSpace.DisplayP3, Decode(tile, wanted: null).ColorSpace);

        string own = WriteFile(1, wide, items, HeifBoxes.Iprp([P3Box, Rec2020Box], wide, (1, [2]), (2, [1])), iref);
        Assert.Equal(RgbColorSpace.Rec2020, Decode(own, wanted: null).ColorSpace);

        string unspecified = WriteFile(1, wide, items, HeifBoxes.Iprp([P3Box, HeifBoxes.Nclx(2, 2)], wide, (1, [2]), (2, [1])), iref);
        Assert.Equal(RgbColorSpace.DisplayP3, Decode(unspecified, wanted: null).ColorSpace);
        Assert.Empty(_notes);
    }

    // For example an identity (iden) over a hidden grid.
    [Theory]
    [InlineData(2)]
    [InlineData(8)]
    public void The_colour_of_the_innermost_part_counts(int depth)
    {
        byte[] file = Nested(depth, [.. Enumerable.Range(1, depth).Select(i => ("dimg", (uint)i, new[] { (uint)i + 1 }))]);

        Assert.Equal(12, HeifColour.Read(new MemoryStream(file), 1, 1)!.Primaries);
    }

    [Fact]
    public void Parts_too_deep_or_in_a_circle_are_an_error()
    {
        byte[] deep = Nested(9, [.. Enumerable.Range(1, 9).Select(i => ("dimg", (uint)i, new[] { (uint)i + 1 }))]);
        byte[] circle = Nested(3, ("dimg", 1, [2]), ("dimg", 2, [1]));

        foreach (byte[] file in new[] { deep, circle })
        {
            Assert.Equal("its images are made of others more than 8 deep",
                Assert.Throws<InvalidDataException>(() => HeifColour.Read(new MemoryStream(file), 1, 1)).Message);
        }
    }

    /// <summary>Item 1 is the main one, and only item <paramref name="depth"/> + 1 has a colour.</summary>
    private static byte[] Nested(int depth, params (string, uint, uint[])[] references) => HeifFile(1, false,
        [.. Enumerable.Range(1, depth + 1).Select(i => new HeifItem((uint)i, null, Hidden: i > 1, Type: "iden"))],
        HeifBoxes.Iprp([P3Box], false, ((uint)depth + 1, [1])), HeifBoxes.Iref(false, references));

    // libheif takes such a main image off its list, and heif-dec writes the other one.
    [Theory]
    [InlineData("thmb")]
    [InlineData("auxl")]
    public void A_main_image_that_belongs_to_another_gives_the_colour_of_that_one(string reference)
    {
        byte[] iprp = HeifBoxes.Iprp([P3Box, Rec2020Box], false, (1, [1]), (2, [2]), (3, [2]));
        byte[] iref = HeifBoxes.Iref(false, (reference, 2, [1]));

        Assert.Equal(12, Primaries(new(1, null), new(2, null), new(3, null, Hidden: true)));
        // With several others, or none, it is not known which one, and the colour of the main one is that of a thumbnail.
        Assert.Equal("they are of 2 images, and heif-dec gives 1",
            Assert.Throws<InvalidDataException>(() => Primaries(new(1, null), new(2, null), new(3, null))).Message);
        Assert.Equal("they are of 0 images, and heif-dec gives 1",
            Assert.Throws<InvalidDataException>(() => Primaries(new(1, null, Hidden: true), new(2, null))).Message);

        int Primaries(params HeifItem[] items) => HeifColour.Read(new MemoryStream(HeifFile(2, false, items, iprp, iref)), 1, 1)!.Primaries;
    }

    // The version of the box is about the ids, its flag about the numbers of the properties.
    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void The_properties_of_an_item_are_found_in_every_form(bool wideIds, bool wideNumbers)
    {
        // The first item is not the one looked for, so it must be passed over with the right length.
        byte[] one = HeifBoxes.Iprp([Rec2020Box, P3Box], HeifBoxes.Ipma(wideIds, wideNumbers, (2, [1, 1, 1]), (1, [2])));
        byte[] two = HeifBoxes.Iprp([Rec2020Box, P3Box],
            HeifBoxes.Ipma(!wideIds, !wideNumbers, (2, [1])), HeifBoxes.Ipma(wideIds, wideNumbers, (3, [1]), (1, [2])));

        foreach (byte[] iprp in new[] { one, two })
        {
            Assert.Equal(12, HeifColour.Read(new MemoryStream(HeifFile(1, false, [new(1, null)], iprp)), 1, 1)!.Primaries);
        }
    }

    // A damaged box is no reason to fail when heif-dec has decoded the file.
    [Fact]
    public void Boxes_that_cannot_be_read_leave_it_to_the_png()
    {
        byte[] withIcc = TaggedInputTests.WithChunks(Png8, TaggedInputTests.Iccp(P3));
        DecodedImage converted = Converted(Png8, 8, RgbColorSpace.DisplayP3, RgbColorSpace.Srgb);
        (byte[] Iprp, string Reason)[] damaged =
        [
            (HeifBoxes.Iprp([HeifBoxes.Box("colr", "nclx\0\x0C\0"u8)], false, (1, [1])), "a box is cut off"),
            (HeifBoxes.Iprp([HeifBoxes.Box("colr", "nc"u8)], false, (1, [1])), "a box is cut off"),
            (HeifBoxes.Box("iprp", [.. HeifBoxes.Box("ipco", P3Box), .. HeifBoxes.Box("ipma", [0, 0, 0, 0, 0, 0, 0, 9])]), "a box is cut off"),
            (HeifBoxes.Box("iprp", [.. HeifBoxes.Box("ipco", P3Box), .. HeifBoxes.Box("ipma", [2, 0, 0, 0, 0, 0, 0, 0])]), "version 2 of the 'ipma' box is unknown"),
            (HeifBoxes.Box("iprp", [.. HeifBoxes.Box("ipco", [.. P3Box, 0, 0, 0, 99, 1, 2, 3, 4])]), "a box is longer than what holds it"),
        ];
        foreach (var (iprp, reason) in damaged)
        {
            _notes.Clear();
            TaggedInputTests.AssertSame(converted, Decode(WriteFile(1, false, [new(1, 0, Png: withIcc)], iprp)));
            Assert.Empty(_notes);

            TaggedInputTests.AssertSame(Stored(Png8, 8), Decode(WriteFile(1, false, [new(1, 0, Png: Png8)], iprp)));
            Assert.Equal([$"Heif decoder: photo.heic: {NotRead}{reason}{Kept}"], _notes);

            // Kept in another space too, as the note says.
            DecodedImage kept = Decode(WriteFile(1, false, [new(1, 0, Png: Png8)], iprp), wanted: RgbColorSpace.DisplayP3);
            TaggedInputTests.AssertSame(Stored(Png8, 8), kept);
            Assert.True(kept.ColorSpaceNoted);
        }
    }

    // Unreadable boxes, codes that mige does not know, and a damaged profile.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public void Without_a_callback_no_image_says_that_there_is_a_note(int kind)
    {
        byte[] box = kind switch
        {
            0 => HeifBoxes.Box("colr", "nc"u8),
            1 => HeifBoxes.Nclx(99, 99),
            _ => HeifBoxes.Box("colr", [.. "prof"u8, .. P3[..200]]),
        };
        string path = WriteFile(1, false, [new(1, 0, Png: Png8)], HeifBoxes.Iprp([box], false, (1, [1])));

        Assert.True(Decode(path, wanted: RgbColorSpace.DisplayP3).ColorSpaceNoted);
        Assert.Single(_notes);

        using var tool = new WorkingTool("images");
        using var stream = File.OpenRead(path);
        DecodedImage image = new HeifImageDecoder().Decode(stream, new DecodeContext(path, 8, RgbColorSpace.DisplayP3));
        Assert.Equal(RgbColorSpace.Srgb, image.ColorSpace);
        Assert.False(image.ColorSpaceNoted);
    }

    [Fact]
    public void A_property_that_is_not_there_is_no_colour()
    {
        string path = WriteFile(1, false, [new(1, 0, Png: Png8)], HeifBoxes.Iprp([P3Box], false, (1, [0, 2, 99])));

        TaggedInputTests.AssertSame(Stored(Png8, 8), Decode(path));
        Assert.Empty(_notes);
    }

    // The stand-in counts the thumbnail, mige does not.
    [Fact]
    public void When_the_counts_do_not_agree_the_png_says_the_colour()
    {
        byte[] withIcc = TaggedInputTests.WithChunks(Png8, TaggedInputTests.Iccp(Adobe));
        HeifItem[] items = [new(1, 0, Png: withIcc), new(2, 0, Png: Png8), new(3, 0, Png: Png8)];
        byte[] iref = HeifBoxes.Iref(false, ("thmb", 3, [1]));

        List<DecodedImage> images = DecodeAll(WriteFile(1, false, items, HeifBoxes.Iprp([P3Box], false, (1, [1]), (2, [1])), iref), wanted: null);

        Assert.Equal([RgbColorSpace.AdobeRgb, RgbColorSpace.Srgb, RgbColorSpace.Srgb], images.Select(image => image.ColorSpace));
        // Once, as it is about the file.
        Assert.Equal([$"Heif decoder: photo.heic: {NotRead}they are of 2 images, and heif-dec gives 3{Kept}"], _notes);

        // Without a colour box there is nothing to say.
        _notes.Clear();
        Assert.Equal(3, DecodeAll(WriteFile(1, false, items, iref), wanted: null).Count);
        Assert.Empty(_notes);
    }

    [Fact]
    public void A_huge_profile_is_not_read()
    {
        byte[] file = HeifFile(1, false, [new(1, 10)], HeifBoxes.Iprp([HeifBoxes.Icc(new byte[(16 << 20) + 1])], false, (1, [1])));

        long before = GC.GetAllocatedBytesForCurrentThread();
        var error = Assert.Throws<InvalidDataException>(() => HeifColour.Read(new MemoryStream(file), 1, 1));

        Assert.Equal("the colour profile is too large", error.Message);
        Assert.InRange(GC.GetAllocatedBytesForCurrentThread() - before, 0, 1 << 20);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_damaged_file_ends_with_its_own_error(bool wide)
    {
        byte[] file = HeifFile(1, wide, [new(1, null, Type: "grid"), new(2, null), new(3, null)],
            HeifBoxes.Iprp([HeifBoxes.Icc([1, 2, 3]), P3Box], wide, (3, [2]), (2, [2, 1])),
            HeifBoxes.Iref(wide, ("thmb", 3, [1]), ("dimg", 1, [2, 3])));
        Assert.Equal([1, 2, 3], HeifColour.Read(new MemoryStream(file), 1, 1)!.Icc);
        Assert.Equal(12, HeifColour.Read(new MemoryStream(file), 2, 2)!.Primaries);

        for (int i = 0; i < file.Length; i++)
        {
            Check(file[..i]);
            foreach (byte value in new byte[] { 0, 1, 7, 0x7F, 0xFF })
            {
                byte[] damaged = [.. file];
                damaged[i] = value;
                Check(damaged);
            }
        }

        static void Check(byte[] data)
        {
            foreach (int count in new[] { 1, 2 })
            {
                Exception? error = Record.Exception(() => HeifColour.Read(new MemoryStream(data), count, count));
                Assert.True(error is null or InvalidDataException, error?.ToString());
            }
        }
    }

    // The real heif-dec, with libheif's example. It has two images without a colour, items 20004 and 20006.
    // The range of the boxes is the limited one, as without a box, so heif-dec gives the same numbers.
    [HeifExampleFact]
    public void The_real_tool_leaves_the_conversion_to_mige()
    {
        byte[] example = File.ReadAllBytes(HeifExampleFactAttribute.Example!);
        List<DecodedImage> plain = DecodeReal(example);
        List<DecodedImage> tagged = DecodeReal(WithColour(example, P3Box, HeifBoxes.Icc(Adobe)));

        AssertNear(ColorConversion.Convert(plain[0], ColorConversion.Skia(RgbColorSpace.DisplayP3), RgbColorSpace.Srgb), tagged[0]);
        AssertNear(ColorConversion.Convert(plain[1], ColorConversion.Skia(RgbColorSpace.AdobeRgb), RgbColorSpace.Srgb), tagged[1]);
        Assert.NotEqual(plain[0].Pixels, tagged[0].Pixels);
        Assert.Empty(_notes);

        List<DecodedImage> DecodeReal(byte[] file)
        {
            string path = Save(file);
            var images = new List<DecodedImage>();
            using var stream = File.OpenRead(path);
            new HeifImageDecoder(_notes.Add).DecodeAll(stream, new DecodeContext(path), (_, _, image) => images.Add(image));
            return images;
        }
    }

    /// <summary>
    /// The example with a colour for each of its two images, and its list of items the other way round. The new meta box
    /// is at the end and the old one becomes free space, so that the places of the pictures stay.
    /// </summary>
    private static byte[] WithColour(byte[] example, byte[] first, byte[] second)
    {
        var meta = Children(example, 0, example.Length).Single(box => box.Type == "meta");
        var boxes = Children(example, meta.Start + 12, meta.End);
        var iprp = boxes.Single(box => box.Type == "iprp");
        var ipco = Children(example, iprp.Start + 8, iprp.End).Single(box => box.Type == "ipco");
        var properties = Children(example, ipco.Start + 8, ipco.End);
        Assert.Equal(6, properties.Count);
        byte[] newIprp = HeifBoxes.Iprp([.. properties.Select(Bytes), first, second], false,
            (20004, [1, 2, 7]), (20005, [3, 4]), (20006, [5, 2, 8]), (20007, [6, 4]));

        var iinf = boxes.Single(box => box.Type == "iinf");
        byte[][] items = [.. Children(example, iinf.Start + 16, iinf.End).Select(Bytes).Reverse()];
        byte[] content = [0, 0, 0, 0, .. boxes.SelectMany(box => box.Type switch
        {
            "iprp" => newIprp,
            "iinf" => HeifBoxes.Iinf(items.Length, false, items),
            _ => Bytes(box),
        })];
        byte[] result = [.. example, .. HeifBoxes.Box("meta", content)];
        "free"u8.CopyTo(result.AsSpan(meta.Start + 4));
        return result;

        byte[] Bytes((string Type, int Start, int End) box) => example[box.Start..box.End];
    }

    private static List<(string Type, int Start, int End)> Children(byte[] file, int start, int end)
    {
        var boxes = new List<(string, int, int)>();
        while (start < end)
        {
            int next = start + (int)BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(start));
            boxes.Add((Encoding.ASCII.GetString(file, start + 4, 4), start, next));
            start = next;
        }

        return boxes;
    }

    // Skia rounds the numbers of the codes: 2 codes of 65535 seen. A way through 8 bits is up to 128 off.
    private static void AssertNear(DecodedImage expected, DecodedImage actual)
    {
        Assert.Equal(expected.ToString(), actual.ToString()); // size, depth and space
        int worst = Samples(expected).Zip(Samples(actual), (e, a) => Math.Abs(e - a)).Max();
        Assert.True(worst <= (expected.BitDepth == 16 ? 4 : 1), $"{worst} codes");

        static IEnumerable<int> Samples(DecodedImage image) =>
            image.BitDepth == 16 ? image.Pixels16.Select(v => (int)v) : image.Pixels.Select(v => (int)v);
    }

    private static DecodedImage Stored(byte[] png, int depth) => SkiaImageReader.Decode(new MemoryStream(png), depth);

    private static DecodedImage Converted(byte[] png, int depth, RgbColorSpace from, RgbColorSpace to) =>
        ColorConversion.Convert(Stored(png, depth), ColorConversion.Skia(from), to);

    /// <summary>A file of one image that has all these properties.</summary>
    private string Write(byte[] png, bool wide, params byte[][] properties) => WriteFile(1, wide, [new(1, 0, Png: png)],
        HeifBoxes.Iprp(properties, wide, (1, [.. Enumerable.Range(1, properties.Length)])));

    private string WriteFile(uint main, bool wide, HeifItem[] items, params byte[][] more) => Save(HeifFile(main, wide, items, more));

    private static byte[] HeifFile(uint main, bool wide, HeifItem[] items, params byte[][] more) => HeifBoxes.File(
        HeifBoxes.Pitm(main, wide), HeifBoxes.Iinf(items.Length, wide, [.. items.Select(item => HeifBoxes.Infe(item, wide))]),
        BoxSize.Bits32, more);

    private string Save(byte[] file)
    {
        string path = Path.Combine(_folder, "photo.heic");
        File.WriteAllBytes(path, file);
        return path;
    }

    private DecodedImage Decode(string path, int depth = 8, RgbColorSpace? wanted = RgbColorSpace.Srgb)
    {
        using var tool = new WorkingTool("images");
        return DecodeFile(path, depth, wanted);
    }

    private DecodedImage DecodeFile(string path, int depth = 8, RgbColorSpace? wanted = RgbColorSpace.Srgb)
    {
        using var stream = File.OpenRead(path);
        return new HeifImageDecoder(_notes.Add).Decode(stream, new DecodeContext(path, depth, wanted));
    }

    private List<DecodedImage> DecodeAll(string path, RgbColorSpace? wanted)
    {
        using var tool = new WorkingTool("images");
        var images = new List<DecodedImage>();
        using var stream = File.OpenRead(path);
        new HeifImageDecoder(_notes.Add).DecodeAll(stream, new DecodeContext(path, ColorSpace: wanted), (_, _, image) => images.Add(image));
        return images;
    }
}
