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
using Mige.Tests.Support;

namespace Mige.Tests.Cli;

/// <summary>The CPU and GPU colour-render times of benchmark mode.</summary>
public class RenderBenchmarkTests
{
    private const string Sample = "04_PGTM2_per_profile";
    private const int Renders = RenderBenchmark.WarmUps + RenderBenchmark.Repeats;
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
        public string Name => "Fake";
        public bool CanRender(PreparedNegative n, RenderSettings s) => canRender;

        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s)
        {
            Seen.Add(s);
            onRender?.Invoke(Seen.Count);
            return new byte[n.Stage3.Bounds.W * n.Stage3.Bounds.H * 3];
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
        Assert.Equal(Ms(15), RenderBenchmark.Median([Ms(20), Ms(10)]));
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
        var device = new FakeDevice(onRender: call => { if (call <= RenderBenchmark.WarmUps) Thread.Sleep(1000); });
        using var gpu = device.Backend();
        var times = RenderBenchmark.Measure(Negative(), Settings, gpu, Assert.Fail);

        Assert.Equal(Renders, device.Seen.Count);
        Assert.InRange(times.Gpu!.Value, TimeSpan.Zero, Ms(500));
        Assert.NotNull(times.Cpu);
        Assert.Null(times.GpuReason);
    }

    [Fact]
    public void Gpu_off_times_the_cpu_only()
    {
        var times = RenderBenchmark.Measure(Negative(), Settings, null, Assert.Fail);
        Assert.NotNull(times.Cpu);
        Assert.Equal((null, "GPU off"), (times.Gpu, times.GpuReason));
    }

    [Fact]
    public void No_device_is_named()
    {
        using var gpu = new GpuDngRenderBackend(() => null, null);
        var times = RenderBenchmark.Measure(Negative(), Settings, gpu, Assert.Fail);
        Assert.NotNull(times.Cpu);
        Assert.Equal((null, "no device"), (times.Gpu, times.GpuReason));
    }

    [Fact]
    public void Declined_and_hdr_renders_have_no_gpu_time()
    {
        var device = new FakeDevice(canRender: false);
        using var gpu = device.Backend();
        var hdr = new DngCameraProfile { DynamicRange = ProfileDynamicRange.HighDynamicRange };

        var declined = RenderBenchmark.Measure(Negative(), Settings, gpu, Assert.Fail);
        Assert.Equal((null, "declined"), (declined.Gpu, declined.GpuReason));
        Assert.Equal("HDR profile", RenderBenchmark.Measure(Negative(hdr), Settings, gpu, Assert.Fail).GpuReason);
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
        var times = RenderBenchmark.Measure(Negative(), Settings, gpu, notes.Add);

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
        var times = RenderBenchmark.Measure(Negative(), Settings, gpu, notes.Add);

        Assert.NotNull(times.Cpu);
        Assert.Equal((null, "out of memory"), (times.Gpu, times.GpuReason));
        Assert.Single(notes);
    }

    [Fact]
    public void Input_of_another_decoder_is_not_a_dng()
    {
        Assert.Equal(new RenderTimes(null, null, "not a DNG"), RenderBenchmark.Measure("a.png", Registry(new CommonImageDecoder()), Assert.Fail));
        Assert.Equal(new RenderTimes(null, null, "not a DNG"), RenderBenchmark.Measure("a.xyz", Registry(), Assert.Fail));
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
        var options = new DngDecodeOptions { Overrides = new Dictionary<string, string> { ["Exposure2012"] = "0.5" } };
        var device = new FakeDevice();
        using var gpu = device.Backend();
        var decoder = new DngImageDecoder(gpu, null, options);

        SampleDecoder.Decode(decoder, Sample);
        var times = RenderBenchmark.Measure(GoldenData.SamplePath(Sample), Registry(decoder), Assert.Fail);

        Assert.NotNull(times.SpeedUp);
        Assert.Equal(1 + Renders, device.Seen.Count);
        Assert.Equal(0.5, device.Seen[0].Exposure, 6);
        Assert.All(device.Seen, s => Assert.Equal(device.Seen[0].Exposure, s.Exposure));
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
