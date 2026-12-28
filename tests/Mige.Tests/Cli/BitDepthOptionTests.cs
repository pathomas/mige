using Mige.Cli;
using Mige.Codecs.Dng.Develop;
using Mige.Core;

namespace Mige.Tests.Cli;

public class BitDepthOptionTests
{
    private static readonly EncoderRegistry BuiltIns = CreateBuiltIns();

    private static EncoderRegistry CreateBuiltIns()
    {
        var encoders = new EncoderRegistry();
        Program.RegisterBuiltIns(new DecoderRegistry(), encoders, null, DngDecodeOptions.Default);
        return encoders;
    }

    [Theory]
    [InlineData(new[] { "a.dng", "b.png" }, 8, new[] { "a.dng", "b.png" })]
    [InlineData(new[] { "a.dng", "--bit-depth", "8", "b.png" }, 8, new[] { "a.dng", "b.png" })]
    [InlineData(new[] { "--bit-depth", "16", "a.dng", "b.png" }, 16, new[] { "a.dng", "b.png" })]
    [InlineData(new[] { "a.dng", "b.png", "--bit-depth", "16", "--bit-depth", "8" }, 8, new[] { "a.dng", "b.png" })]
    public void Extracts_depth_and_removes_it(string[] args, int expected, string[] rest)
    {
        Assert.True(BitDepthOption.TryExtract(ref args, out int bitDepth, out string? error));
        Assert.Null(error);
        Assert.Equal(expected, bitDepth);
        Assert.Equal(rest, args);
    }

    [Theory]
    [InlineData("--bit-depth")]
    [InlineData("--bit-depth", "")]
    [InlineData("--bit-depth", "0")]
    [InlineData("--bit-depth", "10")]
    [InlineData("--bit-depth", "12")]
    [InlineData("--bit-depth", "-16")]
    [InlineData("--bit-depth", "16.0")]
    [InlineData("--bit-depth", "sixteen")]
    public void Rejects_bad_usage(params string[] args)
    {
        Assert.False(BitDepthOption.TryExtract(ref args, out _, out string? error));
        Assert.Equal("--bit-depth requires 8 or 16, e.g. --bit-depth 16", error);
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("jpeg")]
    [InlineData("webp")]
    [InlineData("jpegli")]
    [InlineData("JPG")]
    public void Sixteen_bits_to_an_8_bit_format_is_an_error(string format)
    {
        Assert.False(BitDepthOption.Check(16, format, BuiltIns, out string? error, out string? note));
        Assert.Equal(
            $"--bit-depth 16 needs a format that holds more than 8 bits (png, tiff, avif, jxl), not {format.ToLowerInvariant()}", error);
        Assert.Null(note);
    }

    [Theory]
    [InlineData("png")]
    [InlineData("tif")]
    [InlineData("tiff")]
    [InlineData("jxl")]
    [InlineData("xyz")] // the converter reports an unknown format
    [InlineData("")]
    public void Sixteen_bits_to_a_16_bit_or_unknown_format_says_nothing(string format)
    {
        Assert.True(BitDepthOption.Check(16, format, BuiltIns, out string? error, out string? note));
        Assert.Null(error);
        Assert.Null(note);
    }

    [Theory]
    [InlineData("avif")]
    [InlineData("AVIF")]
    public void Avif_is_noted_with_its_limit(string format)
    {
        Assert.True(BitDepthOption.Check(16, format, BuiltIns, out string? error, out string? note));
        Assert.Null(error);
        // A maximum: an 8-bit source still gives an 8-bit file, and has its own note.
        Assert.Equal("avif holds at most 12 bits per channel; writing at most 12", note);
    }

    [Theory]
    [InlineData("jpg")]
    [InlineData("jpeg")]
    [InlineData("png")]
    [InlineData("webp")]
    [InlineData("tif")]
    [InlineData("tiff")]
    [InlineData("jpegli")]
    [InlineData("avif")]
    [InlineData("jxl")]
    public void Eight_bits_suit_every_format(string format)
    {
        Assert.NotNull(BuiltIns.Resolve(format));
        Assert.True(BitDepthOption.Check(8, format, BuiltIns, out string? error, out string? note));
        Assert.Null(error);
        Assert.Null(note);
    }
}
