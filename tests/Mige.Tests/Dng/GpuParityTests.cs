using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Dng;

public class GpuParityTests(ITestOutputHelper output)
{
    [GpuTheory]
    [InlineData("03_jxl_bayer_raw_integer")]
    [InlineData("04_PGTM2_per_profile")]
    [InlineData("12_ImageStats_WeightedAverage")]
    [InlineData("16_synthetic_rgbtables_background")]
    [InlineData("21_orientation_6")]
    public void Gpu_render_equals_cpu_within_2_codes(string name)
    {
        _ = GoldenData.SamplePath(name); // reports a missing checkout clearly, before the device check
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");
        var onGpu = SampleDecoder.Decode(new DngImageDecoder(gpu), name);
        var onCpu = SampleDecoder.Decode(new DngImageDecoder(), name);
        var stats = ImageDiff.Compare(onGpu, onCpu);
        Assert.True(stats.Max <= 2, $"{name}: GPU vs CPU max {stats.Max}, mean {stats.Mean:0.000}");
    }

    [GpuTheory]
    [InlineData("03_jxl_bayer_raw_integer")]
    [InlineData("04_PGTM2_per_profile")]
    [InlineData("12_ImageStats_WeightedAverage")]
    [InlineData("16_synthetic_rgbtables_background")]
    [InlineData("21_orientation_6")]
    [InlineData("02_jxl_linear_raw_float")] // floating point
    [InlineData("22_synthetic_rgbtables_halfmask")] // semantic masks
    public void Gpu_render_at_16_bits_equals_cpu_within_16_codes(string name)
    {
        using var file = File.OpenRead(GoldenData.SamplePath(name));
        var n = DngDevelop.Prepare(file, out bool floatingPoint);
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");
        // A declined or failed render would compare the CPU with itself.
        var plan = DngDevelop.Plan(n, DevelopSettings.Empty, DngDecodeOptions.Default);
        Assert.True(gpu.CanRender(plan.Negative, plan.Settings), "GPU backend declines the file");

        var onGpu = DngDevelop.Render(n, DevelopSettings.Empty, DngDecodeOptions.Default, gpu, NoFallback, 16);
        var onCpu = DngDevelop.Render(n, DevelopSettings.Empty, DngDecodeOptions.Default, null, NoFallback, 16);

        var stats = ImageDiff.Compare(onGpu, onCpu);
        output.WriteLine($"{name} ({n.Stage3.Bounds.W}x{n.Stage3.Bounds.H}, floating point {floatingPoint}, {n.SemanticMasks.Count} semantic masks): GPU vs CPU at 16 bits: max {stats.Max}, P99 {stats.P99}, mean {stats.Mean:0.000}");
        Assert.True(stats.Max <= MaxDifference16, $"{name}: GPU vs CPU max {stats.Max}, mean {stats.Mean:0.000}");
    }

    /// <summary>In 16-bit codes. The most measured is 1; an 8-bit render widened to 16 bits is off by far more.</summary>
    private const int MaxDifference16 = 16;

    [Theory]
    [InlineData(257)] // 0..255 to 0..65535
    [InlineData(256)] // << 8
    public void An_8_bit_render_widened_to_16_bits_would_fail_the_comparison(int factor)
    {
        var random = new Random(11);
        var n = DngDevelop.Prepare(new MemoryStream(
            SyntheticDng.LinearRaw(48, 32, [.. Enumerable.Range(0, 48 * 32 * 3).Select(_ => (ushort)random.Next(65536))])));
        DecodedImage Render(int bitDepth) => DngDevelop.Render(n, DevelopSettings.Empty, DngDecodeOptions.Default, null, Assert.Fail, bitDepth);
        var shallow = Render(8);
        var widened = new DecodedImage(shallow.Width, shallow.Height, [.. shallow.Pixels.Select(v => (ushort)(v * factor))]);

        var stats = ImageDiff.Compare(widened, Render(16));

        output.WriteLine($"x{factor}: max {stats.Max}, mean {stats.Mean:0.0}");
        Assert.True(stats.Max > MaxDifference16, $"max {stats.Max}");
    }

    private static void NoFallback(string note)
    {
        if (note.Contains(DngDevelop.GpuFallbackMarker)) Assert.Fail(note);
    }

    // A negative develop exposure on the GPU, in the linear mode in full (share 1) and split at the default share
    // (a Stage 3 gain plus a native exposure, linear mode off).
    [GpuTheory]
    [InlineData(1.0)]
    [InlineData(null)]
    public void Gpu_negative_exposure_matches_cpu(double? share)
    {
        using var file = File.OpenRead(GoldenData.SamplePath("21_orientation_6"));
        var n = DngDevelop.Prepare(file);
        var settings = DevelopSettings.Empty.With(new Dictionary<string, string> { ["Exposure2012"] = "-1" });
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: [],
            Tuning: share is { } s ? DevelopTuning.Defaults.With("Tone.NegativeExposureLinearShare", s) : null);
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");

        // The GPU must accept the plan, or the comparison below would not test it.
        var plan = DevelopRenderer.Plan(n, settings, options);
        Assert.True(plan.Settings.RecoverHighlights);
        if (share == 1)
        {
            Assert.True(plan.Settings.LinearNegativeExposure);
            Assert.True(n.Shared.BaselineExposure + (n.Profile?.BaselineExposureOffset ?? 0) + plan.Settings.Exposure < 0, "dngSharp renders linearly only under a negative total exposure");
        }
        else
        {
            Assert.False(plan.Settings.LinearNegativeExposure);
            Assert.NotSame(n.Stage3, plan.Negative.Stage3);
        }

        Assert.True(gpu.CanRender(plan.Negative, plan.Settings), "GPU backend declines the plan");

        var stats = ImageDiff.Compare(DngDevelop.Render(n, settings, options, gpu, NoFallback), DngDevelop.Render(n, settings, options, null, NoFallback));
        Assert.True(stats.Max <= 2, $"GPU vs CPU max {stats.Max}, mean {stats.Mean:0.000}");
    }

    [GoldenFact]
    public void Concurrent_decodes_through_one_gpu_backend_are_correct()
    {
        // Runs on the CPU path when no device exists; still proves thread safety of the wrapper.
        using var gpu = new GpuDngRenderBackend();
        var decoder = new DngImageDecoder(gpu);
        var expected = SampleDecoder.Decode(new DngImageDecoder(), "04_PGTM2_per_profile");
        Parallel.For(0, 8, _ =>
            {
                var max = ImageDiff.Compare(SampleDecoder.Decode(decoder, "04_PGTM2_per_profile"), expected).Max;
                Assert.True(max <= 2, $"concurrent decode differs from CPU: max {max}");
            });
    }
}
