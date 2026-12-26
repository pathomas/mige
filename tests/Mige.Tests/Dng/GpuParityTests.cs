using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Gpu;
using Mige.Tests.Support;

namespace Mige.Tests.Dng;

public class GpuParityTests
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

    [GpuFact]
    public void Gpu_linear_negative_exposure_matches_cpu()
    {
        using var file = File.OpenRead(GoldenData.SamplePath("21_orientation_6"));
        var n = DngDevelop.Prepare(file);
        var settings = DevelopSettings.Empty.With(new Dictionary<string, string> { ["Exposure2012"] = "-1" });
        // The linear mode in full (share 1; the default splits the exposure).
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: [],
            Tuning: DevelopTuning.Defaults.With("Tone.NegativeExposureLinearShare", 1));
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");

        // The GPU must accept a plan in the linear mode, or the comparison below would not test it.
        var plan = DevelopRenderer.Plan(n, settings, options);
        Assert.True(plan.Settings.LinearNegativeExposure);
        Assert.True(plan.Settings.RecoverHighlights);
        Assert.True(n.Shared.BaselineExposure + (n.Profile?.BaselineExposureOffset ?? 0) + plan.Settings.Exposure < 0, "dngSharp renders linearly only under a negative total exposure");
        Assert.True(gpu.CanRender(n, plan.Settings), "GPU backend declines the plan");

        static void Note(string note)
        {
            if (note.Contains(DngDevelop.GpuFallbackMarker)) Assert.Fail(note);
        }

        var stats = ImageDiff.Compare(DngDevelop.Render(n, settings, options, gpu, Note), DngDevelop.Render(n, settings, options, null, Note));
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
