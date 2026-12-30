using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Local;
using Mige.Codecs.Dng.Develop.Post;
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

    // The base's coefficients at the values the halo was measured with, so that a refit does not move these tests.
    private static DevelopTuning EdgeWeight(double weight) => Blend(1).With("Local.ToneEdgeWeight", weight)
        .With("Local.ToneRadius", 299).With("Local.ToneEpsilon", 0.114)
        .With("Tone.ShadowsStrength", 0.113).With("Tone.ShadowsEnd", 0.874)
        .With("Tone.HighlightsStrength", 0.0598).With("Tone.HighlightsStart", 0.861);

    private static LocalToneStep Shadows(double weight) =>
        LocalToneStep.TryCreate(TestImages.Settings("""crs:Shadows2012="+100" """), EdgeWeight(weight))!;

    // The halo in the dark region of DarkDetailAtAnEdge, as docs/develop-baseline-2026-12.md measures it: the lift per
    // column (the mean over the 64 middle rows and one sine period) less the lift far from the edge. Peak is its
    // largest value, Reach the distance from the edge within which it is 1 code or more.
    private static (double Peak, int Reach) Halo(LocalToneStep step)
    {
        const int far = 60;
        var image = DarkDetailAtAnEdge();
        var lifted = step.Apply(image, _ => { });
        double Lift(int column)
        {
            double sum = 0;
            for (int y = Size / 2 - 32; y < Size / 2 + 32; y++)
            {
                for (int x = column - 3; x < column + 3; x++)
                {
                    int n = (y * Size + x) * 3;
                    sum += lifted.Pixels[n] - image.Pixels[n];
                }
            }

            return sum / (64 * 6);
        }

        double farLift = Lift(far), peak = 0;
        int reach = 0;
        for (int x = Edge - 3; x > far; x--)
        {
            double excess = Lift(x) - farLift;
            peak = Math.Max(peak, excess);
            if (excess >= 1) reach = Edge - x;
        }

        return (peak, reach);
    }

    [Fact]
    public void Edge_weight_0_gives_the_bits_of_the_plain_guided_filter()
    {
        var tuning = EdgeWeight(0);
        var image = DarkDetailAtAnEdge();
        float[] luma = PostPixels.Luma(image);
        float[] expected = GuidedFilter.Apply(luma, luma, Size, Size,
            PostPixels.ScaledRadius(tuning["Local.ToneRadius"], Size, Size), (float)tuning["Local.ToneEpsilon"]);
        // Shadows +100 and Highlights -50, at a share of 1.
        double shadows = tuning["Tone.ShadowsStrength"], highlights = tuning["Tone.HighlightsStrength"] * -0.5;
        for (int n = 0; n < expected.Length; n++)
        {
            double b = expected[n];
            expected[n] = (float)(shadows * ToneSliders.Bump(b, 0, tuning["Tone.ShadowsEnd"])
                + highlights * ToneSliders.Bump(b, tuning["Tone.HighlightsStart"], 1));
        }

        var settings = TestImages.Settings("""crs:Shadows2012="+100" crs:Highlights2012="-50" """);
        Assert.Equal(expected, LocalToneStep.TryCreate(settings, tuning)!.LumaChange(image));
        Assert.NotEqual(expected, LocalToneStep.TryCreate(settings, EdgeWeight(1))!.LumaChange(image));
    }

    // The limit that a refit of the defaults must keep: half of the 14 codes measured in M10, and 32 px.
    [Fact]
    public void The_defaults_keep_the_halo_small()
    {
        var (peak, reach) = Halo(LocalToneStep.TryCreate(TestImages.Settings("""crs:Shadows2012="+100" """), Blend(1))!);

        Assert.True(peak <= 7 && reach <= 32, $"peak {peak:0.00}, reach {reach}");
    }

    [Fact]
    public void An_edge_weight_halves_the_halo_beside_a_bright_edge()
    {
        var before = Halo(Shadows(0));
        var after = Halo(Shadows(1));

        Assert.InRange(before.Peak, 13, 16); // the halo is there without the weight
        Assert.True(after.Peak <= 7, $"peak {before.Peak:0.00} -> {after.Peak:0.00}");
        Assert.True(after.Reach <= 32, $"reach {before.Reach} -> {after.Reach}");
    }

    [Fact]
    public void An_edge_weight_keeps_the_detail()
    {
        var image = DarkDetailAtAnEdge();

        double before = WindowStats(image).DetailStd;
        double after = WindowStats(Shadows(1).Apply(image, _ => { })).DetailStd;

        Assert.True(Math.Abs(after / before - 1) <= 0.1, $"detail std {before:0.000} -> {after:0.000}");
    }

    // The other side of the edge: a bright 0.95 beside a dark 0.3 is darkened too little near the edge.
    [Fact]
    public void An_edge_weight_shrinks_the_halo_of_negative_highlights_beside_a_dark_object()
    {
        var pixels = new byte[Size * Size * 3];
        for (int n = 0; n < Size * Size; n++) pixels.AsSpan(n * 3, 3).Fill((byte)(n % Size < Edge ? 77 : 242));
        var image = new DecodedImage(Size, Size, pixels);
        // The missing darkening, in codes, summed over the bright side of the middle row.
        double Missing(double weight)
        {
            float[] change = LocalToneStep.TryCreate(TestImages.Settings("""crs:Highlights2012="-100" """),
                EdgeWeight(weight))!.LumaChange(image);
            var bright = change.AsSpan(Size / 2 * Size + Edge, Size - Edge);
            double far = bright[^60], sum = 0;
            Assert.True(far < -0.02, $"darkening {far}");
            foreach (float v in bright) sum += Math.Abs(v - far) * 255;
            return sum;
        }

        double before = Missing(0), after = Missing(1);

        Assert.True(after <= before / 2, $"missing darkening {before:0} -> {after:0} codes");
    }

    [Fact]
    public void An_edge_weight_leaves_flat_regions_to_the_global_curve()
    {
        // A whole flat image (mean variance 0), and a flat region far from the edge of another image.
        var flat = TestImages.Solid(50, 40, 64, 64, 64);
        var half = TestImages.Checker(Size, Size, Edge, 64, 200);
        double global = ToneSliders.Build(TestImages.Settings("""crs:Shadows2012="+100" """), EdgeWeight(1))!(64 / 255.0)
            - 64 / 255.0;

        Assert.All(Shadows(1).LumaChange(flat), v => Assert.Equal(global, v, 1e-3));
        Assert.Equal(global, Shadows(1).LumaChange(half)[50 * Size + 50], 1e-3);
    }

    [Theory]
    [InlineData(1, 1), InlineData(2, 3), InlineData(300, 1), InlineData(1, 300)]
    public void An_edge_weight_takes_tiny_and_thin_images(int width, int height)
    {
        float[] change = Shadows(1).LumaChange(TestImages.Noise(width, height, 100, 40, seed: 3));

        Assert.All(change, v => Assert.InRange(v, 0, 0.114));
    }

    [Fact]
    public void An_edge_weight_gives_the_same_at_16_bits()
    {
        var image = DarkDetailAtAnEdge();

        float[] at8 = Shadows(1).LumaChange(image), at16 = Shadows(1).LumaChange(TestImages.Widen(image));
        var output8 = Shadows(1).Apply(image, _ => { });
        var output16 = Shadows(1).Apply(TestImages.Widen(image), _ => { });

        Assert.Equal(16, output16.BitDepth);
        for (int n = 0; n < at8.Length; n++) Assert.Equal(at8[n], at16[n], 1e-5);
        for (int n = 0; n < output8.Pixels.Length; n++)
        {
            Assert.True(Math.Abs(output8.Pixels[n] - output16.Pixels16[n] / 257.0) <= 0.51, $"sample {n}");
        }
    }
}
