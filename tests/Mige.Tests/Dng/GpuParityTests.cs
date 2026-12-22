using Mige.Codecs.Dng;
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
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable);
        var onGpu = SampleDecoder.Decode(new DngImageDecoder(gpu), name);
        var onCpu = SampleDecoder.Decode(new DngImageDecoder(), name);
        Assert.True(ImageDiff.Compare(onGpu, onCpu).Max <= 2);
    }

    [GoldenFact]
    public void Concurrent_decodes_through_one_gpu_backend_are_correct()
    {
        // Runs on the CPU path when no device exists; still proves thread safety of the wrapper.
        using var gpu = new GpuDngRenderBackend();
        var decoder = new DngImageDecoder(gpu);
        var expected = SampleDecoder.Decode(new DngImageDecoder(), "04_PGTM2_per_profile");
        Parallel.For(0, 8, _ =>
            Assert.True(ImageDiff.Compare(SampleDecoder.Decode(decoder, "04_PGTM2_per_profile"), expected).Max <= 2));
    }
}
