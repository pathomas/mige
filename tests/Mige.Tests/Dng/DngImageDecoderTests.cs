using DngSharp.Dng.Sdk.Imaging;
using System.IO.Compression;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Dng;

public class DngImageDecoderTests
{
    private const string Sample = "05_PGTM2_unsigned8";

    private sealed class FakeBackend(bool canRender, Exception? toThrow) : IRenderBackend
    {
        public int Calls;
        public string Name => "Fake";
        public bool CanRender(PreparedNegative n, RenderSettings s) => canRender;
        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s) { Calls++; throw toThrow!; }
        public ushort[] RenderRgb16(PreparedNegative n, RenderSettings s) { Calls++; throw toThrow!; }
        public SimpleImage RenderLinear(PreparedNegative n, RenderSettings s) { Calls++; throw toThrow!; }
    }

    [GoldenFact]
    public void Backend_that_throws_falls_back_to_cpu_with_one_note()
    {
        var notes = new List<string>();
        var fake = new FakeBackend(canRender: true, new InvalidOperationException("out of memory"));
        var viaFake = SampleDecoder.Decode(new DngImageDecoder(fake, notes.Add), Sample);
        var cpu = SampleDecoder.Decode(new DngImageDecoder(), Sample);
        Assert.Equal(cpu.Pixels, viaFake.Pixels);
        Assert.Equal(1, fake.Calls);
        Assert.Single(notes);
        Assert.Contains("Fake", notes[0]);
        Assert.Contains("out of memory", notes[0]);
    }

    [GoldenFact]
    public void Backend_that_declines_is_not_called_and_says_nothing()
    {
        var notes = new List<string>();
        var fake = new FakeBackend(canRender: false, null);
        SampleDecoder.Decode(new DngImageDecoder(fake, notes.Add), Sample);
        Assert.Equal(0, fake.Calls);
        Assert.Empty(notes);
    }

    [Fact]
    public void Garbage_with_tiff_magic_is_a_conversion_error()
    {
        byte[] bytes = [(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 0xFF, 0xFF, 1, 2, 3, 4, 5, 6];
        Assert.Throws<MigeConversionException>(() => new DngImageDecoder().Decode(new MemoryStream(bytes)));
    }

    [GoldenFact]
    public void Truncated_dng_is_a_conversion_error()
    {
        byte[] full = File.ReadAllBytes(GoldenData.SamplePath(Sample));
        Assert.Throws<MigeConversionException>(
            () => new DngImageDecoder().Decode(new MemoryStream(full[..(full.Length / 2)])));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void Plain_tiff_that_is_not_a_dng_is_a_conversion_error(int bitDepth)
    {
        var ex = Assert.Throws<MigeConversionException>(
            () => new DngImageDecoder().Decode(new MemoryStream(DngSignatureTests.Picture(bitDepth))));
        Assert.Contains("not a DNG, or damaged", ex.Message);
    }

    [Fact]
    public void Dng_as_BigTiff_gives_the_same_pixels()
    {
        ushort[] samples = [.. Enumerable.Range(0, 32 * 16 * 3).Select(i => (ushort)(i * 40))];
        var classic = new DngImageDecoder().Decode(new MemoryStream(SyntheticDng.LinearRaw(32, 16, samples)));
        var big = new DngImageDecoder().Decode(new MemoryStream(SyntheticDng.LinearRaw(32, 16, samples, bigTiff: true)));
        Assert.True(classic.Pixels.Distinct().Count() > 10);
        Assert.Equal(classic.Pixels, big.Pixels);
    }

    [Fact]
    public void Dng_from_a_stream_that_cannot_seek_decodes()
    {
        byte[] file = SyntheticDng.LinearRaw(32, 16, [.. Enumerable.Repeat((ushort)8000, 32 * 16 * 3)]);
        using var zip = new MemoryStream();
        using (var write = new GZipStream(zip, CompressionLevel.Fastest, leaveOpen: true)) write.Write(file);
        zip.Position = 0;
        using var forwardOnly = new GZipStream(zip, CompressionMode.Decompress);
        Assert.Equal(new DngImageDecoder().Decode(new MemoryStream(file)).Pixels, new DngImageDecoder().Decode(forwardOnly).Pixels);
    }

    [GoldenTheory]
    [InlineData("05_PGTM2_unsigned8")]
    [InlineData("03_jxl_bayer_raw_integer")]
    [InlineData("04_PGTM2_per_profile")]
    public void Corrupted_or_truncated_files_are_conversion_errors_or_decode(string name)
    {
        // Damaged strip/tile data surfaces as AggregateException and InvalidOperationException
        // from inside dngSharp, not only DngException.
        byte[] full = File.ReadAllBytes(GoldenData.SamplePath(name));
        var rng = new Random(1);
        var inputs = new List<byte[]>();
        for (int i = 0; i < 30; i++) inputs.Add(full[..(int)((long)full.Length * i / 30)]);
        for (int i = 0; i < 30; i++)
        {
            byte[] damaged = (byte[])full.Clone();
            for (int k = 0; k < 20; k++) damaged[rng.Next(damaged.Length)] = (byte)rng.Next(256);
            inputs.Add(damaged);
        }

        for (int index = 0; index < inputs.Count; index++)
        {
            byte[] input = inputs[index];
            var ex = Record.Exception(() => new DngImageDecoder().Decode(new MemoryStream(input)));
            string kind = index < 30 ? "truncated" : "damaged";
            Assert.True(ex is null or MigeConversionException, $"{name}, case {index} ({kind}), {input.Length} bytes: {ex}");
        }
    }

    [Fact]
    public void Aggregate_of_DngExceptions_is_reported_like_a_bare_DngException()
    {
        var inner = new DngSharp.Dng.Sdk.Errors.DngException(DngSharp.Dng.Sdk.Errors.DngError.BadFormat, "bad strip");
        var aggregate = new AggregateException(inner, new AggregateException(inner));
        var bare = DngImageDecoder.ToConversionException(inner);
        var ex = DngImageDecoder.ToConversionException(aggregate);
        Assert.Equal(bare.Message, ex.Message);
        Assert.StartsWith("Dng decoder: ", ex.Message);
        Assert.Same(aggregate, ex.InnerException);
    }

    [Fact]
    public void Non_dng_failure_message_includes_the_exception_type()
    {
        var ex = DngImageDecoder.ToConversionException(new IndexOutOfRangeException("oops"));
        Assert.Equal("Dng decoder: could not read the file: IndexOutOfRangeException: oops", ex.Message);
    }
}
