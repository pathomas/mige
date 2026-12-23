using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop.Tone;
using Mige.Core;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Develop.Tone;

public class ProfileToneCurveTests(ITestOutputHelper output)
{
    private static PreparedNegative Prepare(string sample)
    {
        using var stream = File.OpenRead(GoldenData.SamplePath(sample));
        return DngDevelop.Prepare(stream);
    }

    // A golden negative with another profile or relabelled: none of the samples is output-referred.
    internal static PreparedNegative Relabel(PreparedNegative n, DngCameraProfile? profile, bool outputReferred) => new()
    {
        Stage3 = n.Stage3,
        Mask = n.Mask,
        Profile = profile,
        Shared = n.Shared,
        Orientation = n.Orientation,
        OutputReferred = outputReferred,
        UncroppedBounds = n.UncroppedBounds,
        CropOffsetX = n.CropOffsetX,
        CropOffsetY = n.CropOffsetY,
        Stage3OriginX = n.Stage3OriginX,
        Stage3OriginY = n.Stage3OriginY,
        SemanticMasks = n.SemanticMasks,
    };

    private static DecodedImage Render(PreparedNegative n, RenderSettings settings) =>
        new((int)n.Stage3.Bounds.W, (int)n.Stage3.Bounds.H, DngRenderer.RenderRgb8(n, settings));

    private static RenderSettings Composed(PreparedNegative n, RenderSettings settings, Func<double, double> curve) =>
        settings with { ProfileOverride = ProfileToneCurve.WithGammaCurve(n, settings, curve) };

    private void AssertSameRender(string label, PreparedNegative n, RenderSettings settings)
    {
        var stats = ImageDiff.Compare(Render(n, settings), Render(n, Composed(n, settings, x => x)));
        output.WriteLine($"{label}: max {stats.Max}, mean {stats.Mean:0.00000}");
        Assert.True(stats.Max <= 1, $"{label}: max {stats.Max}, mean {stats.Mean:0.000}");
    }

    [GoldenTheory]
    [InlineData("21_orientation_1")] // profile without a curve: ACR3 default
    [InlineData("16_synthetic_rgbtables_background")] // ACR3 default with RGB tables
    [InlineData("14_hdr_sdr_profiles")] // the profile's own 64-point curve
    [InlineData("04_PGTM2_per_profile")] // the profile's own 2-point curve, with a gain table map
    public void Identity_curve_renders_as_the_plain_render(string sample) =>
        AssertSameRender(sample, Prepare(sample), new RenderSettings());

    [GoldenFact]
    public void Identity_curve_renders_as_the_plain_render_for_an_output_referred_file()
    {
        var golden = Prepare("21_orientation_1");
        var n = Relabel(golden, golden.Profile, outputReferred: true);
        Assert.Null(n.Profile!.ToneCurve);
        Assert.False(DngRenderer.IsHdrOutput(n, new RenderSettings()));
        AssertSameRender("output-referred", n, new RenderSettings());
    }

    [GoldenFact]
    public void A_looks_curve_is_applied_once()
    {
        var look = new CreativeLook("test", null, [(0.0, 0.0), (0.5, 0.7), (1.0, 1.0)]);
        AssertSameRender("look", Prepare("21_orientation_1"), new RenderSettings(Look: look));
    }

    [GoldenFact]
    public void The_curve_is_composed_after_the_base_curve_on_gamma_values()
    {
        var n = Prepare("21_orientation_1");
        var settings = new RenderSettings();
        var points = ProfileToneCurve.WithGammaCurve(n, settings, Math.Sqrt).ToneCurve!;
        var basePoints = DngRenderer.BuildInputs(n, settings).CurvePoints;

        foreach (var (x, y) in points)
        {
            double expected = Stage3Renderer.SrgbLinear(
                Math.Sqrt(Stage3Renderer.SrgbGamma(HdrToneMapper.EvaluateCurve(x, basePoints))));
            Assert.Equal(expected, y, 1e-12);
        }
    }

    [GoldenFact]
    public void Points_span_zero_to_one_and_never_turn_back()
    {
        var n = Prepare("21_orientation_1");
        var points = ProfileToneCurve.WithGammaCurve(n, new RenderSettings(), x => 1.5 * Math.Sin(7 * x) - 0.2).ToneCurve!;

        Assert.Equal(0.0, points[0].Input);
        Assert.Equal(1.0, points[^1].Input);
        for (int i = 0; i < points.Length; i++)
        {
            Assert.InRange(points[i].Output, 0.0, 1.0);
            if (i == 0) continue;
            Assert.True(points[i].Input > points[i - 1].Input);
            Assert.True(points[i].Output >= points[i - 1].Output);
        }
    }

    [GoldenFact]
    public void A_brightening_curve_brightens_the_render()
    {
        var n = Prepare("21_orientation_1");
        var settings = new RenderSettings();
        double plain = Render(n, settings).Pixels.Average(b => (double)b);
        double over = Render(n, Composed(n, settings, Math.Sqrt)).Pixels.Average(b => (double)b);
        Assert.True(over > plain, $"{over} <= {plain}");
    }

    [GoldenFact]
    public void The_source_profile_is_not_changed()
    {
        var n = Prepare("14_hdr_sdr_profiles");
        var curve = n.Profile!.ToneCurve!;
        var before = curve.ToArray();

        var copy = ProfileToneCurve.WithGammaCurve(n, new RenderSettings(), Math.Sqrt);

        Assert.NotSame(n.Profile, copy);
        Assert.Same(curve, n.Profile.ToneCurve);
        Assert.Equal(before, curve);
    }

    [GoldenFact]
    public void A_profile_override_is_the_profile_that_is_copied()
    {
        var n = Prepare("21_orientation_1");
        var replacement = n.Profile!.CopyForEdit();
        replacement.Name = "replacement";

        var copy = ProfileToneCurve.WithGammaCurve(n, new RenderSettings(ProfileOverride: replacement), x => x);

        Assert.Equal("replacement", copy.Name);
        Assert.NotSame(replacement, copy);
        Assert.Null(replacement.ToneCurve);
    }

    [GoldenFact]
    public void An_hdr_profile_is_rejected()
    {
        var golden = Prepare("21_orientation_1");
        var hdr = golden.Profile!.CopyForEdit();
        hdr.DynamicRange = ProfileDynamicRange.HighDynamicRange;
        var n = Relabel(golden, hdr, outputReferred: false);
        Assert.Throws<InvalidOperationException>(() => ProfileToneCurve.WithGammaCurve(n, new RenderSettings(), x => x));
    }

    [GoldenFact]
    public void No_profile_is_rejected()
    {
        var n = Relabel(Prepare("21_orientation_1"), profile: null, outputReferred: false);
        Assert.Throws<InvalidOperationException>(() => ProfileToneCurve.WithGammaCurve(n, new RenderSettings(), x => x));
    }
}
