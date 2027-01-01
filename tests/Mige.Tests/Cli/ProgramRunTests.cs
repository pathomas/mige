using DngSharp.Dng.Sdk.Imaging;
using System.Collections.Concurrent;
using System.Reflection;
using DngSharp.Dng.Sdk.Render;
using Mige.Cli;
using Mige.Codecs.Avif;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Heif;
using Mige.Codecs.Jpegli;
using Mige.Codecs.JpegXl;
using Mige.Codecs.LibRaw;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Cli;

/// <summary>Tests that replace the console, which the whole process shares, run alone.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ConsoleCollection
{
    public const string Name = "console";
}

/// <summary>What the command line makes the converters do, with fake codecs.</summary>
[Collection(ConsoleCollection.Name)]
public sealed class ProgramRunTests : IDisposable
{
    private const string AvifNote = "note: avif holds at most 12 bits per channel; writing at most 12";
    private readonly string _dir = Directory.CreateTempSubdirectory().FullName;
    private readonly DecoderRegistry _decoders = new();
    private readonly EncoderRegistry _encoders = new();
    private readonly TextWriter _out = Console.Out, _error = Console.Error;
    private readonly StringWriter _stdout = new(), _stderr = new();

    public ProgramRunTests()
    {
        _encoders.Register(new Encoder("jpg", 8));
        _encoders.Register(new Encoder("webp", 8));
        _encoders.Register(new Encoder("png", 16));
        _encoders.Register(new Encoder("avif", 12));
        Console.SetOut(_stdout); // a synchronized wrapper
        Console.SetError(_stderr);
    }

    public void Dispose()
    {
        Console.SetOut(_out);
        Console.SetError(_error);
        Directory.Delete(_dir, true);
    }

    /// <summary>
    /// Holds each decode until <paramref name="meet"/> run at once, and fails when they never do. Its images are in the
    /// space asked for, or in <paramref name="space"/>.
    /// </summary>
    private sealed class Decoder(int depth = 16, int meet = 1, RgbColorSpace? space = null) : IImageDecoder
    {
        private readonly Barrier _meeting = new(meet);
        private int _running, _mostAtOnce;
        public readonly ConcurrentQueue<int> Requested = [];
        public readonly ConcurrentQueue<RgbColorSpace?> Spaces = [];
        public int MostAtOnce => _mostAtOnce;
        public string Name => "Fake";
        public bool CanDecode(string path) => path.EndsWith(".src");
        public bool CanDecode(ReadOnlySpan<byte> header) => false;
        public DecodedImage Decode(Stream stream) => throw new InvalidOperationException("the context was not passed");

        public DecodedImage Decode(Stream stream, DecodeContext context)
        {
            Requested.Enqueue(context.BitDepth);
            Spaces.Enqueue(context.ColorSpace);
            int now = Interlocked.Increment(ref _running), most;
            while (now > (most = Volatile.Read(ref _mostAtOnce)) && Interlocked.CompareExchange(ref _mostAtOnce, now, most) != most) { }
            try
            {
                // A barrier for one throws when two come at once.
                if (meet > 1 && !_meeting.SignalAndWait(TimeSpan.FromSeconds(10))) throw new InvalidOperationException("too few conversions at once");
                DecodedImage image = Math.Min(depth, context.BitDepth) == 16 ? new(1, 1, new ushort[3]) : new(1, 1, new byte[3]);
                return image with { ColorSpace = space ?? context.ColorSpace ?? RgbColorSpace.Srgb };
            }
            finally { Interlocked.Decrement(ref _running); }
        }
    }

    /// <summary>Decodes any file, which holds as many images as its first byte says. The first sample of each is its number.</summary>
    private sealed class Several : IMultiImageDecoder
    {
        public readonly List<DecodeContext> Contexts = [];
        public string Name => "Several";
        public bool CanDecode(string path) => true;
        public bool CanDecode(ReadOnlySpan<byte> header) => false;
        public DecodedImage Decode(Stream stream) => new(1, 1, new byte[3]);

        public int DecodeAll(Stream stream, DecodeContext context, Action<int, int, DecodedImage> onImage)
        {
            Contexts.Add(context);
            int count = stream.ReadByte();
            for (int i = 1; i <= count; i++)
            {
                DecodedImage image = context.BitDepth == 16 ? new(1, 1, new ushort[] { (ushort)i, 0, 0 }) : new(1, 1, [(byte)i, 0, 0]);
                onImage(i, count, image with { ColorSpace = context.ColorSpace ?? RgbColorSpace.Srgb });
            }

            return count;
        }
    }

    private sealed class Failing(Exception failure) : IImageDecoder
    {
        public string Name => "Failing";
        public bool CanDecode(string path) => path.EndsWith(".src");
        public bool CanDecode(ReadOnlySpan<byte> header) => false;
        public DecodedImage Decode(Stream stream) => throw failure;
        public DecodedImage Decode(Stream stream, DecodeContext context) => throw failure;
    }

    /// <summary>Writes the depth of the image it is given as its only byte.</summary>
    private sealed class Encoder(string format, int maxBitDepth) : IImageEncoder
    {
        public string Name => format;
        public int MaxBitDepth => maxBitDepth;
        public bool CanEncode(string f) => f.Equals(format, StringComparison.OrdinalIgnoreCase);
        public byte[] Encode(DecodedImage image, EncodeOptions options) => [(byte)image.BitDepth];
    }

    /// <summary>Cannot encode an image whose first sample is 2, so the second image of a file.</summary>
    private sealed class RefusingEncoder : IImageEncoder
    {
        public string Name => "refusing";
        public bool CanEncode(string f) => f == "refusing";
        public byte[] Encode(DecodedImage image, EncodeOptions options) =>
            image.Pixels[0] == 2 ? throw new IOException("bad luck") : [image.Pixels[0]];
    }

    /// <summary>A stand-in for the GPU.</summary>
    private sealed class Device : IRenderBackend
    {
        public int Renders;
        public int Renders16;
        public string Name => "Fake";
        public bool CanRender(PreparedNegative n, RenderSettings s) => true;

        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s)
        {
            Renders++;
            return DngRenderer.RenderRgb8(n, s);
        }

        public ushort[] RenderRgb16(PreparedNegative n, RenderSettings s)
        {
            Renders16++;
            return DngRenderer.RenderRgb16(n, s);
        }

        public SimpleImage RenderLinear(PreparedNegative n, RenderSettings s) => DngRenderer.RenderLinear(n, s);
    }

    private Decoder Use(int depth = 16, int meet = 1, RgbColorSpace? space = null)
    {
        var decoder = new Decoder(depth, meet, space);
        _decoders.Register(decoder);
        return decoder;
    }

    private string At(string name) => Path.Combine(_dir, name);

    private void Inputs(int count)
    {
        for (int i = 0; i < count; i++) File.WriteAllBytes(At($"{i}.src"), [1]);
    }

    private Task<int> Run(params string[] args) => Program.RunAsync(args, _decoders, _encoders, renderWarmUp: TimeSpan.Zero);

    [Fact]
    public async Task Version_PrintsNameAndVersion()
    {
        string version = typeof(Program).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];

        Assert.Equal(0, await Run("--version"));
        Assert.Equal($"mige {version}{Environment.NewLine}", _stdout.ToString());
        Assert.Empty(_stderr.ToString());
    }

    private static byte[] SmallDng() =>
        SyntheticDng.LinearRaw(8, 8, [.. Enumerable.Range(0, 8 * 8 * 3).Select(i => (ushort)(i * 300))]);

    // The usage text also holds option names, so only whole lines are looked for.
    private string[] Lines(string start) =>
        [.. _stderr.ToString().Split(['\r', '\n']).Where(l => l.StartsWith(start, StringComparison.Ordinal))];

    [Theory]
    [InlineData(8)]
    [InlineData(8, "--bit-depth", "8")]
    [InlineData(16, "--bit-depth", "16")]
    public async Task A_single_file_is_converted_at_the_depth_asked_for(int expected, params string[] option)
    {
        var decoder = Use();
        Inputs(1);

        Assert.Equal(0, await Run([At("0.src"), At("0.png"), .. option]));

        Assert.Equal([expected], decoder.Requested);
        Assert.Equal([(byte)expected], File.ReadAllBytes(At("0.png")));
        Assert.Empty(_stderr.ToString());
    }

    public static TheoryData<Exception> FailedConversions =>
    [
        new AvifNotAvailableException("no tool"), new HeifNotAvailableException("no tool"), new JpegliNotAvailableException("no tool"),
        new JpegXlNotAvailableException("no tool"), new LibRawNotAvailableException("no tool"), new OutOfMemoryException("no memory"),
    ];

    [Theory]
    [MemberData(nameof(FailedConversions))]
    public async Task A_failed_single_conversion_is_one_error_line(Exception failure)
    {
        _decoders.Register(new Failing(failure));
        Inputs(1);

        Assert.Equal(1, await Run(At("0.src"), At("0.png")));

        Assert.Equal($"error: {failure.Message}{Environment.NewLine}", _stderr.ToString());
        Assert.Empty(_stdout.ToString());
    }

    // Memory can run out on several threads of a parallel loop, and in a loop within a loop.
    [Fact]
    public async Task Out_of_memory_in_a_parallel_loop_is_one_error_line()
    {
        _decoders.Register(new Failing(new AggregateException(
            new OutOfMemoryException("no memory"), new AggregateException(new OutOfMemoryException("none here either")))));
        Inputs(1);

        Assert.Equal(1, await Run(At("0.src"), At("0.png")));

        Assert.Equal($"error: no memory{Environment.NewLine}", _stderr.ToString());
        Assert.Empty(_stdout.ToString());
    }

    public static TheoryData<AggregateException, string> MixedParallelFailures => new()
    {
        {
            new(new OutOfMemoryException("no memory"), new InvalidOperationException("a bug")),
            "error: no memory (also failed: InvalidOperationException: a bug)"
        },
        // Out of memory last and deep down, the same failure twice, and messages of several lines.
        {
            new(new IOException("disk\r\nfull"),
                new AggregateException(new InvalidOperationException("a bug"), new InvalidOperationException("a bug")),
                new AggregateException(new AggregateException(new OutOfMemoryException("no\nmemory"), new OutOfMemoryException("more")))),
            "error: no memory (also failed: IOException: disk full; InvalidOperationException: a bug)"
        },
    };

    // The other failures are named, so that a bug is not hidden.
    [Theory]
    [MemberData(nameof(MixedParallelFailures))]
    public async Task Out_of_memory_with_other_failures_is_one_error_line(AggregateException failure, string line)
    {
        _decoders.Register(new Failing(failure));
        Inputs(1);

        Assert.Equal(1, await Run(At("0.src"), At("0.png")));

        Assert.Equal(line + Environment.NewLine, _stderr.ToString());
        Assert.Empty(_stdout.ToString());
    }

    public static TheoryData<AggregateException> OtherParallelFailures =>
    [
        new AggregateException(new InvalidOperationException("a bug")),
        new AggregateException(),
    ];

    [Theory]
    [MemberData(nameof(OtherParallelFailures))]
    public async Task Another_failure_in_a_parallel_loop_is_not_hidden(AggregateException failure)
    {
        _decoders.Register(new Failing(failure));
        Inputs(1);

        Assert.Same(failure, await Assert.ThrowsAsync<AggregateException>(() => Run(At("0.src"), At("0.png"))));
    }

    [Fact]
    public async Task A_programming_error_is_not_hidden()
    {
        _decoders.Register(new Failing(new InvalidOperationException("a bug")));
        Inputs(1);
        await Assert.ThrowsAsync<InvalidOperationException>(() => Run(At("0.src"), At("0.png")));
    }

    [Theory]
    [InlineData(8)]
    [InlineData(16, "--bit-depth", "16")]
    public async Task A_batch_is_converted_at_the_depth_asked_for(int expected, params string[] option)
    {
        var decoder = Use();
        Inputs(3);

        Assert.Equal(0, await Run([At("*.src"), "--format", "png", "--jobs", "1", .. option]));

        Assert.Equal([expected, expected, expected], decoder.Requested);
        Assert.Empty(_stderr.ToString());
    }

    [Theory]
    [InlineData(2)]
    [InlineData(1, "--jobs", "1")]
    [InlineData(3, "--jobs", "3")]
    public async Task A_batch_converts_as_many_files_at_once_as_asked_for(int expected, params string[] option)
    {
        var decoder = Use(meet: expected);
        Inputs(6);

        Assert.Equal(0, await Run([At("*.src"), "--format", "png", .. option]));

        Assert.Equal(expected, decoder.MostAtOnce);
        Assert.Equal(6, decoder.Requested.Count);
    }

    [Theory]
    [InlineData("0.src", "0.jpg")]
    [InlineData("0.src", "0.png", "--format", "JPG")]
    [InlineData("*.src", "--format", "jpg")]
    public async Task Sixteen_bits_to_an_8_bit_format_is_a_usage_error(string input, params string[] rest)
    {
        var decoder = Use();
        Inputs(2);
        if (!rest[0].StartsWith('-')) rest[0] = At(rest[0]);

        Assert.Equal(2, await Run(["--bit-depth", "16", At(input), .. rest]));

        // The formats named are those of this test's registry.
        Assert.Equal(["error: --bit-depth 16 needs a format that holds more than 8 bits (png, avif), not jpg"], Lines("error:"));
        Assert.NotEmpty(Lines("usage:"));
        Assert.Empty(decoder.Requested);
        Assert.Equal(2, Directory.GetFiles(_dir).Length);
    }

    [Fact]
    public async Task A_bad_depth_is_a_usage_error()
    {
        Assert.Equal(2, await Run("0.src", "0.png", "--bit-depth", "12"));
        Assert.Equal(["error: --bit-depth requires 8 or 16, e.g. --bit-depth 16"], Lines("error:"));
        Assert.NotEmpty(Lines("usage:"));
    }

    [Fact]
    public async Task The_avif_limit_is_noted_once_per_run()
    {
        Use();
        Inputs(3);

        Assert.Equal(0, await Run(At("0.src"), At("single.avif"), "--bit-depth", "16"));
        Assert.Equal([AvifNote], Lines("note:"));

        Assert.Equal(0, await Run(At("*.src"), "--format", "avif", "--bit-depth", "16"));
        Assert.Equal([AvifNote, AvifNote], Lines("note:"));
    }

    [Fact]
    public async Task An_8_bit_source_is_noted_in_every_mode()
    {
        Use(depth: 8);
        Inputs(1);
        const string note = "note: 0.src: decoded at 8 bits, so the output is 8-bit";

        Assert.Equal(0, await Run(At("0.src"), At("single.png"), "--bit-depth", "16"));
        Assert.Equal([note], Lines("note:"));

        Assert.Equal(0, await Run(At("*.src"), "--format", "png", "--bit-depth", "16"));
        Assert.Equal([note, note], Lines("note:"));

        // Both deep formats decode the file, but one note tells it.
        Assert.Equal(0, await Run("benchmark", At("0.src"), "--output-dir", At("bench"), "--bit-depth", "16"));
        Assert.Equal(3, Lines(note).Length);
    }

    [Fact]
    public async Task A_benchmark_converts_each_format_as_deep_as_it_goes()
    {
        var decoder = Use();
        Inputs(2);

        Assert.Equal(0, await Run("benchmark", At("*.src"), "--output-dir", At("bench"), "--bit-depth", "16"));

        Assert.Equal([8, 16, 8, 16, 8, 16, 8, 16], decoder.Requested); // jpg, png, webp, avif of each input
        Assert.Equal(["note: benchmarked at 8 bits, the most they hold: jpg, webp", AvifNote], Lines("note:"));
    }

    [Fact]
    public async Task A_benchmark_uses_8_bits_by_default()
    {
        var decoder = Use();
        Inputs(1);

        Assert.Equal(0, await Run("benchmark", At("0.src"), "--output-dir", At("bench")));

        Assert.Equal([8, 8, 8, 8], decoder.Requested);
        Assert.Empty(_stderr.ToString());
    }

    /// <summary>The cells of the benchmark's first table, without the size and time.</summary>
    private string[][] Table(int dropped = 2) =>
        [.. _stdout.ToString().Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).SkipWhile(l => !l.Contains("File Type")).TakeWhile(l => l.Contains('|') || l.Contains("-+-"))
            .Where(l => l.Contains('|')).Select(l => l.Split('|').Select(c => c.Trim()).SkipLast(dropped).ToArray())];

    [Theory]
    [InlineData(16, "16", "12")]
    [InlineData(8, "8", "8")]
    public async Task A_16_bit_benchmark_shows_the_depth_written(int sourceDepth, string png, string avif)
    {
        Use(sourceDepth);
        Inputs(1);

        Assert.Equal(0, await Run("benchmark", At("0.src"), "--output-dir", At("bench"), "--bit-depth", "16"));

        Assert.Equal([["File Type", "Bits"], ["jpg", "8"], ["png", png], ["webp", "8"], ["avif", avif]], Table());
        Assert.DoesNotContain("bit depths", _stdout.ToString()); // no input is a DNG
    }

    [Fact]
    public async Task A_16_bit_benchmark_of_several_inputs_shows_the_depth_too()
    {
        Use();
        Inputs(1);
        File.WriteAllBytes(At("bad.xyz"), [1]); // nothing decodes it

        Assert.Equal(1, await Run("benchmark", At("0.src"), At("bad.xyz"), "--output-dir", At("bench"), "--bit-depth", "16"));

        var table = Table();
        Assert.Equal(["Input", "File Type", "Bits"], table[0]);
        Assert.Equal(["0.src", "png", "16"], table[2]);
        Assert.Equal(["bad.xyz", "png", "-"], table[6]);
    }

    [Fact]
    public async Task The_8_bit_benchmark_table_has_no_depth()
    {
        Use();
        Inputs(1);

        Assert.Equal(0, await Run("benchmark", At("0.src"), "--output-dir", At("bench")));

        Assert.Equal(["File Type", "File Size", "Processing Time"], Table(dropped: 0)[0]);
        Assert.DoesNotContain("bit depths", _stdout.ToString());
    }

    [Fact]
    public async Task A_benchmark_notes_files_of_the_same_name_separately()
    {
        Use(depth: 8);
        foreach (string folder in new[] { "a", "b" })
        {
            Directory.CreateDirectory(At(folder));
            File.WriteAllBytes(Path.Combine(At(folder), "same.src"), [1]);
        }

        Assert.Equal(0, await Run("benchmark", Path.Combine(At("a"), "same.src"), Path.Combine(At("b"), "same.src"),
            "--output-dir", At("bench"), "--bit-depth", "16"));

        Assert.Equal(2, Lines("note: same.src: decoded at 8 bits").Length);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_dng_renders_on_the_device_at_the_depth_asked_for(bool sixteen)
    {
        var device = new Device();
        _decoders.Register(new DngImageDecoder(device));
        File.WriteAllBytes(At("a.dng"), SmallDng());

        string[] option = sixteen ? ["--bit-depth", "16"] : [];
        Assert.Equal(0, await Run([At("a.dng"), At("a.png"), .. option]));

        Assert.Equal([sixteen ? (byte)16 : (byte)8], File.ReadAllBytes(At("a.png")));
        Assert.Equal(sixteen ? (0, 1) : (1, 0), (device.Renders, device.Renders16));
    }

    [Fact]
    public void Gpu_off_leaves_16_bit_renders_to_the_cpu()
    {
        string[] args = ["--gpu", "off", "a.dng", "a.png", "--bit-depth", "16"];
        Assert.True(GpuOption.TryExtract(ref args, out var backend, out _));
        Assert.Null(backend); // so Main makes no GPU backend
        Program.RegisterBuiltIns(_decoders, new EncoderRegistry(), null, DngDecodeOptions.Default);

        var decoder = Assert.Single(_decoders.Decoders.OfType<DngImageDecoder>());

        Assert.Null(decoder.RenderBackend);
        Assert.Equal(16, decoder.Decode(new MemoryStream(SmallDng()), new DecodeContext("a.dng", 16)).BitDepth);
        Assert.Empty(_stderr.ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_benchmark_times_the_render_at_the_depth_asked_for(bool sixteen)
    {
        var device = new Device();
        _decoders.Register(new DngImageDecoder(device));
        File.WriteAllBytes(At("a.dng"), SmallDng());

        string[] option = sixteen ? ["--bit-depth", "16"] : [];
        Assert.Equal(0, await Run(["benchmark", At("a.dng"), "--output-dir", At("bench"), .. option]));

        string text = _stdout.ToString();
        Assert.DoesNotContain("8-bit only", text);
        Assert.DoesNotContain("bit depths", text);
        Assert.Equal(sixteen, text.Contains("DNG colour render only at 16 bits (no decode"));
        Assert.Equal(!sixteen, text.Contains("DNG colour render only (no decode"));
        // Two of the four formats hold more than 8 bits; the timed renders are all at the depth asked for.
        const int timed = 1 + RenderBenchmark.Repeats;
        Assert.Equal(sixteen ? (2, 2 + timed) : (4 + timed, 0), (device.Renders, device.Renders16));
    }

    /// <summary>Registers <see cref="Several"/> and writes an input for each name, with that many images.</summary>
    private Several UseSeveral(params (string Name, byte Images)[] inputs)
    {
        var decoder = new Several();
        _decoders.Register(decoder);
        foreach (var (name, images) in inputs) File.WriteAllBytes(At(name), [images]);
        return decoder;
    }

    private string[] Files() => [.. Directory.GetFiles(_dir).Select(path => Path.GetFileName(path)!).Order(StringComparer.Ordinal)];

    [Theory]
    [InlineData(8, "IN", "OUT", "--all-images")]
    [InlineData(8, "--all-images", "IN", "OUT")]
    [InlineData(8, "--all-images", "IN", "OUT", "--all-images")]
    [InlineData(16, "IN", "--all-images", "OUT", "--bit-depth", "16")]
    public async Task All_images_of_a_single_file_are_written(int depth, params string[] args)
    {
        UseSeveral(("a.src", 2));
        File.WriteAllText(At("out-1.png"), "an existing file is overwritten");

        Assert.Equal(0, await Run([.. args.Select(arg => arg switch { "IN" => At("a.src"), "OUT" => At("out.png"), _ => arg })]));

        Assert.Equal($"wrote {At("out-1.png")}{Environment.NewLine}wrote {At("out-2.png")}{Environment.NewLine}", _stdout.ToString());
        Assert.Equal($"note: a.src: 2 images written{Environment.NewLine}", _stderr.ToString());
        Assert.Equal(["a.src", "out-1.png", "out-2.png"], Files());
        Assert.Equal([(byte)depth], File.ReadAllBytes(At("out-1.png")));
    }

    [Theory]
    [InlineData(2)]
    [InlineData(1, "--all-images")]
    public async Task One_image_is_written_without_the_option_or_when_there_is_only_one(byte images, params string[] option)
    {
        UseSeveral(("a.src", images));

        Assert.Equal(0, await Run([At("a.src"), At("out.png"), .. option]));

        Assert.Equal($"wrote {At("out.png")}{Environment.NewLine}", _stdout.ToString());
        Assert.Empty(_stderr.ToString());
        Assert.Equal(["a.src", "out.png"], Files());
    }

    [Theory]
    [InlineData("1")]
    [InlineData("3")]
    public async Task A_batch_writes_all_images_but_never_over_another_output(string jobs)
    {
        UseSeveral(("a.src", 2), ("a-1.src", 1), ("b.src", 2));

        Assert.Equal(1, await Run(At("*.src"), "--format", "png", "--all-images", "--jobs", jobs));

        Assert.Equal([$"error: a.src: '{At("a-1.png")}' already exists or belongs to another file of this run, so nothing was written."],
            Lines("error:"));
        Assert.Equal(["note: b.src: 2 images written"], Lines("note:"));
        Assert.Contains("converted 2/3 file(s)", _stdout.ToString());
        Assert.Equal(["a-1.png", "a-1.src", "a.src", "b-1.png", "b-2.png", "b.src"], Files());
    }

    [Fact]
    public async Task A_batch_of_all_images_keeps_existing_files()
    {
        UseSeveral(("a.src", 2), ("b.src", 2));
        File.WriteAllText(At("a-1.png"), "mine");

        Assert.Equal(1, await Run(At("*.src"), "--format", "png", "--all-images"));

        Assert.Equal("mine", File.ReadAllText(At("a-1.png")));
        Assert.StartsWith($"error: a.src: '{At("a-1.png")}' already exists", Assert.Single(Lines("error:")));
        Assert.Equal(["a-1.png", "a.src", "b-1.png", "b-2.png", "b.src"], Files());
    }

    [Fact]
    public async Task A_batch_of_all_images_keeps_its_inputs()
    {
        UseSeveral(("a.src", 2), ("a-1.png", 1));

        Assert.Equal(1, await Run(At("*.*"), "--format", "png", "--all-images"));

        Assert.Equal([1], File.ReadAllBytes(At("a-1.png")));
        Assert.StartsWith($"error: a.src: '{At("a-1.png")}' already exists", Assert.Single(Lines("error:")));
        Assert.Equal(["a-1-m.png", "a-1.png", "a.src"], Files());
    }

    [Fact]
    public async Task In_a_batch_the_m_of_a_taken_name_comes_before_the_number()
    {
        UseSeveral(("p.src", 2));
        File.WriteAllText(At("p.png"), "mine");

        Assert.Equal(0, await Run(At("*.src"), "--format", "png", "--all-images"));

        Assert.Equal("mine", File.ReadAllText(At("p.png")));
        Assert.Equal(["p-m-1.png", "p-m-2.png", "p.png", "p.src"], Files());
    }

    [Fact]
    public async Task A_batch_input_that_fails_part_way_is_one_failure()
    {
        _encoders.Register(new RefusingEncoder());
        UseSeveral(("a.src", 2), ("b.src", 1), ("c.src", 1));

        Assert.Equal(1, await Run(At("*.src"), "--format", "refusing", "--all-images"));

        Assert.Equal(["error: a.src: Image 2 of 2 could not be converted, and only the 1 before it was written: bad luck"], Lines("error:"));
        Assert.Empty(Lines("note:"));
        Assert.Contains("converted 2/3 file(s)", _stdout.ToString());
        Assert.Contains(", 1 failed", _stdout.ToString());
        Assert.Equal(["a-1.refusing", "a.src", "b.refusing", "b.src", "c.refusing", "c.src"], Files());
    }

    [Fact]
    public async Task All_images_in_a_benchmark_is_a_usage_error()
    {
        UseSeveral(("a.src", 2));

        Assert.Equal(2, await Run("benchmark", At("a.src"), "--output-dir", At("bench"), "--all-images"));

        Assert.Equal(["error: --all-images does not apply to benchmark"], Lines("error:"));
        Assert.NotEmpty(Lines("usage:"));
        Assert.False(Directory.Exists(At("bench")));
    }

    [Fact]
    public async Task The_note_about_a_heic_with_several_images_is_printed()
    {
        Program.RegisterBuiltIns(_decoders, _encoders, null, DngDecodeOptions.Default);
        File.WriteAllBytes(At("photo.heic"), HeifBoxes.File(2, false, BoxSize.Bits32, new(1, 10), new(2, 20)));
        using var tool = new WorkingTool("images");

        Assert.Equal(0, await Run(At("photo.heic"), At("photo.png")));

        Assert.Equal(["note: Heif decoder: photo.heic: the file holds 2 images; converted the main one"], Lines("note:"));
    }

    [Fact]
    public async Task The_note_about_a_colour_profile_that_cannot_be_used_is_printed()
    {
        Program.RegisterBuiltIns(_decoders, _encoders, null, DngDecodeOptions.Default);
        byte[] jpeg = Codecs.OrientedImages.Encode(4, 4, SkiaSharp.SKEncodedImageFormat.Jpeg);
        File.WriteAllBytes(At("photo.jpg"), [.. jpeg[..2], 0xFF, 0xE2, 0, 20, .. "ICC_PROFILE\0"u8, 1, 1, 1, 2, 3, 4, .. jpeg[2..]]);

        Assert.Equal(0, await Run(At("photo.jpg"), At("photo.png")));

        Assert.StartsWith("note: Common decoder: photo.jpg: colour profile not used: it is damaged", Assert.Single(Lines("note:")));
    }

    private const string BandingNote =
        "note: ProPhoto RGB at 8 bits per channel can show bands in smooth areas; for a source with more than 8 bits, use --bit-depth 16 (png, avif)";

    public static TheoryData<RgbColorSpace?, string[]> ColorSpaces => new()
    {
        { RgbColorSpace.Srgb, [] },
        { RgbColorSpace.Srgb, ["--color-space", "srgb"] },
        { RgbColorSpace.DisplayP3, ["--color-space", "p3"] },
        { RgbColorSpace.AdobeRgb, ["--color-space", "AdobeRGB"] },
        { RgbColorSpace.ProPhotoRgb, ["--color-space", "prophoto", "--bit-depth", "16"] },
        { RgbColorSpace.Rec2020, ["--color-space", "rec2020", "--bit-depth", "16"] },
        { null, ["--color-space", "source"] },
    };

    [Theory]
    [MemberData(nameof(ColorSpaces))]
    public async Task Files_are_converted_to_the_colour_space_asked_for(RgbColorSpace? expected, string[] option)
    {
        var decoder = Use();
        Inputs(2);

        Assert.Equal(0, await Run([At("0.src"), At("single.png"), .. option]));
        Assert.Equal(0, await Run([At("*.src"), "--format", "png", .. option]));

        Assert.Equal([expected, expected, expected], decoder.Spaces);
        Assert.Empty(_stderr.ToString());
    }

    [Theory]
    [MemberData(nameof(ColorSpaces))]
    public async Task A_benchmark_converts_every_format_to_the_colour_space_asked_for(RgbColorSpace? expected, string[] option)
    {
        var decoder = Use();
        Inputs(1);

        Assert.Equal(0, await Run(["benchmark", At("0.src"), "--output-dir", At("bench"), .. option]));

        Assert.Equal([expected, expected, expected, expected], decoder.Spaces);
        Assert.DoesNotContain(Lines("note:"), note => note.Contains("RGB") || note.Contains("Rec"));
    }

    [Fact]
    public async Task All_images_are_converted_to_the_colour_space_and_depth_asked_for()
    {
        var decoder = UseSeveral(("a.src", 2));

        Assert.Equal(0, await Run("--color-space", "rec2020", At("a.src"), "--all-images", At("out.png"), "--bit-depth", "16"));

        DecodeContext context = Assert.Single(decoder.Contexts);
        Assert.Equal((RgbColorSpace.Rec2020, 16), (context.ColorSpace, context.BitDepth));
        Assert.Equal(["note: a.src: 2 images written"], Lines("note:"));
        Assert.Equal(["a.src", "out-1.png", "out-2.png"], Files());
    }

    [Theory]
    [InlineData("--color-space requires srgb, p3, adobergb, prophoto, rec2020 or source, e.g. --color-space p3", "--color-space", "cmyk")]
    [InlineData("--color-space requires srgb, p3, adobergb, prophoto, rec2020 or source, e.g. --color-space p3", "--color-space")]
    [InlineData("--color-space can be given only once", "--color-space", "p3", "--color-space", "p3")]
    public async Task A_bad_colour_space_is_a_usage_error_in_every_mode(string error, params string[] option)
    {
        var decoder = Use();
        Inputs(1);

        Assert.Equal(2, await Run([At("0.src"), At("0.png"), .. option]));
        Assert.Equal(2, await Run([At("*.src"), "--format", "png", .. option]));
        Assert.Equal(2, await Run(["benchmark", At("0.src"), "--output-dir", At("bench"), .. option]));

        Assert.Equal(Enumerable.Repeat($"error: {error}", 3), Lines("error:"));
        Assert.Equal(3, Lines("usage:").Length);
        Assert.Empty(decoder.Requested);
        Assert.Equal(["0.src"], Files());
    }

    [Fact]
    public async Task Bands_are_noted_once_per_run()
    {
        Use();
        Inputs(3);

        Assert.Equal(0, await Run(At("0.src"), At("single.jpg"), "--color-space", "prophoto"));
        Assert.Equal([BandingNote], Lines("note:"));
        Assert.Equal(0, await Run(At("*.src"), "--format", "png", "--color-space", "prophoto"));
        Assert.Equal([BandingNote, BandingNote], Lines("note:"));
        Assert.Equal(0, await Run("benchmark", At("*.src"), "--output-dir", At("bench"), "--color-space", "prophoto"));
        Assert.Equal([BandingNote, BandingNote, BandingNote], Lines("note:"));
    }

    [Fact]
    public async Task A_decoder_that_gives_another_space_is_noted_in_every_mode()
    {
        Use(space: RgbColorSpace.Srgb);
        Inputs(1);
        const string note = "note: 0.src: not converted to Display P3, so the output is in sRGB";

        Assert.Equal(0, await Run(At("0.src"), At("single.png"), "--color-space", "p3"));
        Assert.Equal([note], Lines("note:"));
        Assert.Equal(0, await Run(At("*.src"), "--format", "png", "--color-space", "p3"));
        Assert.Equal([note, note], Lines("note:"));
        Assert.Equal(0, await Run("benchmark", At("0.src"), "--output-dir", At("bench"), "--color-space", "p3"));
        Assert.Equal([note, note, note], Lines("note:"));
        Assert.Equal(0, await Run(At("0.src"), At("single.png"), "--color-space", "source"));
        Assert.Equal(3, Lines("note:").Length);
    }

    [Theory]
    [InlineData("p3")]
    [InlineData("source")]
    public async Task A_profile_that_cannot_be_used_is_noted_once_with_another_colour_space(string space)
    {
        Program.RegisterBuiltIns(_decoders, _encoders, null, DngDecodeOptions.Default);
        byte[] jpeg = Codecs.OrientedImages.Encode(4, 4, SkiaSharp.SKEncodedImageFormat.Jpeg);
        File.WriteAllBytes(At("photo.jpg"), [.. jpeg[..2], 0xFF, 0xE2, 0, 20, .. "ICC_PROFILE\0"u8, 1, 1, 1, 2, 3, 4, .. jpeg[2..]]);

        Assert.Equal(0, await Run(At("photo.jpg"), At("photo.png"), "--color-space", space));

        Assert.StartsWith("note: Common decoder: photo.jpg: colour profile not used: it is damaged", Assert.Single(Lines("note:")));
    }

    // With the real codecs: a file that is in P3 and one without a profile, in one batch.
    [Theory]
    [InlineData("srgb", null, null)]
    [InlineData("p3", RgbColorSpace.DisplayP3, RgbColorSpace.DisplayP3)]
    [InlineData("source", RgbColorSpace.DisplayP3, null)]
    public async Task A_batch_of_different_spaces_gives_each_file_its_numbers_and_tag(string space, RgbColorSpace? tagged, RgbColorSpace? plain)
    {
        var encoders = new EncoderRegistry();
        encoders.Register(new Mige.Codecs.Common.PngImageEncoder());
        _decoders.Register(new Mige.Codecs.Common.CommonImageDecoder());
        Directory.CreateDirectory(At("in"));
        Directory.CreateDirectory(At("out"));
        var green = new DecodedImage(1, 1, [60, 160, 70]);
        var encoder = new Mige.Codecs.Common.PngImageEncoder();
        File.WriteAllBytes(Path.Combine(At("in"), "p3.png"), encoder.Encode(green with { ColorSpace = RgbColorSpace.DisplayP3 }, new EncodeOptions()));
        File.WriteAllBytes(Path.Combine(At("in"), "plain.png"), encoder.Encode(green, new EncodeOptions()));

        Assert.Equal(0, await Program.RunAsync(
            [Path.Combine(At("in"), "*.png"), At("out"), "--format", "png", "--color-space", space], _decoders, encoders));

        Assert.Empty(_stderr.ToString());
        AssertGreen("p3.png", tagged, tagged is null ? [0, 163, 55] : [60, 160, 70]);
        AssertGreen("plain.png", plain, plain is null ? [60, 160, 70] : [89, 158, 81]);

        void AssertGreen(string name, RgbColorSpace? tag, byte[] numbers)
        {
            byte[] file = File.ReadAllBytes(Path.Combine(At("out"), name));
            Assert.Equal(tag is not null, file.AsSpan().IndexOf("iCCP"u8) >= 0);
            var image = new Mige.Codecs.Common.CommonImageDecoder().Decode(new MemoryStream(file), new DecodeContext(ColorSpace: null));
            Assert.Equal(tag ?? RgbColorSpace.Srgb, image.ColorSpace);
            for (int i = 0; i < 3; i++) Assert.InRange(image.Pixels[i], numbers[i] - 1, numbers[i] + 1);
        }
    }

    [Theory]
    [InlineData("p3", " in Display P3 (no decode")]
    [InlineData("adobergb", " in Adobe RGB (no decode")]
    [InlineData("source", " only (no decode")]
    public async Task A_benchmark_says_the_space_of_the_render_it_times(string space, string text)
    {
        _decoders.Register(new DngImageDecoder());
        File.WriteAllBytes(At("a.dng"), SmallDng());

        Assert.Equal(0, await Run("benchmark", At("a.dng"), "--output-dir", At("bench"), "--color-space", space));

        Assert.Contains(text, _stdout.ToString());
        Assert.Empty(_stderr.ToString());
    }
}
