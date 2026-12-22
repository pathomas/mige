using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Dng;

public class GoldenRenderTests
{
    public static TheoryData<string, int> Samples => new()
    {
        // name, max allowed difference in 8-bit codes (measured 2026-12-21 against native dng_validate)
        { "01_jxl_linear_raw_integer", 1 }, { "02_jxl_linear_raw_float", 1 }, { "03_jxl_bayer_raw_integer", 1 },
        { "04_PGTM2_per_profile", 1 }, { "05_PGTM2_unsigned8", 1 }, { "06_PGTM2_unsigned16", 1 },
        { "07_PGTM2_float16", 1 }, { "08_PGTM2_float32", 1 }, { "09_ImageSequenceInfo_1_of_3", 1 },
        { "10_ImageSequenceInfo_2_of_3", 1 }, { "11_ImageSequenceInfo_3_of_3", 1 },
        { "12_ImageStats_WeightedAverage", 1 }, { "13_ImageStats_Several", 1 }, { "14_hdr_sdr_profiles", 1 },
        { "16_synthetic_rgbtables_background", 1 }, { "17_synthetic_rgbtables_weighted", 1 },
        { "18_synthetic_rgbtables_sequential", 1 }, { "19_synthetic_outofgamut_red", 1 }, { "20_copier_gains", 1 },
        { "21_orientation_1", 1 }, { "21_orientation_2", 1 }, { "21_orientation_3", 1 }, { "21_orientation_4", 1 },
        { "21_orientation_5", 1 }, { "21_orientation_6", 1 }, { "21_orientation_7", 1 }, { "21_orientation_8", 1 },
        { "21_orientation_xmp6", 1 }, { "22_synthetic_rgbtables_halfmask", 1 }, { "23_synthetic_rgbtables_oddmask", 1 },
        { "24_synthetic_triple_illuminant", 4 }, // known upstream deviation: 0.02% of samples above 2
    };

    [GoldenTheory, MemberData(nameof(Samples))]
    public void Cpu_render_matches_native(string name, int maxDiff)
    {
        var actual = SampleDecoder.Decode(new DngImageDecoder(), name);
        var stats = ImageDiff.Compare(actual, ReferenceImage.LoadRgb8Tiff(GoldenData.ReferencePath(name)));
        Assert.True(stats.Max <= maxDiff, $"{name}: max {stats.Max}, mean {stats.Mean:0.000}");
        Assert.True(stats.Mean <= 0.11, $"{name}: mean {stats.Mean:0.000}");
    }

    [GpuTheory, MemberData(nameof(Samples))]
    public void Gpu_render_matches_native(string name, int maxDiff)
    {
        using var gpu = new GpuDngRenderBackend();
        var actual = SampleDecoder.Decode(new DngImageDecoder(gpu), name);
        var stats = ImageDiff.Compare(actual, ReferenceImage.LoadRgb8Tiff(GoldenData.ReferencePath(name)));
        Assert.True(stats.Max <= maxDiff, $"{name} (GPU): max {stats.Max}, mean {stats.Mean:0.000}");
        Assert.True(stats.Mean <= 0.11, $"{name} (GPU): mean {stats.Mean:0.000}");
    }

    [GoldenFact]
    public void Samples_lists_every_golden_directory()
    {
        var onDisk = Directory.GetDirectories(Path.Combine(GoldenData.Root!, "tests", "golden"))
            .Select(Path.GetFileName).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        var listed = Samples.Select(r => (string)r[0]).OrderBy(n => n, StringComparer.Ordinal).ToArray();
        Assert.Equal(onDisk, listed);
    }

    [Fact]
    public void Compare_reports_mean_p99_max_and_fraction()
    {
        var a = new DecodedImage(2, 1, [10, 10, 10, 10, 10, 10]);
        var b = new DecodedImage(2, 1, [10, 10, 10, 10, 10, 16]);
        var s = ImageDiff.Compare(a, b);
        Assert.Equal(1.0, s.Mean); Assert.Equal(6, s.Max); Assert.Equal(6, s.P99); Assert.Equal(1.0 / 6, s.FractionOver2, 6);
    }

    [Fact]
    public void Compare_p99_ignores_a_single_outlier_in_100_samples()
    {
        var px = new byte[100];
        var other = new byte[100];
        other[99] = 50;
        var s = ImageDiff.Compare(Wide(px), Wide(other));
        Assert.Equal(0, s.P99);
        Assert.Equal(50, s.Max);
    }

    private static DecodedImage Wide(byte[] gray)
    {
        var rgb = new byte[gray.Length * 3];
        for (var i = 0; i < gray.Length; i++) rgb[3 * i] = rgb[3 * i + 1] = rgb[3 * i + 2] = gray[i];
        return new DecodedImage(gray.Length, 1, rgb);
    }

    [Fact]
    public void Compare_rejects_different_buffer_lengths() =>
        Assert.Throws<ArgumentException>(() => ImageDiff.Compare(new DecodedImage(1, 1, new byte[3]), new DecodedImage(1, 1, new byte[4])));

    [Fact]
    public void Compare_rejects_different_sizes() =>
        Assert.Throws<ArgumentException>(() => ImageDiff.Compare(new DecodedImage(1, 1, new byte[3]), new DecodedImage(2, 1, new byte[6])));
}
