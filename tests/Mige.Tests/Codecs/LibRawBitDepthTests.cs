using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Mige.Codecs.Common;
using Mige.Codecs.LibRaw;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Codecs;

/// <summary>
/// The bit depth and the colour space of camera RAW. The stand-in returns its input, so each test gives the PPM that dcraw_emu would write.
/// </summary>
[Collection(ToolPathCollection.Name)]
public sealed class LibRawBitDepthTests
{
    // 2 x 1. The two bytes of most samples differ, so the byte order shows.
    private static readonly ushort[] Samples = [0x0102, 0, 0xFFFF, 0x00FF, 0xFF00, 0x8001];
    private static readonly byte[] Bytes = [1, 2, 3, 253, 254, 255];

    private static byte[] Ppm(int maxVal, byte[] data) => [.. Encoding.ASCII.GetBytes($"P6\n2 1\n{maxVal}\n"), .. data];

    private static byte[] Ppm16()
    {
        var data = new byte[Samples.Length * 2];
        for (int i = 0; i < Samples.Length; i++) BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(i * 2), Samples[i]);
        return Ppm(65535, data);
    }

    private static DecodedImage Decode(byte[] ppm, int bitDepth) =>
        new LibRawImageDecoder().Decode(new MemoryStream(ppm), new DecodeContext(BitDepth: bitDepth));

    [Fact]
    public void At_16_bits_the_tool_is_asked_for_them_and_every_sample_is_kept()
    {
        using var tool = new WorkingTool();

        DecodedImage image = Decode(Ppm16(), 16);

        Assert.Equal((2, 1, 16), (image.Width, image.Height, image.BitDepth));
        Assert.Equal(Samples, image.Pixels16);
        Assert.Contains("-6", Assert.Single(tool.Runs));
    }

    // "-g 2.4 12.92" is the sRGB curve. Without it dcraw_emu writes that of BT.709. The last two are the two files.
    [Theory]
    [InlineData(8, "-w -g 2.4 12.92 -Z")]
    [InlineData(16, "-w -g 2.4 12.92 -6 -Z")]
    public void The_tool_is_asked_for_the_sRGB_curve(int bitDepth, string options)
    {
        using var tool = new WorkingTool();

        Decode(bitDepth == 16 ? Ppm16() : Ppm(255, Bytes), bitDepth);

        Assert.Equal(options.Split(' '), Assert.Single(tool.Runs)[..^2]);
    }

    [Fact]
    public void Eight_bits_are_kept_as_they_are()
    {
        using var tool = new WorkingTool();

        DecodedImage image = Decode(Ppm(255, Bytes), 8);

        Assert.Equal(Bytes, image.Pixels);
    }

    [Fact]
    public void A_tool_that_still_writes_8_bits_gives_an_8_bit_image()
    {
        using var tool = new WorkingTool();

        DecodedImage image = Decode(Ppm(255, Bytes), 16);

        Assert.Equal(8, image.BitDepth);
        Assert.Equal(Bytes, image.Pixels);
    }

    [Fact]
    public void Sixteen_bits_that_were_not_asked_for_are_an_error()
    {
        using var tool = new WorkingTool();

        var error = Assert.Throws<MigeConversionException>(() => Decode(Ppm16(), 8));

        Assert.Contains("65536-level", error.Message);
    }

    [Theory]
    [InlineData(8, 1023)]
    [InlineData(16, 1023)]
    [InlineData(16, 65534)]
    public void Another_maxval_is_an_error(int bitDepth, int maxVal)
    {
        using var tool = new WorkingTool();

        var error = Assert.Throws<MigeConversionException>(() => Decode(Ppm(maxVal, new byte[12]), bitDepth));

        Assert.Contains($"{maxVal + 1}-level", error.Message);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(6)] // enough for 8 bits, half of what 16 need
    [InlineData(11)]
    public void A_truncated_16_bit_file_is_an_error(int length)
    {
        using var tool = new WorkingTool();

        var error = Assert.Throws<MigeConversionException>(() => Decode(Ppm(65535, new byte[length]), 16));

        Assert.Equal("dcraw_emu produced a truncated PPM file.", error.Message);
    }

    // dcraw_emu's header is numbers that Mige cannot trust: they are checked before anything is allocated.
    [Theory]
    [InlineData("two 1 255")]
    [InlineData("2 1.5 255")]
    [InlineData("2 1 many")]
    [InlineData("99999999999 1 255")]
    [InlineData("2 1 99999999999")]
    [InlineData("0 1 255")]
    [InlineData("2 0 255")]
    [InlineData("-2 1 255")]
    [InlineData("2 -1 65535")]
    [InlineData("2 1 0")]
    [InlineData("2 1 -1")]
    [InlineData("2 1 2147483647")]
    [InlineData("30000 30000 255")] // more samples than an array holds
    [InlineData("2147483647 2147483647 65535")]
    public void A_bad_header_is_an_error(string numbers)
    {
        using var tool = new WorkingTool();
        byte[] ppm = [.. Encoding.ASCII.GetBytes($"P6\n{numbers}\n"), .. new byte[12]];

        var error = Assert.Throws<MigeConversionException>(() => Decode(ppm, 16));

        Assert.StartsWith("dcraw_emu produced ", error.Message);
    }

    // 16-bit samples are read in parts, because their bytes can be more than one span holds.
    [Fact]
    public void A_16_bit_image_of_several_parts_keeps_every_sample()
    {
        const int width = 1000, height = 701; // 2.1 million samples
        var samples = new ushort[width * height * 3];
        for (int i = 0; i < samples.Length; i++) samples[i] = (ushort)(i * 40503);
        var data = new byte[samples.Length * 2];
        for (int i = 0; i < samples.Length; i++) BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(i * 2), samples[i]);
        using var tool = new WorkingTool();

        DecodedImage image = Decode([.. Encoding.ASCII.GetBytes($"P6\n{width} {height}\n65535\n"), .. data], 16);

        Assert.Equal(samples, image.Pixels16);
    }

    [Theory]
    [InlineData(8, RgbColorSpace.DisplayP3)]
    [InlineData(8, RgbColorSpace.AdobeRgb)]
    [InlineData(8, RgbColorSpace.ProPhotoRgb)]
    [InlineData(8, RgbColorSpace.Rec2020)]
    [InlineData(16, RgbColorSpace.DisplayP3)]
    [InlineData(16, RgbColorSpace.Rec2020)]
    public void Another_space_is_converted_from_the_sRGB_that_the_tool_gives(int bitDepth, RgbColorSpace space)
    {
        using var tool = new WorkingTool();
        byte[] ppm = bitDepth == 16 ? Ppm16() : Ppm(255, Bytes);
        DecodedImage srgb = Decode(ppm, bitDepth);

        DecodedImage image = new LibRawImageDecoder().Decode(new MemoryStream(ppm), new DecodeContext(BitDepth: bitDepth, ColorSpace: space));

        DecodedImage expected = ColorConversion.Convert(srgb, ColorConversion.Skia(RgbColorSpace.Srgb), space);
        Assert.Equal((space, bitDepth), (image.ColorSpace, image.BitDepth));
        if (bitDepth == 16) Assert.Equal(expected.Pixels16, image.Pixels16);
        else Assert.Equal(expected.Pixels, image.Pixels);
        Assert.Equal(tool.Runs[0].Length, tool.Runs[1].Length); // no other argument
    }

    [Fact]
    public void The_space_of_the_source_is_sRGB()
    {
        using var tool = new WorkingTool();

        DecodedImage image = new LibRawImageDecoder().Decode(new MemoryStream(Ppm(255, Bytes)), new DecodeContext(ColorSpace: null));

        Assert.Equal(RgbColorSpace.Srgb, image.ColorSpace);
        Assert.Equal(Bytes, image.Pixels);
    }

    // The real dcraw_emu on Bayer DNGs: the decoder takes them, whatever their extension says.
    [DcrawEmuTheory]
    [InlineData("16_synthetic_rgbtables_background")]
    [InlineData("20_copier_gains")]
    [InlineData("21_orientation_6")]
    public void The_high_byte_of_16_bits_is_the_8_bit_render(string sample)
    {
        byte[] data = File.ReadAllBytes(GoldenData.SamplePath(sample));

        DecodedImage eight = Decode(data, 8);
        DecodedImage sixteen = Decode(data, 16);

        Assert.Equal((eight.Width, eight.Height), (sixteen.Width, sixteen.Height));
        Assert.Equal(eight.Pixels, Array.ConvertAll(sixteen.Pixels16, s => (byte)(s >> 8)));
        Assert.Contains(sixteen.Pixels16, s => (byte)s != 0); // not 8 bits padded to 16
    }

    // The real dcraw_emu: the output must be the sRGB curve over what it writes as linear, with the same brightening.
    [DcrawEmuTheory]
    [InlineData("16_synthetic_rgbtables_background")]
    [InlineData("19_synthetic_outofgamut_red")]
    [InlineData("21_orientation_6")]
    public void The_output_of_a_raw_file_follows_the_sRGB_curve(string sample)
    {
        string path = GoldenData.SamplePath(sample);
        ushort[] linear = LinearSamples(path);
        byte[] data = File.ReadAllBytes(path);

        DecodedImage eight = Decode(data, 8);
        DecodedImage sixteen = Decode(data, 16);

        Assert.Equal(linear.Length, sixteen.Pixels16.Length);
        Assert.Equal(linear.Length, eight.Pixels.Length);
        int wrong = 0;
        for (int i = 0; i < linear.Length; i++)
        {
            // The tool cuts the digits off, so the light is from linear[i] up to the next step. 2 codes for its curve.
            double low = Srgb(linear[i] / 65536.0) * 65535 - 2;
            double high = Srgb((linear[i] + 1) / 65536.0) * 65535 + 2;
            if (sixteen.Pixels16[i] < low || sixteen.Pixels16[i] > high) wrong++;
            if (eight.Pixels[i] < (int)low >> 8 || eight.Pixels[i] > (int)high >> 8) wrong++;
        }

        Assert.Equal(0, wrong);
        Assert.Contains(linear, v => v is > 3000 and < 30000); // there are mid tones, where the curves differ most
    }

    private static double Srgb(double light) =>
        light <= 0.0031308 ? light * 12.92 : 1.055 * Math.Pow(light, 1 / 2.4) - 0.055;

    // dcraw_emu's linear 16-bit output ("-g 1 1") of a file, read without the decoder.
    private static ushort[] LinearSamples(string path)
    {
        string tool = DcrawEmuLocator.Resolve();
        string ppm = Path.Combine(Path.GetTempPath(), $"mige-test-linear-{Guid.NewGuid():N}.ppm");
        var start = new ProcessStartInfo(tool);
        foreach (string argument in new[] { "-w", "-g", "1", "1", "-6", "-Z", ppm, path }) start.ArgumentList.Add(argument);
        // As the decoder does: Linux and macOS find libraw beside the tool only when told.
        start.Environment["LD_LIBRARY_PATH"] = start.Environment["DYLD_LIBRARY_PATH"] = Path.GetDirectoryName(tool);
        try
        {
            using var process = Process.Start(start)!;
            process.WaitForExit();
            Assert.Equal(0, process.ExitCode);

            byte[] file = File.ReadAllBytes(ppm);
            int end = 0; // the header is three lines
            for (int lines = 0; lines < 3; end++) if (file[end] == '\n') lines++;
            Assert.EndsWith("\n65535\n", Encoding.ASCII.GetString(file, 0, end));

            var samples = new ushort[(file.Length - end) / 2];
            for (int i = 0; i < samples.Length; i++) samples[i] = BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(end + i * 2));
            return samples;
        }
        finally
        {
            File.Delete(ppm);
        }
    }
}
