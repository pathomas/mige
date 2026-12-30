using Mige.Cli;
using Mige.Codecs.Dng.Develop;
using Mige.Core;

namespace Mige.Tests.Cli;

public class ColorSpaceOptionTests
{
    [Theory]
    [InlineData(RgbColorSpace.Srgb, "a.dng", "b.png")]
    [InlineData(RgbColorSpace.Srgb, "a.dng", "b.png", "--color-space", "srgb")]
    [InlineData(RgbColorSpace.DisplayP3, "a.dng", "--color-space", "p3", "b.png")]
    [InlineData(RgbColorSpace.AdobeRgb, "--color-space", "adobergb", "a.dng", "b.png")]
    [InlineData(RgbColorSpace.ProPhotoRgb, "--color-space", "prophoto", "a.dng", "b.png")]
    [InlineData(RgbColorSpace.Rec2020, "--color-space", "rec2020", "a.dng", "b.png")]
    [InlineData(null, "--color-space", "source", "a.dng", "b.png")]
    [InlineData(RgbColorSpace.DisplayP3, "--color-space", "P3", "a.dng", "b.png")]
    [InlineData(RgbColorSpace.AdobeRgb, "--color-space", "AdobeRGB", "a.dng", "b.png")]
    [InlineData(null, "--color-space", "SOURCE", "a.dng", "b.png")]
    public void Extracts_the_space_and_removes_it(RgbColorSpace? expected, params string[] args)
    {
        Assert.True(ColorSpaceOption.TryExtract(ref args, out RgbColorSpace? space, out string? error));
        Assert.Null(error);
        Assert.Equal(expected, space);
        Assert.Equal(["a.dng", "b.png"], args);
    }

    [Theory]
    [InlineData("--color-space")]
    [InlineData("--color-space", "")]
    [InlineData("--color-space", "1")]
    [InlineData("--color-space", " p3")]
    [InlineData("--color-space", "displayp3")]
    [InlineData("--color-space", "cmyk")]
    [InlineData("--color-space", "--format")]
    public void Rejects_bad_usage(params string[] args)
    {
        Assert.False(ColorSpaceOption.TryExtract(ref args, out _, out string? error));
        Assert.Equal("--color-space requires srgb, p3, adobergb, prophoto, rec2020 or source, e.g. --color-space p3", error);
    }

    [Theory]
    [InlineData("p3", "adobergb")]
    [InlineData("srgb", "srgb")]
    public void Can_be_given_once(string first, string second)
    {
        string[] args = ["--color-space", first, "a.dng", "--color-space", second];
        Assert.False(ColorSpaceOption.TryExtract(ref args, out _, out string? error));
        Assert.Equal("--color-space can be given only once", error);
    }

    [Theory]
    [InlineData(RgbColorSpace.ProPhotoRgb, 8, "ProPhoto RGB")]
    [InlineData(RgbColorSpace.Rec2020, 8, "Rec.2020")]
    [InlineData(RgbColorSpace.ProPhotoRgb, 16, null)]
    [InlineData(RgbColorSpace.Rec2020, 16, null)]
    [InlineData(RgbColorSpace.Srgb, 8, null)]
    [InlineData(RgbColorSpace.DisplayP3, 8, null)]
    [InlineData(RgbColorSpace.AdobeRgb, 8, null)]
    [InlineData(null, 8, null)]
    public void The_widest_spaces_are_noted_at_8_bits(RgbColorSpace? space, int bitDepth, string? name)
    {
        var encoders = new EncoderRegistry();
        Program.RegisterBuiltIns(new DecoderRegistry(), encoders, null, DngDecodeOptions.Default);

        Assert.Equal(
            name is null ? null : $"{name} at 8 bits per channel can show bands in smooth areas; for a source with more than 8 bits, use --bit-depth 16 (png, tiff, avif, jxl)",
            ColorSpaceOption.BandingNote(space, bitDepth, encoders));
    }
}
