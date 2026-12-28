using Mige.Codecs.Heif;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Codecs;

/// <summary>A HEIC with several images converts its main one, with the stand-in for heif-dec (no libheif needed).</summary>
[Collection(ToolPathCollection.Name)]
public sealed class HeifMainImageTests : IDisposable
{
    private const string Unknown = "The HEIC/HEIF file holds several images, and its main one could not be converted: ";

    private readonly string _folder = Directory.CreateTempSubdirectory("mige-test-heif-main-").FullName;
    private readonly List<string> _notes = [];

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [EveryMain]
    public void The_main_image_is_converted(uint main, bool wide, BoxSize metaSize)
    {
        string path = Write("photo.heic", HeifBoxes.File(main, wide, metaSize, new(1, 10), new(2, 20), new(300, 30)));
        byte[] before = File.ReadAllBytes(path);
        using var tool = new WorkingTool("images");

        Assert.Equal(main == 300 ? 30 : main * 10, Decode(path).Pixels[0]);

        Assert.Equal(["Heif decoder: photo.heic: the file holds 3 images; converted the main one"], _notes);
        Assert.Equal(before, File.ReadAllBytes(path));
        Assert.Equal([path], Directory.GetFileSystemEntries(_folder));
        Assert.Equal(2, tool.Runs.Length);
        Assert.Equal(path, tool.Runs[0][^2]);
        ExternalToolTests.AssertHeifFilesDeleted(tool.Runs[1]);
    }

    /// <summary>Every main image with every way to write ids and the size of the meta box.</summary>
    private sealed class EveryMainAttribute : Xunit.Sdk.DataAttribute
    {
        public override IEnumerable<object[]> GetData(System.Reflection.MethodInfo testMethod) =>
            from main in new uint[] { 1, 2, 300 }
            from wide in new[] { false, true }
            from size in Enum.GetValues<BoxSize>()
            select new object[] { main, wide, size };
    }

    [Fact]
    public void One_image_takes_one_run_and_no_note()
    {
        string one = Write("one.heic", HeifBoxes.File(1, false, BoxSize.Bits32, new HeifItem(1, 10)));
        string hidden = Write("hidden.heic", HeifBoxes.File(2, false, BoxSize.Bits32, new(1, 10, Hidden: true), new(2, 20)));
        foreach (var (path, shade) in new[] { (one, 10), (hidden, 20) })
        {
            using var tool = new WorkingTool("images");

            Assert.Equal(shade, Decode(path).Pixels[0]);

            Assert.Equal(path, Assert.Single(tool.Runs)[^2]);
            Assert.Empty(_notes);
        }
    }

    [Fact]
    public void A_hidden_image_is_not_counted()
    {
        string path = Write("photo.heic", HeifBoxes.File(3, false, BoxSize.Bits32, new(1, 10), new(2, 20, Hidden: true), new(3, 30)));
        using var tool = new WorkingTool("images");

        Assert.Equal(30, Decode(path).Pixels[0]);

        Assert.Equal(["Heif decoder: photo.heic: the file holds 2 images; converted the main one"], _notes);
    }

    [Fact]
    public void A_stream_without_a_path_is_converted_too()
    {
        byte[] file = HeifBoxes.File(2, false, BoxSize.Bits32, new(1, 10), new(2, 20));
        byte[] before = [.. file];
        using var tool = new WorkingTool("images");

        Assert.Equal(20, Decoder().Decode(new MemoryStream(file)).Pixels[0]);

        Assert.Equal(["Heif decoder: the file holds 2 images; converted the main one"], _notes);
        Assert.Equal(before, file);
        ExternalToolTests.AssertHeifFilesDeleted(tool.Runs[0]);
        ExternalToolTests.AssertHeifFilesDeleted(tool.Runs[1]);
    }

    [Fact]
    public void An_unreadable_other_image_does_not_matter()
    {
        // heif-dec stops at the first image it cannot decode, so the number of its files says nothing.
        string path = Write("photo.heic", HeifBoxes.File(1, false, BoxSize.Bits32, new(1, 10), new(2, 20), new(3, 30)));
        using var tool = new WorkingTool("images-stop");

        Assert.Equal(10, Decode(path).Pixels[0]);

        Assert.Equal(["Heif decoder: photo.heic: the file holds several images; converted the main one"], _notes);
    }

    [Fact]
    public void Two_files_at_once_do_not_mix()
    {
        string[] paths = [.. Enumerable.Range(1, 2).Select(main => Write($"{main}.heic",
            HeifBoxes.File((uint)main, false, BoxSize.Bits32, new(1, 10), new(2, 20))))];
        using var tool = new WorkingTool("images");

        var shades = new byte[8];
        Parallel.For(0, shades.Length, i =>
        {
            using var stream = File.OpenRead(paths[i % 2]);
            shades[i] = new HeifImageDecoder().Decode(stream, new DecodeContext(paths[i % 2])).Pixels[0];
        });

        Assert.Equal([10, 20, 10, 20, 10, 20, 10, 20], shades);
        Assert.Equal(16, tool.Runs.Length);
        Assert.All(tool.Runs, run => Assert.False(Directory.Exists(Path.GetDirectoryName(run[^1]))));
    }

    public static TheoryData<string, string> Damaged => new()
    {
        { "no meta", "it has no 'meta' box" },
        { "no pitm", "it has no 'pitm' box" },
        { "no iinf", "it has no 'iinf' box" },
        { "cut-off pitm", "a box is cut off" },
        { "cut-off iinf", "a box is cut off" },
        { "cut-off file", "a box is longer than what holds it" },
        { "unknown pitm version", "version 2 of the 'pitm' box is unknown" },
        { "main image not listed", "its main image, item 9, is not in its list of items" },
        { "fewer items than counted", "a box is cut off" },
    };

    [Theory]
    [MemberData(nameof(Damaged))]
    public void An_unknown_main_image_is_an_error(string damage, string reason)
    {
        byte[] pitm = HeifBoxes.Pitm(1, false);
        byte[][] items = [HeifBoxes.Infe(new(1, 10), false), HeifBoxes.Infe(new(2, 20), false)];
        byte[] iinf = HeifBoxes.Iinf(2, false, items);
        byte[] file = damage switch
        {
            "no meta" => HeifBoxes.Box("ftyp", "mif1"u8),
            "no pitm" => HeifBoxes.File([], iinf),
            "no iinf" => HeifBoxes.File(pitm, []),
            "cut-off pitm" => HeifBoxes.File(HeifBoxes.Box("pitm", [0, 0, 0, 0, 0]), iinf),
            "cut-off iinf" => HeifBoxes.File(pitm, HeifBoxes.Box("iinf", [0, 0, 0, 0, 0])),
            "cut-off file" => HeifBoxes.File(pitm, iinf)[..^20],
            "unknown pitm version" => HeifBoxes.File(HeifBoxes.Box("pitm", [2, 0, 0, 0, 0, 1]), iinf),
            "main image not listed" => HeifBoxes.File(HeifBoxes.Pitm(9, false), iinf),
            "fewer items than counted" => HeifBoxes.File(pitm, HeifBoxes.Iinf(3, false, items)),
            _ => throw new ArgumentOutOfRangeException(nameof(damage), damage, null),
        };
        string path = Write("photo.heic", file);
        using var tool = new WorkingTool("several");

        var error = Assert.Throws<MigeConversionException>(() => Decode(path));

        Assert.Equal(Unknown + reason + ".", error.Message);
        Assert.Empty(_notes);
        Assert.Equal(file, File.ReadAllBytes(path));
        Assert.False(Directory.Exists(Path.GetDirectoryName(Assert.Single(tool.Runs)[^1])));
    }

    [Fact]
    public void Several_images_after_hiding_the_others_is_an_error()
    {
        string path = Write("photo.heic", HeifBoxes.File(1, false, BoxSize.Bits32, new(1, 10), new(2, 20)));
        using var tool = new WorkingTool("several");

        var error = Assert.Throws<MigeConversionException>(() => Decode(path));

        Assert.Equal(Unknown + "heif-dec still finds several.", error.Message);
        Assert.Empty(_notes);
        Assert.Equal(2, tool.Runs.Length);
        ExternalToolTests.AssertHeifFilesDeleted(tool.Runs[1]);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Only_the_hidden_flags_of_the_others_change(bool wide)
    {
        HeifItem[] items = [new(1, 10), new(2, 20), new(3, 30, Hidden: true), new(4, 40)];
        byte[] file = HeifBoxes.File(2, wide, BoxSize.Bits64, items);
        byte[] expected = HeifBoxes.File(2, wide, BoxSize.Bits64, [.. items.Select(item => item with { Hidden = item.Id != 2 })]);

        HeifMainImage.HideOthers(new MemoryStream(file));

        Assert.Equal(expected, file);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_damaged_file_ends_with_its_own_error(bool wide)
    {
        byte[] file = HeifBoxes.File(2, wide, BoxSize.Bits64, new(1, 10), new(2, 20));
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
            int length = data.Length;
            using var stream = new MemoryStream(length);
            stream.Write(data);
            Exception? error = Record.Exception(() => HeifMainImage.HideOthers(stream));
            Assert.True(error is null or InvalidDataException, error?.ToString());
            Assert.Equal(length, stream.Length);
        }
    }

    // The real heif-dec, with libheif's own example: two images of 1280 x 854, items 20004 (the main one) and 20006,
    // each with a thumbnail.
    [HeifExampleFact]
    public void The_real_tool_gives_the_same_pixels_as_its_numbered_file()
    {
        byte[] example = File.ReadAllBytes(HeifExampleFactAttribute.Example!);
        byte[] pitm = HeifBoxes.Pitm(20004, false);
        int at = example.AsSpan().IndexOf(pitm);
        byte[] other = [.. example[..at], .. HeifBoxes.Pitm(20006, false), .. example[(at + pitm.Length)..]];
        string first = Write("first.heic", example), second = Write("second.heic", other);
        ExternalTool.Run(new(HeifDecLocator.Resolve(), [first, Path.Combine(_folder, "all.png")]), message => new IOException(message));
        byte[] one = Pixels("all-1.png"), two = Pixels("all-2.png");
        Assert.NotEqual(one, two);

        Assert.Equal(one, Decode(first).Pixels);
        Assert.Equal(two, Decode(second).Pixels);

        Assert.Equal(["first", "second"], _notes.Select(note => note.Split(' ', '.')[2]));
        Assert.All(_notes, note => Assert.EndsWith(": the file holds 2 images; converted the main one", note));

        byte[] Pixels(string name)
        {
            using var png = File.OpenRead(Path.Combine(_folder, name));
            return Mige.Codecs.Common.SkiaImageReader.DecodeToRgb24(png, applyOrientation: false).Pixels;
        }
    }

    /// <summary>Skipped without heif-dec and the example in the libheif checkout, both from <c>build\Get-Heif.ps1</c>.</summary>
    private sealed class HeifExampleFactAttribute : FactAttribute
    {
        public static readonly string? Example = Find();

        public HeifExampleFactAttribute()
        {
            if (Example is null) Skip = "Needs heif-dec and libheif's example.heic: run build\\Get-Heif.ps1.";
        }

        private static string? Find()
        {
            try
            {
                HeifDecLocator.Resolve();
            }
            catch (HeifNotAvailableException)
            {
                return null;
            }

            for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
            {
                string file = Path.Combine(dir.FullName, "build", "vendor", "libheif", "examples", "example.heic");
                if (File.Exists(file)) return file;
            }

            return null;
        }
    }

    private HeifImageDecoder Decoder() => new(_notes.Add);

    private DecodedImage Decode(string path)
    {
        using var stream = File.OpenRead(path);
        return Decoder().Decode(stream, new DecodeContext(path));
    }

    private string Write(string name, byte[] data)
    {
        string path = Path.Combine(_folder, name);
        File.WriteAllBytes(path, data);
        return path;
    }
}
