using Mige.Codecs.Avif;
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

    private static readonly string NoisyTool =
        Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Mige.Tests.NoisyTool.exe" : "Mige.Tests.NoisyTool");

    [Theory]
    [InlineData("avif", typeof(AvifNotAvailableException), "avifenc exited with code 3: ")]
    [InlineData("heif", typeof(MigeConversionException), "heif-dec failed to decode the HEIC/HEIF file (exit code 3): ")]
    [InlineData("jpegli", typeof(JpegliNotAvailableException), "cjpegli exited with code 3: ")]
    [InlineData("jxl", typeof(JpegXlNotAvailableException), "cjxl exited with code 3: ")]
    [InlineData("libraw", typeof(MigeConversionException), "dcraw_emu failed to decode the RAW file (exit code 3): ")]
    public async Task A_tool_that_fills_both_pipes_does_not_hang(string codec, Type expected, string message)
    {
        Exception? error = await Run(codec, NoisyTool);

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

    /// <summary>Makes the stand-in work as avifenc, heif-dec and dcraw_emu, and collects how it was called.</summary>
    private sealed class WorkingTool : IDisposable
    {
        private const string LogVariable = "MIGE_TEST_TOOL_LOG";
        private readonly string _log = Path.Combine(Path.GetTempPath(), $"mige-test-tool-{Guid.NewGuid():N}.log");

        public WorkingTool()
        {
            Environment.SetEnvironmentVariable(LogVariable, _log);
            AvifEncLocator.ExplicitPath = HeifDecLocator.ExplicitPath = DcrawEmuLocator.ExplicitPath = NoisyTool;
        }

        public void Dispose()
        {
            AvifEncLocator.ExplicitPath = HeifDecLocator.ExplicitPath = DcrawEmuLocator.ExplicitPath = null;
            Environment.SetEnvironmentVariable(LogVariable, null);
            File.Delete(_log);
        }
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
