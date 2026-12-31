using System.Globalization;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using ILGPU.Runtime.OpenCL;
using Mige.Cli;
using Mige.Codecs.Common;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;
using Mige.Tests.Dng;
using Mige.Tests.Support;

namespace Mige.Tests.Cli;

/// <summary>The CPU and GPU colour-render times of benchmark mode.</summary>
public class RenderBenchmarkTests
{
    private const string Sample = "04_PGTM2_per_profile";
    private const int Renders = 1 + RenderBenchmark.Repeats;
    private static readonly RenderSettings Settings = new();

    private static PreparedNegative Negative(DngCameraProfile? profile = null) => new()
    {
        Stage3 = new SimpleImage(new DngRect(0, 0, 8, 8), 3, PixelType.Float32),
        Shared = new DngShared(),
        UncroppedBounds = new DngRect(0, 0, 8, 8),
        Profile = profile,
    };

    private sealed class FakeDevice(bool canRender = true, Action<int>? onRender = null) : IRenderBackend
    {
        public readonly List<RenderSettings> Seen = [];
        public readonly List<PreparedNegative> Negatives = [];
        public int Renders16;
        public string Name => "Fake";
        public bool CanRender(PreparedNegative n, RenderSettings s) => canRender;

        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s) => Render<byte>(n, s);

        public ushort[] RenderRgb16(PreparedNegative n, RenderSettings s)
        {
            Renders16++;
            return Render<ushort>(n, s);
        }

        public SimpleImage RenderLinear(PreparedNegative n, RenderSettings s) => throw new InvalidOperationException("rendered as linear");

        private T[] Render<T>(PreparedNegative n, RenderSettings s)
        {
            Seen.Add(s);
            Negatives.Add(n);
            onRender?.Invoke(Seen.Count);
            return new T[n.Stage3.Bounds.W * n.Stage3.Bounds.H * 3];
        }

        public GpuDngRenderBackend Backend() => new(() => new GpuSession(this, "Fake: device", "Fake device", () => { }), null);
    }

    private static DecoderRegistry Registry(params IImageDecoder[] decoders)
    {
        var registry = new DecoderRegistry();
        foreach (var decoder in decoders) registry.Register(decoder);
        return registry;
    }

    private static TimeSpan Ms(double ms) => TimeSpan.FromMilliseconds(ms);

    [Fact]
    public void Median_is_the_middle_time()
    {
        Assert.Equal(Ms(20), RenderBenchmark.Median([Ms(900), Ms(10), Ms(20)]));
    }

    [Fact]
    public void Speed_up_is_cpu_time_over_gpu_time_and_needs_both()
    {
        Assert.Equal(2.5, new RenderTimes(Ms(1000), Ms(400)).SpeedUp);
        Assert.Equal(0.5, new RenderTimes(Ms(10), Ms(20)).SpeedUp);
        Assert.Null(new RenderTimes(Ms(10), null, "x").SpeedUp);
        Assert.Null(new RenderTimes(null, Ms(10)).SpeedUp);
        Assert.Null(new RenderTimes(Ms(10), TimeSpan.Zero).SpeedUp);
    }

    [Fact]
    public void Rows_show_times_speed_up_or_a_dash_with_the_reason()
    {
        var culture = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        try
        {
            Assert.Equal(RenderBenchmark.Headers.Length, RenderBenchmark.Row("a.dng", new RenderTimes(null, null)).Length);
            Assert.Equal(["a.dng", "1.70 s", "800 ms", "2.1x"], RenderBenchmark.Row("a.dng", new RenderTimes(Ms(1700), Ms(800))));
            Assert.Equal(["a.dng", "12 ms", "24 ms", "0.5x"], RenderBenchmark.Row("a.dng", new RenderTimes(Ms(12), Ms(24))));
            Assert.Equal(["a.dng", "12 ms", "- (HDR profile)", "-"], RenderBenchmark.Row("a.dng", new RenderTimes(Ms(12), null, "HDR profile")));
            Assert.Equal(["a.dng", "- (failed)", "24 ms", "-"], RenderBenchmark.Row("a.dng", new RenderTimes(null, Ms(24), null, "failed")));
            Assert.Equal(["a.png", "-", "- (not a DNG)", "-"], RenderBenchmark.Row("a.png", new RenderTimes(null, null, "not a DNG")));
        }
        finally
        {
            CultureInfo.CurrentCulture = culture;
        }
    }

    [Fact]
    public void Gpu_is_warmed_up_before_it_is_timed()
    {
        var device = new FakeDevice(onRender: call => { if (call == 1) Thread.Sleep(1000); });
        using var gpu = device.Backend();
        var times = RenderBenchmark.Measure(Negative(), Settings, gpu, Assert.Fail, TimeSpan.Zero);

        Assert.Equal(Renders, device.Seen.Count);
        Assert.InRange(times.Gpu!.Value, TimeSpan.Zero, Ms(500));
        Assert.NotNull(times.Cpu);
        Assert.Null(times.GpuReason);
    }

    [Fact]
    public void Warm_up_lasts_a_minimum_time()
    {
        var device = new FakeDevice(onRender: _ => Thread.Sleep(20));
        using var gpu = device.Backend();
        RenderBenchmark.Measure(Negative(), Settings, gpu, Assert.Fail, Ms(300));
        Assert.True(device.Seen.Count >= Renders + 2, $"{device.Seen.Count} renders"); // one warm-up render would give Renders
    }

    [Fact]
    public void Gpu_time_is_kept_when_the_cpu_render_fails()
    {
        var device = new FakeDevice();
        using var gpu = device.Backend();
        var notes = new List<string>();
        // dngSharp's CPU render refuses 8-bit output without tone mapping; the fake device does not.
        var times = RenderBenchmark.Measure(Negative(), Settings with { ToneMapToSdr = false }, gpu, notes.Add, TimeSpan.Zero);

        Assert.NotNull(times.Gpu);
        Assert.Equal((null, "failed"), (times.Cpu, times.CpuReason));
        Assert.Null(times.GpuReason);
        Assert.Contains("CPU render", Assert.Single(notes));
    }

    [Fact]
    public void Table_is_left_out_when_no_input_is_a_dng()
    {
        var png = ("a.png", new RenderTimes(null, null, RenderBenchmark.NotADng));
        Assert.Empty(RenderBenchmark.Rows([png, png]));
        Assert.Equal(2, RenderBenchmark.Rows([png, ("a.dng", new RenderTimes(null, null, "unreadable"))]).Count);
    }

    [Fact]
    public void Gpu_off_times_the_cpu_only()
    {
        var times = RenderBenchmark.Measure(Negative(), Settings, null, Assert.Fail, TimeSpan.Zero);
        Assert.NotNull(times.Cpu);
        Assert.Equal((null, "GPU off"), (times.Gpu, times.GpuReason));
    }

    [Theory]
    [InlineData(8, 0)]
    [InlineData(16, Renders)]
    public void Gpu_column_times_the_render_of_the_depth(int bitDepth, int renders16)
    {
        var device = new FakeDevice();
        using var gpu = device.Backend();

        var times = RenderBenchmark.Measure(Negative(), Settings, gpu, Assert.Fail, TimeSpan.Zero, bitDepth);

        Assert.NotNull(times.Cpu);
        Assert.NotNull(times.Gpu);
        Assert.Null(times.GpuReason);
        Assert.Equal((Renders, renders16), (device.Seen.Count, device.Renders16));
        Assert.Equal("GPU off", RenderBenchmark.Measure(Negative(), Settings, null, Assert.Fail, TimeSpan.Zero, bitDepth).GpuReason);
    }

    [Theory]
    [InlineData(8, "RenderRgb8")]
    [InlineData(16, "RenderRgb16")]
    public void Cpu_column_times_the_render_of_the_depth(int bitDepth, string render)
    {
        // Without tone mapping either render fails, with a message that names it.
        var notes = new List<string>();
        RenderBenchmark.Measure(Negative(), Settings with { ToneMapToSdr = false }, null, notes.Add, TimeSpan.Zero, bitDepth);
        Assert.Contains($"{render} requires", Assert.Single(notes));
    }

    public static TheoryData<RgbColorSpace, int, bool, bool> TimedRenders
    {
        get
        {
            var data = new TheoryData<RgbColorSpace, int, bool, bool>();
            foreach (RgbColorSpace space in Enum.GetValues<RgbColorSpace>())
            foreach (int bitDepth in new[] { 8, 16 })
            {
                data.Add(space, bitDepth, false, false);
                data.Add(space, bitDepth, false, true);
                data.Add(space, bitDepth, true, false); // HDR profile, CPU only
            }

            return data;
        }
    }

    // What is timed is what a conversion does: the curve of the space and the roll-off of an HDR profile too.
    [Theory]
    [MemberData(nameof(TimedRenders))]
    public void The_timed_render_gives_the_pixels_of_a_conversion(RgbColorSpace space, int bitDepth, bool hdr, bool gpu)
    {
        ushort[] samples = [.. Enumerable.Range(0, 16 * 8 * 3).Select(i => (ushort)(i * 170))];
        var negative = DngDevelop.Prepare(new MemoryStream(SyntheticDng.LinearRaw(16, 8, samples, hdrStops: hdr ? 2 : null)));
        var backend = gpu ? new CpuDevice() : null;
        var expected = DngDevelop.Render(negative, DevelopSettings.Empty, DngDecodeOptions.Default, null, _ => { }, bitDepth, space);
        var settings = DngDevelop.In(space, DngDevelop.Plan(negative, DevelopSettings.Empty, DngDecodeOptions.Default).Settings);

        Array pixels = RenderBenchmark.Render(negative, settings, backend, bitDepth, space);

        Assert.Equal(bitDepth == 16 ? expected.Pixels16 : (Array)expected.Pixels, pixels);
        Assert.Equal(gpu ? 1 : 0, backend?.Renders ?? 0);
    }

    /// <summary>A device that renders as the CPU does.</summary>
    private sealed class CpuDevice : IRenderBackend
    {
        public int Renders;
        public string Name => "Cpu";
        public bool CanRender(PreparedNegative n, RenderSettings s) => true;
        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s) { Renders++; return DngRenderer.RenderRgb8(n, s); }
        public ushort[] RenderRgb16(PreparedNegative n, RenderSettings s) { Renders++; return DngRenderer.RenderRgb16(n, s); }
        public SimpleImage RenderLinear(PreparedNegative n, RenderSettings s) { Renders++; return DngRenderer.RenderLinear(n, s); }
    }

    [Theory]
    [InlineData(RgbColorSpace.DisplayP3, 0)]
    [InlineData(RgbColorSpace.AdobeRgb, Renders)] // from 16 bits, for its curve
    public void Both_columns_time_the_colour_space(RgbColorSpace space, int renders16)
    {
        var device = new FakeDevice();
        using var gpu = device.Backend();

        var times = RenderBenchmark.Measure(Negative(), Settings, gpu, Assert.Fail, TimeSpan.Zero, 8, space);

        Assert.NotNull(times.SpeedUp);
        Assert.Equal((Renders, renders16), (device.Seen.Count, device.Renders16));
        Assert.All(device.Seen, seen => Assert.Equal(DngDevelop.In(space, Settings).ColorSpace, seen.ColorSpace));
    }

    [Fact]
    public void No_device_is_named()
    {
        using var gpu = new GpuDngRenderBackend(() => null, null);
        var times = RenderBenchmark.Measure(Negative(), Settings, gpu, Assert.Fail, TimeSpan.Zero);
        Assert.NotNull(times.Cpu);
        Assert.Equal((null, "no device"), (times.Gpu, times.GpuReason));
    }

    [Fact]
    public void Declined_and_hdr_renders_have_no_gpu_time()
    {
        var device = new FakeDevice(canRender: false);
        using var gpu = device.Backend();
        var hdr = new DngCameraProfile { DynamicRange = ProfileDynamicRange.HighDynamicRange };

        var declined = RenderBenchmark.Measure(Negative(), Settings, gpu, Assert.Fail, TimeSpan.Zero);
        Assert.Equal((null, "declined"), (declined.Gpu, declined.GpuReason));
        Assert.Equal("HDR profile", RenderBenchmark.Measure(Negative(hdr), Settings, gpu, Assert.Fail, TimeSpan.Zero).GpuReason);
        Assert.Empty(device.Seen);
    }

    [Fact]
    public void Hdr_render_is_not_timed_on_a_device_that_accepts_it()
    {
        var device = new FakeDevice(); // as dngSharp's GPU backend, which takes HDR profiles
        using var gpu = device.Backend();
        var hdr = new DngCameraProfile { DynamicRange = ProfileDynamicRange.HighDynamicRange };

        var times = RenderBenchmark.Measure(Negative(hdr), Settings, gpu, Assert.Fail, TimeSpan.Zero);

        Assert.Equal((null, "HDR profile"), (times.Gpu, times.GpuReason));
        Assert.Empty(device.Seen);
    }

    [Theory]
    [InlineData(1)] // while warming up
    [InlineData(Renders)] // after some renders were timed
    public void Gpu_failure_at_any_render_leaves_no_gpu_time(int failAt)
    {
        var device = new FakeDevice(onRender: call => { if (call == failAt) throw new InvalidOperationException("driver fault"); });
        using var gpu = device.Backend();
        var notes = new List<string>();
        var times = RenderBenchmark.Measure(Negative(), Settings, gpu, notes.Add, TimeSpan.Zero);

        Assert.NotNull(times.Cpu);
        Assert.Equal((null, "failed"), (times.Gpu, times.GpuReason));
        Assert.Contains("driver fault", Assert.Single(notes));
        Assert.Equal(failAt, device.Seen.Count);
    }

    [Fact]
    public void Out_of_device_memory_is_named()
    {
        var device = new FakeDevice(onRender: _ => throw new CLException(CLError.CL_MEM_OBJECT_ALLOCATION_FAILURE));
        using var gpu = device.Backend();
        var notes = new List<string>();
        var times = RenderBenchmark.Measure(Negative(), Settings, gpu, notes.Add, TimeSpan.Zero);

        Assert.NotNull(times.Cpu);
        Assert.Equal((null, "out of memory"), (times.Gpu, times.GpuReason));
        Assert.Single(notes);
    }

    [Fact]
    public void Render_excluded_by_an_earlier_failure_is_out_of_memory()
    {
        var device = new FakeDevice(onRender: _ => throw new CLException(CLError.CL_MEM_OBJECT_ALLOCATION_FAILURE));
        using var gpu = device.Backend();
        Assert.Throws<CLException>(() => gpu.RenderRgb8(Negative(), Settings)); // the conversion
        var times = RenderBenchmark.Measure(Negative(), Settings, gpu, Assert.Fail, TimeSpan.Zero);

        Assert.NotNull(times.Cpu);
        Assert.Equal((null, "out of memory"), (times.Gpu, times.GpuReason));
        Assert.Single(device.Seen); // not tried again
    }

    [Fact]
    public void Hdr_render_is_not_called_out_of_memory()
    {
        var device = new FakeDevice(onRender: _ => throw new CLException(CLError.CL_MEM_OBJECT_ALLOCATION_FAILURE));
        using var gpu = device.Backend();
        Assert.Throws<CLException>(() => gpu.RenderRgb8(Negative(), Settings));
        var hdr = new DngCameraProfile { DynamicRange = ProfileDynamicRange.HighDynamicRange };

        // As large as the render that failed, but benchmark mode does not send HDR output to the GPU at any size.
        Assert.Equal("HDR profile", RenderBenchmark.Measure(Negative(hdr), Settings, gpu, Assert.Fail, TimeSpan.Zero).GpuReason);
    }

    [Fact]
    public void Input_of_another_decoder_is_not_a_dng()
    {
        Assert.Equal(new RenderTimes(null, null, "not a DNG"), RenderBenchmark.Measure("a.png", Registry(new CommonImageDecoder()), Assert.Fail));
        Assert.Equal(new RenderTimes(null, null, "not a DNG"), RenderBenchmark.Measure("a.xyz", Registry(), Assert.Fail));
    }

    [Fact]
    public void Ordinary_tiff_is_not_a_dng()
    {
        string path = Path.Combine(Path.GetTempPath(), $"mige-{Guid.NewGuid():N}.tif");
        try
        {
            File.WriteAllBytes(path, DngSignatureTests.Picture());
            Assert.Equal(new RenderTimes(null, null, "not a DNG"), RenderBenchmark.Measure(path, Registry(new DngImageDecoder()), Assert.Fail));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void Unreadable_file_is_a_reason_not_a_failure()
    {
        string path = Path.Combine(Path.GetTempPath(), $"mige-{Guid.NewGuid():N}.dng");
        var notes = new List<string>();
        Assert.Equal(new RenderTimes(null, null, "unreadable"), RenderBenchmark.Measure(path, Registry(new DngImageDecoder()), notes.Add)); // missing
        try
        {
            File.WriteAllBytes(path, [(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 0xFF, 0xFF, 1, 2, 3, 4]);
            Assert.Equal(new RenderTimes(null, null, "unreadable"), RenderBenchmark.Measure(path, Registry(new DngImageDecoder()), notes.Add));
        }
        finally
        {
            File.Delete(path);
        }

        Assert.Equal(2, notes.Count);
    }

    [GoldenFact]
    public void File_is_timed_with_the_settings_the_conversion_renders_with()
    {
        // The exposure splits into a render exposure and a Stage 3 gain, the sliders change the profile.
        var options = new DngDecodeOptions
        {
            Overrides = new Dictionary<string, string> { ["Exposure2012"] = "-1", ["Contrast2012"] = "40", ["Saturation"] = "30" },
        };
        var device = new FakeDevice();
        using var gpu = device.Backend();
        var decoder = new DngImageDecoder(gpu, null, options);

        SampleDecoder.Decode(decoder, Sample);
        var (converted, settings) = (device.Negatives[0], device.Seen[0]);
        var times = RenderBenchmark.Measure(GoldenData.SamplePath(Sample), Registry(decoder), Assert.Fail, TimeSpan.Zero);

        Assert.NotNull(times.SpeedUp);
        Assert.Equal(1 + Renders, device.Seen.Count);
        Assert.InRange(settings.Exposure, -0.99, -0.01);
        var profile = settings.ProfileOverride!;
        Assert.NotEqual(converted.Profile!.ToneCurve, profile.ToneCurve);
        Assert.NotNull(profile.LookTable);
        using (var file = File.OpenRead(GoldenData.SamplePath(Sample)))
            Assert.False(Bytes(DngDevelop.Prepare(file)).SequenceEqual(Bytes(converted)), "the exposure must change Stage 3");

        for (int i = 1; i < device.Seen.Count; i++)
        {
            Assert.Equal(settings with { ProfileOverride = null }, device.Seen[i] with { ProfileOverride = null });
            Assert.Equal(profile.ToneCurve, device.Seen[i].ProfileOverride!.ToneCurve);
            Assert.Equal(Data(profile.LookTable), Data(device.Seen[i].ProfileOverride!.LookTable!));
            Assert.True(Bytes(converted).SequenceEqual(Bytes(device.Negatives[i])), "Stage 3 differs");
        }

        static ReadOnlySpan<byte> Bytes(PreparedNegative n) => n.Stage3.Buffer.AsByteSpan();
        static float[] Data(HueSatMap map)
        {
            var data = new float[map.EntryCount * 3];
            map.CopyTo(data);
            return data;
        }
    }

    [GpuFact]
    public void Real_device_gives_both_times()
    {
        using var gpu = new GpuDngRenderBackend();
        var times = RenderBenchmark.Measure(GoldenData.SamplePath(Sample), Registry(new DngImageDecoder(gpu)), Assert.Fail);
        Assert.Null(times.GpuReason);
        Assert.True(times.Cpu > TimeSpan.Zero);
        Assert.True(times.Gpu > TimeSpan.Zero);
        Assert.NotNull(times.SpeedUp);
    }
}
