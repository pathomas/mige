using Mige.Codecs.Common;
using Mige.Codecs.Heif;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Codecs;

/// <summary>
/// A HEIC over 8 bits, for which heif-dec writes a 16-bit PNG, with the stand-in for heif-dec (no libheif needed).
/// </summary>
[Collection(ToolPathCollection.Name)]
public sealed class HeifBitDepthTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mige-test-heif-depth-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    // With two images, the pixels come from the second run.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void At_16_bits_the_samples_are_the_tools(int images)
    {
        string path = Write(images, deep: true);
        using var tool = new WorkingTool("images");

        DecodedImage image = Decode(path, 16);

        Assert.Equal(16, image.BitDepth);
        Assert.Equal(HeifItem.Samples((byte)(images * 10)), image.Pixels16);
        Assert.Equal(images, tool.Runs.Length);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void At_8_bits_nothing_changes(int images)
    {
        string path = Write(images, deep: true);
        using var tool = new WorkingTool("images");

        DecodedImage image = Decode(path, 8);

        Assert.Equal(8, image.BitDepth);
        var png = new MemoryStream(HeifBoxes.Png((byte)(images * 10), deep: true));
        Assert.Equal(SkiaImageReader.DecodeToRgb24(png).Pixels, image.Pixels);
    }

    // The tool gets no other arguments for 16 bits: it takes the depth from the file.
    [Fact]
    public void Both_depths_run_the_tool_alike()
    {
        string path = Write(images: 2, deep: true);
        using var tool = new WorkingTool("images");

        Decode(path, 8);
        Decode(path, 16);

        // The last argument is in a temporary folder of its own each time.
        Assert.Equal(tool.Runs[..2].Select(run => run[..^2]), tool.Runs[2..].Select(run => run[..^2]));
        Assert.Equal(4, tool.Runs.Length);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void An_8_bit_file_is_not_padded_to_16(int images)
    {
        string path = Write(images, deep: false);
        using var tool = new WorkingTool("images");

        DecodedImage image = Decode(path, 16);

        Assert.Equal(8, image.BitDepth);
        Assert.Equal(images * 10, image.Pixels[0]);
    }

    /// <summary>A file of 1 or 2 images, the last one the main one, with the shade 10 times its number.</summary>
    private string Write(int images, bool deep)
    {
        HeifItem[] items = [.. Enumerable.Range(1, images).Select(id => new HeifItem((uint)id, (byte)(id * 10), Deep: deep))];
        string path = Path.Combine(_folder, "photo.heic");
        File.WriteAllBytes(path, HeifBoxes.File((uint)images, false, BoxSize.Bits32, items));
        return path;
    }

    private static DecodedImage Decode(string path, int bitDepth)
    {
        using var stream = File.OpenRead(path);
        return new HeifImageDecoder().Decode(stream, new DecodeContext(path, bitDepth));
    }
}
