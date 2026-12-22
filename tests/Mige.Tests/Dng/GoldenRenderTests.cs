using Mige.Codecs.Dng;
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

    [Fact]
    public void Compare_reports_mean_p99_max_and_fraction()
    {
        var a = new DecodedImage(2, 1, [10, 10, 10, 10, 10, 10]);
        var b = new DecodedImage(2, 1, [10, 10, 10, 10, 10, 16]);
        var s = ImageDiff.Compare(a, b);
        Assert.Equal(1.0, s.Mean); Assert.Equal(6, s.Max); Assert.Equal(1.0 / 6, s.FractionOver2, 6);
    }

    [Fact]
    public void Compare_rejects_different_sizes() =>
        Assert.Throws<ArgumentException>(() => ImageDiff.Compare(new DecodedImage(1, 1, new byte[3]), new DecodedImage(2, 1, new byte[6])));
}
