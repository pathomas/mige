using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Local;
using Mige.Codecs.Dng.Develop.Tone;
using Mige.Core;
using Mige.Tests.Develop.Post;

namespace Mige.Tests.Develop.Local;

public sealed class LocalToneStepTests
{
    private static DevelopTuning Blend(double share) => DevelopTuning.Defaults.With("Local.ToneBlend", share);

    [Theory]
    [InlineData("""crs:Shadows2012="+50" """, 0)]
    [InlineData("", 1)]
    [InlineData("""crs:Shadows2012="0" crs:Highlights2012="0" crs:Contrast2012="+40" """, 1)]
    public void No_share_or_no_slider_is_null(string crs, double share) =>
        Assert.Null(LocalToneStep.TryCreate(TestImages.Settings(crs), Blend(share)));

    [Fact]
    public void The_name_is_local_highlights_and_shadows() =>
        Assert.Equal("local highlights and shadows",
            LocalToneStep.TryCreate(TestImages.Settings("""crs:Highlights2012="-10" """), Blend(1))!.Name);

    [Fact]
    public void Local_share_scales_the_global_terms()
    {
        var settings = TestImages.Settings("""crs:Shadows2012="+100" """);

        double full = ToneSliders.Build(settings, DevelopTuning.Defaults, 0)!(0.25) - 0.25;
        double half = ToneSliders.Build(settings, DevelopTuning.Defaults, 0.5)!(0.25) - 0.25;

        Assert.True(full > 0.01, $"lift {full}");
        Assert.Equal(full / 2, half, 1e-6);
    }

    [Fact]
    public void Two_argument_build_is_share_0()
    {
        var settings = TestImages.Settings("""crs:Shadows2012="+70" crs:Highlights2012="-40" crs:Contrast2012="+20" """);
        var m4 = ToneSliders.Build(settings, DevelopTuning.Defaults)!;
        var shared = ToneSliders.Build(settings, DevelopTuning.Defaults, 0)!;

        for (int i = 0; i <= 1000; i++) Assert.Equal(m4(i / 1000.0), shared(i / 1000.0));
    }

    [Fact]
    public void Full_share_with_only_shadows_and_highlights_is_null()
    {
        var settings = TestImages.Settings("""crs:Highlights2012="-60" crs:Shadows2012="+30" """);

        Assert.Null(ToneSliders.Build(settings, DevelopTuning.Defaults, 1));
        Assert.NotNull(ToneSliders.Build(TestImages.Settings("""crs:Highlights2012="-60" crs:Blacks2012="-5" """),
            DevelopTuning.Defaults, 1));
    }

    // 400 x 400: on the left a grey region at 0.15 with a ±0.03 sine of a 6 pixel period along x, on the right
    // a flat 0.7, so the dark detail meets a bright edge at x = 200.
    private const int Size = 400, Edge = 200;

    private static DecodedImage DarkDetailAtAnEdge()
    {
        var pixels = new byte[Size * Size * 3];
        for (int y = 0; y < Size; y++)
        {
            for (int x = 0; x < Size; x++)
            {
                double v = x < Edge ? 0.15 + 0.03 * Math.Sin(2 * Math.PI * x / 6) : 0.7;
                pixels.AsSpan((y * Size + x) * 3, 3).Fill((byte)Math.Round(v * 255, MidpointRounding.AwayFromZero));
            }
        }

        return new DecodedImage(Size, Size, pixels);
    }

    // The mean of the 64 x 64 window of the dark region that ends at the edge, and the standard deviation of
    // its detail: each value less the mean of the one sine period around it. Near the edge the base takes in
    // some of the bright side, so the lift grows towards the edge; the detail must not.
    private static (double Mean, double DetailStd) WindowStats(DecodedImage image)
    {
        double V(int x, int y) => image.Pixels[(y * Size + x) * 3];
        var values = new List<double>();
        var detail = new List<double>();
        for (int y = Size / 2 - 32; y < Size / 2 + 32; y++)
        {
            for (int x = Edge - 64; x < Edge; x++)
            {
                values.Add(V(x, y));
                if (x + 2 >= Edge) continue;
                double period = 0;
                for (int d = -3; d < 3; d++) period += V(x + d, y);
                detail.Add(V(x, y) - period / 6);
            }
        }

        double mean = detail.Average();
        return (values.Average(), Math.Sqrt(detail.Average(v => (v - mean) * (v - mean))));
    }

    [Fact]
    public void Local_shadows_lift_a_dark_region_and_keep_its_detail()
    {
        var step = LocalToneStep.TryCreate(TestImages.Settings("""crs:Shadows2012="+100" """), Blend(1))!;
        var image = DarkDetailAtAnEdge();

        var (meanBefore, stdBefore) = WindowStats(image);
        var (meanAfter, stdAfter) = WindowStats(step.Apply(image, _ => { }));

        Assert.True(meanAfter > meanBefore + 2, $"mean {meanBefore:0.00} -> {meanAfter:0.00}");
        Assert.True(Math.Abs(stdAfter / stdBefore - 1) <= 0.1, $"detail std {stdBefore:0.000} -> {stdAfter:0.000}");
    }

    [Fact]
    public void Flat_region_moves_as_the_global_curve_would()
    {
        // On a flat region the base is the value itself, so the local share adds up to M4's lift.
        var settings = TestImages.Settings("""crs:Shadows2012="+100" """);
        var flat = TestImages.Solid(50, 40, 64, 64, 64);

        byte local = LocalToneStep.TryCreate(settings, Blend(1))!.Apply(flat, _ => { }).Pixels[0];
        double global = ToneSliders.Build(settings, DevelopTuning.Defaults)!(64 / 255.0) * 255;

        Assert.InRange(local, Math.Floor(global) - 1, Math.Ceiling(global) + 1);
        Assert.True(local > 64);
    }
}
