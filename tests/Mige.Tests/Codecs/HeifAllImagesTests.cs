using Mige.Codecs.Common;
using Mige.Codecs.Heif;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Codecs;

/// <summary>Every image of a HEIC is converted, with the stand-in for heif-dec (no libheif needed).</summary>
[Collection(ToolPathCollection.Name)]
public sealed class HeifAllImagesTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("mige-test-heif-all-").FullName;
    private readonly List<string> _notes = [];

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Theory]
    [InlineData(2)]
    [InlineData(11)] // out-10.png and out-11.png sort before out-2.png
    public void Every_image_is_written_in_order_from_one_run(int count)
    {
        string path = Write(Shades(count));
        using var tool = new WorkingTool("images");

        var written = ConvertAll(path);

        Assert.Equal(Enumerable.Range(1, count).Select(i => Path.Combine(_folder, $"out-{i}.png")), written);
        Assert.Equal(Enumerable.Range(1, count).Select(i => (byte)(i * 10)), written.Select(Shade));
        Assert.Equal([$"photo.heic: {count} images written"], _notes);
        Assert.Equal(count + 1, Directory.GetFileSystemEntries(_folder).Length);
        AssertOneRunAndNoFilesLeft(tool);
    }

    [Fact]
    public void One_image_keeps_the_name_and_gives_no_note()
    {
        string path = Write(10);
        using var tool = new WorkingTool("images");

        string written = Assert.Single(ConvertAll(path));

        Assert.Equal(Path.Combine(_folder, "out.png"), written);
        Assert.Equal(10, Shade(written));
        Assert.Empty(_notes);
        AssertOneRunAndNoFilesLeft(tool);
    }

    [Fact]
    public void At_16_bits_the_samples_are_the_tools()
    {
        string path = Write([10, 20], deep: true);
        using var tool = new WorkingTool("images");
        var images = new List<DecodedImage>();

        using (var stream = File.OpenRead(path))
        {
            Assert.Equal(2, Decoder().DecodeAll(stream, new DecodeContext(path, 16), (_, _, image) => images.Add(image)));
        }

        Assert.Equal([HeifItem.Samples(10), HeifItem.Samples(20)], images.Select(image => image.Pixels16));
    }

    [Fact]
    public void A_stream_without_a_path_is_decoded_too()
    {
        byte[] file = File.ReadAllBytes(Write(10, 20));
        using var tool = new WorkingTool("images");
        var images = new List<(int, int, byte)>();

        Decoder().DecodeAll(new MemoryStream(file), new DecodeContext(), (index, count, image) => images.Add((index, count, image.Pixels[0])));

        Assert.Equal([(1, 2, 10), (2, 2, 20)], images);
        ExternalToolTests.AssertHeifFilesDeleted(Assert.Single(tool.Runs));
    }

    [Fact]
    public void The_file_of_an_image_is_gone_before_the_image_is_used()
    {
        string path = Write(10, 20, 30);
        using var tool = new WorkingTool("images");
        var left = new List<string>();

        using (var stream = File.OpenRead(path))
        {
            Decoder().DecodeAll(stream, new DecodeContext(path), (_, _, _) => left.Add(string.Join(' ',
                Directory.GetFiles(Path.GetDirectoryName(tool.Runs[0][^1])!).Select(Path.GetFileName).Order())));
        }

        Assert.Equal(["out-2.png out-3.png", "out-3.png", ""], left);
    }

    [Theory]
    [InlineData(1)] // no file written
    [InlineData(2)]
    [InlineData(3)]
    public void An_unreadable_image_fails_the_whole_file(int unreadable)
    {
        byte?[] shades = Shades(3);
        shades[unreadable - 1] = null;
        string path = Write(shades);
        using var tool = new WorkingTool("images");

        AssertFails(path, tool, "heif-dec could not decode every image of the HEIC/HEIF file (exit code 1): "
            + $"Could not decode image {unreadable} of 3. Without --all-images only the main image is converted.");
    }

    [Fact]
    public void A_file_of_one_unreadable_image_gives_the_usual_error()
    {
        string path = Write([null]);
        using var tool = new WorkingTool("images");

        AssertFails(path, tool, "heif-dec failed to decode the HEIC/HEIF file (exit code 1): Could not decode image 1 of 1");
    }

    // heif-dec goes on after a file it cannot write, for example on a full disk, and ends with exit code 0.
    // SkiaImageReader takes a cut-off PNG for a good one at 8 bits, so only the message tells.
    [Theory]
    [InlineData("cut-off-image", "could not write image")]
    [InlineData("lost-image", "File contains 3 images")]
    public void A_cut_off_or_missing_file_fails_the_whole_file(string mode, string message)
    {
        string path = Write(10, 20, 30);
        using var tool = new WorkingTool(mode);

        AssertFails(path, tool, "heif-dec could not decode every image of the HEIC/HEIF file (exit code 0): "
            + $"{message}. Without --all-images only the main image is converted.");
    }

    [Fact]
    public void An_error_of_the_caller_leaves_no_files()
    {
        string path = Write(10, 20, 30);
        using var tool = new WorkingTool("images");
        using var stream = File.OpenRead(path);

        Assert.Throws<InvalidOperationException>(() => Decoder().DecodeAll(stream, new DecodeContext(path),
            (index, _, _) => { if (index == 2) throw new InvalidOperationException(); }));

        AssertOneRunAndNoFilesLeft(tool);
    }

    private void AssertFails(string path, WorkingTool tool, string message)
    {
        Assert.Equal(message, Assert.Throws<MigeConversionException>(() => ConvertAll(path)).Message);

        Assert.Empty(_notes);
        Assert.Equal([path], Directory.GetFileSystemEntries(_folder));
        AssertOneRunAndNoFilesLeft(tool);
    }

    // The tool reads the source itself, so only its output is in the temporary folder.
    private static void AssertOneRunAndNoFilesLeft(WorkingTool tool) =>
        Assert.False(Directory.Exists(Path.GetDirectoryName(Assert.Single(tool.Runs)[^1])), "The temporary folder was left behind.");

    private HeifImageDecoder Decoder() => new(_notes.Add);

    private IReadOnlyList<string> ConvertAll(string path)
    {
        var decoders = new DecoderRegistry();
        decoders.Register(Decoder());
        var encoders = new EncoderRegistry();
        encoders.Register(new PngImageEncoder());
        return new ImageConverter(decoders, encoders).ConvertAll(path, Path.Combine(_folder, "out.png"), diagnostics: _notes.Add);
    }

    private static byte?[] Shades(int count) => [.. Enumerable.Range(1, count).Select(i => (byte?)(i * 10))];

    private static byte Shade(string path)
    {
        using var stream = File.OpenRead(path);
        return SkiaImageReader.DecodeToRgb24(stream).Pixels[0];
    }

    private string Write(params byte?[] shades) => Write(shades, deep: false);

    private string Write(byte?[] shades, bool deep)
    {
        string path = Path.Combine(_folder, "photo.heic");
        File.WriteAllBytes(path, HeifBoxes.File(1, false, BoxSize.Bits32,
            [.. shades.Select((shade, i) => new HeifItem((uint)i + 1, shade, Deep: deep))]));
        return path;
    }
}
