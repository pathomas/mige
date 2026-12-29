using System.Diagnostics;
using System.Text;
using Mige.Codecs.Avif;
using Mige.Codecs.Common;
using Mige.Codecs.Heif;
using Mige.Codecs.Jpegli;
using Mige.Codecs.JpegXl;
using Mige.Codecs.LibRaw;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Codecs;

/// <summary>These tests set the locators' paths, which the whole process shares, so they run alone.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ToolPathCollection
{
    public const string Name = "tool paths";
}

/// <summary>How the five codecs run their tools, with a stand-in for the tool (Mige.Tests.NoisyTool).</summary>
[Collection(ToolPathCollection.Name)]
public sealed class ExternalToolTests
{
    // Longer than the stand-in lives, so nothing is left running when a test gives up.
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(60);

    [Theory]
    [InlineData("avif", typeof(AvifNotAvailableException), "avifenc exited with code 3: ")]
    [InlineData("heif", typeof(MigeConversionException), "heif-dec failed to decode the HEIC/HEIF file (exit code 3): ")]
    [InlineData("jpegli", typeof(JpegliNotAvailableException), "cjpegli exited with code 3: ")]
    [InlineData("jxl", typeof(JpegXlNotAvailableException), "cjxl exited with code 3: ")]
    [InlineData("libraw", typeof(MigeConversionException), "dcraw_emu failed to decode the RAW file (exit code 3): ")]
    public async Task A_tool_that_fills_both_pipes_does_not_hang(string codec, Type expected, string message)
    {
        Exception? error = await Run(codec, WorkingTool.Program);

        Assert.IsType(expected, error);
        Assert.StartsWith(message, error.Message);
        Assert.EndsWith("last error line", error.Message);
    }

    [Theory]
    [InlineData("avif", typeof(AvifNotAvailableException))]
    [InlineData("heif", typeof(HeifNotAvailableException))]
    [InlineData("jpegli", typeof(JpegliNotAvailableException))]
    [InlineData("jxl", typeof(JpegXlNotAvailableException))]
    [InlineData("libraw", typeof(LibRawNotAvailableException))]
    public async Task A_file_that_is_not_a_program_is_the_codecs_own_error(string codec, Type expected)
    {
        string path = Path.Combine(Path.GetTempPath(), $"mige-not-a-program-{Guid.NewGuid():N}.exe");
        File.WriteAllText(path, "not a program");
        try
        {
            Exception? error = await Run(codec, path);

            Assert.IsType(expected, error);
            Assert.StartsWith($"Failed to start '{path}'", error.Message);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void A_heic_is_not_turned_again()
    {
        // heif-dec has already turned the pixels, so an orientation still in its file must not count.
        // A JPEG stands in for its PNG: Skia does not report the orientation of a PNG today.
        byte[] decoded = OrientedImages.Create("jpg", 37, 21, 6);
        using var tool = new WorkingTool();

        DecodedImage image = new HeifImageDecoder().Decode(new MemoryStream(decoded));

        Assert.Equal((37, 21), (image.Width, image.Height));
        Assert.Equal("RG/BW", OrientedImages.Corners(image));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void Avifenc_gets_a_cheap_png_with_the_same_pixels(int bitDepth)
    {
        const int width = 37, height = 21;
        var random = new Random(3);
        var bytes = new byte[width * height * 3];
        random.NextBytes(bytes);
        var image = bitDepth == 8
            ? new DecodedImage(width, height, bytes)
            : new DecodedImage(width, height, Array.ConvertAll(bytes, b => (ushort)(b << 8 | random.Next(256))));
        using var tool = new WorkingTool();

        byte[] png = new AvifImageEncoder().Encode(image, new EncodeOptions()); // the stand-in returns its input

        var (samples, filters) = PngReader.ReadRgb(png, bitDepth);
        Assert.All(filters, filter => Assert.Equal(1, filter)); // Sub
        Assert.Equal(0, PngReader.CompressionLevel(png)); // zlib writes 0 for its levels 0 and 1
        if (bitDepth == 8) Assert.Equal(image.Pixels, Array.ConvertAll(samples, s => (byte)s));
        else Assert.Equal(image.Pixels16, samples);
    }

    /// <summary>The codec, and the name of a file in the user's folder that its tool can be given as it is.</summary>
    public static TheoryData<string, string> SourceNames => new()
    {
        { "heif", "photo.heic" }, { "heif", "two words (1).heic" }, { "heif", "-o.heic" },
        { "libraw", "photo.cr2" }, { "libraw", "two words (1).cr2" }, { "libraw", "-T.cr2" },
    };

    [Theory]
    [MemberData(nameof(SourceNames))]
    public void The_tool_reads_the_source_file_itself(string codec, string name)
    {
        using var folder = new SourceFolder(codec, name);
        using var tool = new WorkingTool();

        using (var stream = File.OpenRead(folder.File)) AssertDecoded(codec, stream, folder.File);

        Assert.Equal(folder.File, InputOf(codec, Assert.Single(tool.Runs)));
        Assert.Equal([folder.File], Directory.GetFileSystemEntries(folder.Path)); // nothing written next to it
    }

    [Theory]
    [MemberData(nameof(SourceNames))]
    public void A_relative_path_becomes_a_full_one(string codec, string name)
    {
        using var folder = new SourceFolder(codec, name);
        using var tool = new WorkingTool();
        string before = Environment.CurrentDirectory;
        Environment.CurrentDirectory = folder.Path;
        try
        {
            using var stream = File.OpenRead(name);
            AssertDecoded(codec, stream, name);
        }
        finally
        {
            Environment.CurrentDirectory = before;
        }

        string input = InputOf(codec, Assert.Single(tool.Runs));
        Assert.True(Path.IsPathFullyQualified(input), input);
        Assert.Equal(name, Path.GetFileName(input));
    }

    // The tools take their arguments in the system's code page, where such a name can be lost.
    [Theory]
    [InlineData("heif", "caf\u00e9.heic")]
    [InlineData("heif", "\u5199\u771f.heic")]
    [InlineData("libraw", "caf\u00e9.cr2")]
    [InlineData("libraw", "\u5199\u771f.cr2")]
    public void A_name_outside_ascii_is_copied(string codec, string name)
    {
        using var folder = new SourceFolder(codec, name);
        using var tool = new WorkingTool();

        using (var stream = File.OpenRead(folder.File)) AssertDecoded(codec, stream, folder.File);

        AssertCopied(codec, tool);
    }

    [Theory]
    [InlineData("heif")]
    [InlineData("libraw")]
    public void A_stream_that_is_not_the_source_file_is_copied(string codec)
    {
        using var folder = new SourceFolder(codec, "photo.bin");
        byte[] data = File.ReadAllBytes(folder.File);
        string other = Path.Combine(folder.Path, "other.bin");
        File.WriteAllText(other, "not an image");

        using (var tool = new WorkingTool())
        {
            AssertDecoded(codec, new MemoryStream(data), folder.File);
            AssertCopied(codec, tool);
        }

        using (var tool = new WorkingTool())
        using (var stream = File.OpenRead(folder.File))
        {
            AssertDecoded(codec, stream, other);
            AssertCopied(codec, tool);
        }

        using (var tool = new WorkingTool())
        using (var stream = File.OpenRead(folder.File))
        {
            AssertDecoded(codec, stream, null);
            AssertCopied(codec, tool);
        }

        // The image starts further on in the file.
        File.WriteAllBytes(other, [1, 2, 3, .. data]);
        using (var tool = new WorkingTool())
        using (var stream = File.OpenRead(other))
        {
            stream.Position = 3;
            AssertDecoded(codec, stream, other);
            AssertCopied(codec, tool);
        }
    }

    [Fact]
    public void Heif_dec_is_asked_for_an_uncompressed_png()
    {
        using var folder = new SourceFolder("heif", "photo.heic");
        using var tool = new WorkingTool();

        using (var stream = File.OpenRead(folder.File)) AssertDecoded("heif", stream, folder.File);

        Assert.Equal(["--png-compression-level", "0"], Assert.Single(tool.Runs)[..2]);
    }

    [Fact]
    public void A_heif_dec_without_the_compression_option_is_run_again_without_it()
    {
        using var folder = new SourceFolder("heif", "photo.heic");
        using var tool = new WorkingTool("old");

        using (var stream = File.OpenRead(folder.File)) AssertDecoded("heif", stream, folder.File);

        Assert.Equal(2, tool.Runs.Length);
        Assert.Equal(tool.Runs[0][2..], tool.Runs[1]);
    }

    [Fact]
    public void A_heif_dec_that_fails_is_not_run_again()
    {
        using var folder = new SourceFolder("heif", "photo.heic");
        using var tool = new WorkingTool("fail");

        var error = Assert.Throws<MigeConversionException>(() => new HeifImageDecoder().Decode(new MemoryStream(File.ReadAllBytes(folder.File))));

        Assert.Equal("heif-dec failed to decode the HEIC/HEIF file (exit code 1): Could not read the file", error.Message);
        AssertHeifFilesDeleted(Assert.Single(tool.Runs));
    }

    [Fact]
    public void A_decoded_heic_leaves_no_files()
    {
        using var folder = new SourceFolder("heif", "photo.heic");
        using var tool = new WorkingTool();

        AssertDecoded("heif", new MemoryStream(File.ReadAllBytes(folder.File)), null);

        AssertHeifFilesDeleted(Assert.Single(tool.Runs));
    }

    private const string TimeoutVariable = "MIGE_TOOL_TIMEOUT";

    // All five at once, so that the limit is waited for only once. It leaves a slow machine time to start the tool.
    [Fact]
    public async Task The_tool_of_every_codec_is_stopped_when_it_hangs()
    {
        using var limit = new ToolTimeout("3");
        using var tool = new WorkingTool("hang");

        Exception?[] errors = await Task.WhenAll(
            new[] { "avif", "heif", "jpegli", "jxl", "libraw" }.Select(codec => Run(codec, WorkingTool.Program)));

        Assert.All(errors, error => AssertTimedOut(error, 3));
        Assert.Equal(5, tool.ProcessIds.Length);
        Assert.All(tool.ProcessIds, id => Assert.Null(WorkingTool.Running(id)));
        Assert.Equal(5, tool.Runs.Length);
        Assert.All(tool.Runs, run =>
        {
            string[] files = [.. run.Where(a => a.StartsWith(Path.GetTempPath(), StringComparison.Ordinal))];
            Assert.NotEmpty(files);
            Assert.All(files, file => Assert.False(File.Exists(file), $"{file} was left behind."));
        });
        AssertHeifFilesDeleted(Assert.Single(tool.Runs, run => run[^1].EndsWith("out.png", StringComparison.Ordinal)));
    }

    [Fact]
    public async Task The_children_of_a_hanging_tool_are_stopped_too()
    {
        using var limit = new ToolTimeout("3");
        using var tool = new WorkingTool("hang-with-child");

        AssertTimedOut(await Run("avif", WorkingTool.Program), 3);

        Assert.Equal(2, tool.ProcessIds.Length);
        Assert.All(tool.ProcessIds, id => Assert.Null(WorkingTool.Running(id)));
    }

    // The tool has ended. Only Windows still finds its child; Mige must not wait for the pipes it holds on any system.
    [Fact]
    public async Task A_child_that_keeps_the_pipes_open_is_not_waited_for()
    {
        using var limit = new ToolTimeout("3");
        using var tool = new WorkingTool("leave-child");
        var time = Stopwatch.StartNew();

        AssertTimedOut(await Run("avif", WorkingTool.Program), 3);

        Assert.InRange(time.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(12)); // the child holds them for 20
        Assert.Equal(2, tool.ProcessIds.Length); // the tool did start its child
        if (OperatingSystem.IsWindows())
        {
            using var child = WorkingTool.Running(tool.ProcessIds[1]);
            Assert.True(child is null || child.WaitForExit(TimeSpan.FromSeconds(5)), "The child is still running.");
        }
    }

    [Theory]
    [InlineData("bad-output")]
    [InlineData("bad-error")]
    public async Task A_tool_is_stopped_when_reading_from_it_fails(string mode)
    {
        using var tool = new WorkingTool(mode);
        var strict = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true);
        var psi = new ProcessStartInfo(WorkingTool.Program, ["in", "out"])
        {
            RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = strict, StandardErrorEncoding = strict,
        };

        await Assert.ThrowsAsync<DecoderFallbackException>(
            () => Task.Run(() => ExternalTool.Run(psi, message => new IOException(message))).WaitAsync(Limit));

        Assert.Null(WorkingTool.Running(Assert.Single(tool.ProcessIds)));
    }

    // The stand-in keeps others out of the file while it adds its line, and a test that waits for it reads at any time.
    [Fact]
    public async Task Process_ids_that_are_being_written_are_waited_for()
    {
        using var tool = new WorkingTool("hang");
        string path = Environment.GetEnvironmentVariable("MIGE_TEST_TOOL_LOG") + ".ids";
        Task<int[]> read;
        using (var file = new StreamWriter(new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)))
        {
            read = Task.Run(() => tool.ProcessIds);
            await Task.Delay(200);
            Assert.False(read.IsCompleted);
            file.WriteLine(int.MaxValue);
        }

        Assert.Equal(int.MaxValue, Assert.Single(await read.WaitAsync(Limit)));
    }

    // The system can refuse the thread that a read needs: the first, or the second while the first is under way.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public async Task A_tool_is_stopped_when_a_read_cannot_start(int refused)
    {
        using var tool = new WorkingTool("hang");
        var memory = new OutOfMemoryException("no thread");
        int reads = 0;
        Task<string> Read(StreamReader pipe)
        {
            if (++reads != refused) return Task.Factory.StartNew(pipe.ReadToEnd, TaskCreationOptions.LongRunning);
            Assert.True(SpinWait.SpinUntil(() => tool.ProcessIds.Length > 0, Limit), "The tool did not start.");
            throw new TaskSchedulerException(memory);
        }

        Exception error = await Assert.ThrowsAnyAsync<Exception>(() => Task.Run(() => ExternalTool.Run(
            new(WorkingTool.Program, ["in", "out"]), message => new IOException(message), Read)).WaitAsync(Limit));

        Assert.Null(WorkingTool.Running(Assert.Single(tool.ProcessIds)));
        Assert.Same(memory, error);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("60")]
    [InlineData("0")] // no limit
    [InlineData("2147483")] // the longest a timer takes
    public void A_tool_that_ends_in_time_gives_all_it_wrote(string? seconds)
    {
        using var limit = new ToolTimeout(seconds);

        var (exitCode, output, error) = ExternalTool.Run(new(WorkingTool.Program), message => new IOException(message));

        Assert.Equal(3, exitCode);
        Assert.Equal(1024 * (1023 + Environment.NewLine.Length), output.Length);
        Assert.EndsWith("last error line" + Environment.NewLine, error);
    }

    [Theory]
    [InlineData("soon")]
    [InlineData("-1")]
    [InlineData("1.5")]
    [InlineData("2147484")]
    public async Task A_bad_limit_is_an_error_before_the_tool_starts(string seconds)
    {
        using var limit = new ToolTimeout(seconds);
        using var tool = new WorkingTool();

        Exception? error = await Run("avif", WorkingTool.Program);

        Assert.IsType<MigeConversionException>(error);
        Assert.Equal(
            $"MIGE_TOOL_TIMEOUT is '{seconds}', but it must be a whole number of seconds from 0 (no limit) to 2147483.",
            error.Message);
        Assert.Empty(tool.Runs);
    }

    internal static void AssertTimedOut(Exception? error, int seconds)
    {
        Assert.IsType<MigeConversionException>(error);
        Assert.Equal(
            $"{Path.GetFileName(WorkingTool.Program)} did not finish within {seconds} s and was stopped. " +
            "MIGE_TOOL_TIMEOUT (in seconds, 0 for no limit) changes the limit.",
            error.Message);
        Assert.IsType<TimeoutException>(error.InnerException);
    }

    /// <summary>Sets the tools' time limit until disposed.</summary>
    internal sealed class ToolTimeout : IDisposable
    {
        private readonly string? _before = Environment.GetEnvironmentVariable(TimeoutVariable);

        public ToolTimeout(string? seconds) => Environment.SetEnvironmentVariable(TimeoutVariable, seconds);

        public void Dispose() => Environment.SetEnvironmentVariable(TimeoutVariable, _before);
    }

    // Input copy and output share a folder of their own, so whatever heif-dec writes beside its output goes with it.
    internal static void AssertHeifFilesDeleted(string[] arguments)
    {
        string folder = Path.GetDirectoryName(arguments[^1])!;
        Assert.StartsWith("mige-heif-", Path.GetFileName(folder));
        Assert.Equal(folder, Path.GetDirectoryName(arguments[^2]));
        Assert.False(Directory.Exists(folder), "The temporary folder was left behind.");
    }

    /// <summary>Decodes the image of a <see cref="SourceFolder"/> with the codec's decoder and checks its pixels.</summary>
    private static void AssertDecoded(string codec, Stream stream, string? sourcePath)
    {
        IImageDecoder decoder = codec == "heif" ? new HeifImageDecoder() : new LibRawImageDecoder();
        Assert.Equal(SourceFolder.Pixels, decoder.Decode(stream, new DecodeContext(sourcePath)).Pixels);
    }

    private static string InputOf(string codec, string[] arguments) => codec == "heif" ? arguments[^2] : arguments[^1];

    private static void AssertCopied(string codec, WorkingTool tool)
    {
        string input = InputOf(codec, Assert.Single(tool.Runs));
        Assert.StartsWith(Path.Combine(Path.GetTempPath(), $"mige-{codec}-"), input);
        Assert.False(File.Exists(input), "The copy was left behind.");
    }

    /// <summary>A folder with one 2 x 1 image in the format the stand-in's caller reads: PNG for heif-dec, PPM for dcraw_emu.</summary>
    private sealed class SourceFolder : IDisposable
    {
        public static readonly byte[] Pixels = [1, 2, 3, 253, 254, 255];

        public SourceFolder(string codec, string name)
        {
            Path = Directory.CreateTempSubdirectory("mige-test-source-").FullName;
            File = System.IO.Path.Combine(Path, name);
            System.IO.File.WriteAllBytes(File, codec == "heif"
                ? new PngImageEncoder().Encode(new DecodedImage(2, 1, Pixels), new EncodeOptions())
                : [.. "P6\n2 1\n255\n"u8, .. Pixels]);
        }

        public string Path { get; }

        public string File { get; }

        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    /// <summary>What the codec throws with <paramref name="tool"/> as its tool.</summary>
    private static async Task<Exception?> Run(string codec, string tool)
    {
        var image = new DecodedImage(1, 1, new byte[3]);
        (Action<string?> setPath, Action convert) = codec switch
        {
            "avif" => ((Action<string?>)(p => AvifEncLocator.ExplicitPath = p), (Action)(() => new AvifImageEncoder().Encode(image, new EncodeOptions()))),
            "heif" => (p => HeifDecLocator.ExplicitPath = p, () => new HeifImageDecoder().Decode(new MemoryStream([0]))),
            "jpegli" => (p => CjpegliLocator.ExplicitPath = p, () => new JpegliImageEncoder().Encode(image, new EncodeOptions())),
            "jxl" => (p => CjxlLocator.ExplicitPath = p, () => new JpegXlImageEncoder().Encode(image, new EncodeOptions())),
            "libraw" => (p => DcrawEmuLocator.ExplicitPath = p, () => new LibRawImageDecoder().Decode(new MemoryStream([0]))),
            _ => throw new ArgumentOutOfRangeException(nameof(codec), codec, null),
        };

        setPath(tool);
        try
        {
            return await Task.Run(() => Record.Exception(convert)).WaitAsync(Limit);
        }
        finally
        {
            setPath(null);
        }
    }
}
