using System.Collections.Concurrent;
using Mige.Core;

namespace Mige.Tests.Core;

/// <summary>How the requested depth reaches the decoder, and what is said when it is not met.</summary>
public sealed class BitDepthConversionTests : IDisposable
{
    private const string Note = "a.src: decoded at 8 bits, so the output is 8-bit";
    private static readonly EncodeOptions Sixteen = new(BitDepth: 16);
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly DecoderRegistry _decoders = new();
    private readonly EncoderRegistry _encoders = new();
    private readonly ConcurrentQueue<string> _notes = [];

    public BitDepthConversionTests()
    {
        _encoders.Register(new Encoder("deep", 16));
        _encoders.Register(new Encoder("twelve", 12));
        _encoders.Register(new ShallowEncoder());
    }

    public void Dispose() => Directory.Delete(_dir, true);

    /// <summary>Returns images of at most <paramref name="depth"/> bits, or of exactly that many if it ignores the request.</summary>
    private sealed class Decoder(int depth, bool ignoresRequest = false) : IImageDecoder
    {
        public readonly ConcurrentQueue<int> Requested = [];
        public string Name => "Fake";
        public bool CanDecode(string path) => path.EndsWith(".src");
        public bool CanDecode(ReadOnlySpan<byte> header) => false;
        public DecodedImage Decode(Stream stream) => Decode(stream, new DecodeContext());

        public DecodedImage Decode(Stream stream, DecodeContext context)
        {
            Requested.Enqueue(context.BitDepth);
            return (ignoresRequest ? depth : Math.Min(depth, context.BitDepth)) == 16
                ? new DecodedImage(1, 1, new ushort[3])
                : new DecodedImage(1, 1, new byte[3]);
        }
    }

    /// <summary>Writes the depth of the image it is given as its only byte.</summary>
    private sealed class Encoder(string format, int maxBitDepth) : IImageEncoder
    {
        public string Name => format;
        public int MaxBitDepth => maxBitDepth;
        public bool CanEncode(string f) => f == format;
        public byte[] Encode(DecodedImage image, EncodeOptions options) => [(byte)image.BitDepth];
    }

    /// <summary>Does not mention a depth, like an encoder written before there was one.</summary>
    private sealed class ShallowEncoder : IImageEncoder
    {
        public string Name => "shallow";
        public bool CanEncode(string f) => f == "shallow";
        public byte[] Encode(DecodedImage image, EncodeOptions options) => [(byte)image.Pixels.Length];
    }

    /// <summary>Does not mention the context, like a decoder written before there was one.</summary>
    private sealed class PlainDecoder : IImageDecoder
    {
        public string Name => "Plain";
        public bool CanDecode(string path) => path.EndsWith(".src");
        public bool CanDecode(ReadOnlySpan<byte> header) => false;
        public DecodedImage Decode(Stream stream) => new(1, 1, new byte[3]);
    }

    private Decoder Use(int depth, bool ignoresRequest = false)
    {
        var decoder = new Decoder(depth, ignoresRequest);
        _decoders.Register(decoder);
        return decoder;
    }

    private string Input(string name = "a")
    {
        string path = Path.Combine(_dir, name + ".src");
        File.WriteAllBytes(path, [1]);
        return path;
    }

    private string Output(string format, string name = "a") => Path.Combine(_dir, $"{name}.{format}");

    private void Convert(string format, EncodeOptions? options) =>
        new ImageConverter(_decoders, _encoders).Convert(Input(), Output(format), null, options, _notes.Enqueue);

    [Fact]
    public void Sixteen_bits_to_an_8_bit_format_fails_before_decoding()
    {
        var decoder = Use(16);
        var error = Assert.Throws<MigeConversionException>(() => Convert("shallow", Sixteen));
        Assert.Contains(".shallow", error.Message);
        Assert.Empty(decoder.Requested);
        Assert.False(File.Exists(Output("shallow")));
        Assert.Empty(_notes);
    }

    [Theory]
    [InlineData("deep")]
    [InlineData("twelve")] // more than 8: takes the 16-bit image and reduces it itself
    public void A_16_bit_source_reaches_a_deeper_format_at_16_bits(string format)
    {
        Use(16);
        Convert(format, Sixteen);
        Assert.Equal([16], File.ReadAllBytes(Output(format)));
        Assert.Empty(_notes);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(12)]
    [InlineData(32)]
    public void A_depth_other_than_8_or_16_is_refused(int depth)
    {
        var decoder = Use(16);
        Assert.Throws<ArgumentOutOfRangeException>(() => Convert("deep", new EncodeOptions(BitDepth: depth)));
        Assert.Empty(decoder.Requested);
    }

    [Fact]
    public async Task The_decoder_sees_the_requested_depth()
    {
        var decoder = Use(16);
        string input = Input();
        var batch = new BatchConverter(_decoders, _encoders);
        var benchmark = new BenchmarkRunner(_decoders, _encoders);
        foreach (var options in new[] { Sixteen, null })
        {
            Convert("deep", options);
            Assert.Empty((await batch.ConvertBatchAsync([new BatchWorkItem(input, Output("deep"))], "deep", options)).Failures);
            Assert.Null(Assert.Single(benchmark.Run([new BenchmarkWorkItem(input, "deep", Output("deep"))], options)).Error);
        }
        Assert.Equal([16, 16, 16, 8, 8, 8], decoder.Requested);
    }

    [Fact]
    public void An_8_bit_source_is_converted_with_one_note()
    {
        Use(8);
        Convert("deep", Sixteen);
        Assert.Equal([8], File.ReadAllBytes(Output("deep")));
        Assert.Equal([Note], _notes);
    }

    [Fact]
    public void A_decoder_that_does_not_know_the_context_gives_the_8_bit_note()
    {
        _decoders.Register(new PlainDecoder());
        Convert("deep", Sixteen);
        Assert.Equal([8], File.ReadAllBytes(Output("deep")));
        Assert.Equal([Note], _notes);
    }

    [Fact]
    public void An_8_bit_source_is_converted_without_a_diagnostics_callback()
    {
        Use(8);
        new ImageConverter(_decoders, _encoders).Convert(Input(), Output("deep"), options: Sixteen);
        Assert.True(File.Exists(Output("deep")));
    }

    [Fact]
    public async Task A_batch_notes_each_8_bit_source_once_from_both_workers_at_a_time()
    {
        Use(8);
        string[] names = [.. Enumerable.Range(0, 8).Select(i => $"f{i}")];
        // Each note is held until the other worker gives one too. A throw makes its item a failure.
        using var pair = new Barrier(2);
        var result = await new BatchConverter(_decoders, _encoders).ConvertBatchAsync(
            [.. names.Select(n => new BatchWorkItem(Input(n), Output("deep", n)))], "deep", Sixteen,
            maxDegreeOfParallelism: 2, diagnostics: note =>
            {
                if (!pair.SignalAndWait(TimeSpan.FromSeconds(10))) throw new InvalidOperationException("the other worker gave no note");
                _notes.Enqueue(note);
            });
        Assert.Empty(result.Failures);
        Assert.Equal(names.Select(n => $"{n}.src: decoded at 8 bits, so the output is 8-bit"), _notes.Order());
    }

    [Fact]
    public async Task A_diagnostics_callback_that_throws_fails_only_its_own_item()
    {
        Use(8);
        BatchWorkItem[] items = [.. Enumerable.Range(0, 6).Select(i => new BatchWorkItem(Input($"f{i}"), Output("deep", $"f{i}")))];
        var thrown = new InvalidOperationException("no console");
        var result = await new BatchConverter(_decoders, _encoders).ConvertBatchAsync(
            items, "deep", Sixteen, maxDegreeOfParallelism: 2, diagnostics: note =>
            {
                if (note.StartsWith("f2.src")) throw thrown;
                _notes.Enqueue(note);
            });

        Assert.Equal([(items[2], thrown)], result.Failures);
        Assert.Equal(5, _notes.Count);
        Assert.All(items, i => Assert.Equal([8], File.ReadAllBytes(i.OutputPath))); // the failed one was written too
    }

    [Fact]
    public void A_benchmark_passes_the_note_on()
    {
        Use(8);
        new BenchmarkRunner(_decoders, _encoders).Run(
            [new BenchmarkWorkItem(Input(), "deep", Output("deep"))], Sixteen, diagnostics: _notes.Enqueue);
        Assert.Equal([Note], _notes);
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16)]
    public void A_default_conversion_gives_no_note(int sourceDepth)
    {
        Use(sourceDepth);
        Convert("shallow", null);
        Assert.True(File.Exists(Output("shallow")));
        Assert.Empty(_notes);
    }

    [Fact]
    public void An_image_deeper_than_requested_is_an_error()
    {
        Use(16, ignoresRequest: true);
        Assert.Contains("16", Assert.Throws<MigeConversionException>(() => Convert("deep", null)).Message);
        Assert.False(File.Exists(Output("deep")));
    }

    [Fact]
    public void A_benchmark_item_overrides_the_run_options()
    {
        var decoder = Use(16);
        string input = Input();
        var results = new BenchmarkRunner(_decoders, _encoders).Run(
            [
                new BenchmarkWorkItem(input, "shallow", Output("shallow"), new EncodeOptions()),
                new BenchmarkWorkItem(input, "deep", Output("deep")),
            ], Sixteen);
        Assert.All(results, r => Assert.Null(r.Error));
        Assert.Equal([8, 16], decoder.Requested);
    }

    [Theory]
    [InlineData(16, 16, 12, 16)]
    [InlineData(8, 8, 8, 8)] // the depth written, not the one asked for
    public void A_benchmark_result_says_how_deep_the_file_is(int sourceDepth, params int?[] expected)
    {
        Use(sourceDepth);
        string input = Input();
        BenchmarkWorkItem Item(string format, EncodeOptions? options = null) => new(input, format, Output(format), options);
        var results = new BenchmarkRunner(_decoders, _encoders).Run(
            [Item("deep"), Item("twelve"), Item("deep"), Item("deep", new EncodeOptions()), Item("shallow")], Sixteen);

        // The last is refused: that format holds 8 bits.
        Assert.Equal([.. expected, 8, null], results.Select(r => r.OutputBitDepth));
    }
}
