using System.Text;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Tone;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Develop.Tone;

public sealed class ToneCurveDevelopTests(ITestOutputHelper output) : IDisposable
{
    private const string Master = "ToneCurvePV2012";
    private static readonly string[] Lifted = ["0, 0", "128, 64", "255, 255"];
    private static readonly DngDecodeOptions Develop = new(ApplyXmpDevelop: true, LookDirectories: []);

    private readonly string _dir = Directory.CreateTempSubdirectory("mige-curve-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static PreparedNegative Prepare(string sample)
    {
        using var stream = File.OpenRead(GoldenData.SamplePath(sample));
        return DngDevelop.Prepare(stream);
    }

    private static string Packet(string attributes, string[]? points) => $"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:ProcessVersion="15.4" {attributes}>
        {(points is null ? "" : $"<crs:{Master}><rdf:Seq>{string.Concat(points.Select(p => $"<rdf:li>{p}</rdf:li>"))}</rdf:Seq></crs:{Master}>")}
        </rdf:Description></rdf:RDF></x:xmpmeta>
        """;

    private static DevelopSettings Xmp(string attributes, params string[] points) =>
        DevelopSettings.Parse(Encoding.UTF8.GetBytes(Packet(attributes, points.Length == 0 ? null : points)));

    private static DevelopPlan Plan(PreparedNegative n, DevelopSettings settings) => DevelopRenderer.Plan(n, settings, Develop);

    private static DecodedImage Render(PreparedNegative n, DevelopSettings settings, IRenderBackend? backend = null) =>
        DngDevelop.Render(n, settings, Develop, backend, note => Assert.Fail(note));

    private static Func<double, double> PointCurve(DevelopSettings settings) => ToneCurvePanel.Point(settings, Master, out _)!;

    private static void AssertOverride(PreparedNegative n, Func<double, double> curve, DevelopPlan plan) =>
        Assert.Equal(ProfileToneCurve.WithGammaCurve(n, new RenderSettings(), curve).ToneCurve!, plan.Settings.ProfileOverride!.ToneCurve!);

    [GoldenFact]
    public void Point_curve_gives_an_override_and_is_not_reported()
    {
        var n = Prepare("21_orientation_1");
        var settings = Xmp("", Lifted);

        var plan = Plan(n, settings);

        AssertOverride(n, PointCurve(settings), plan);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    [GoldenFact]
    public void Parametric_alone_gives_an_override_and_is_not_reported()
    {
        var n = Prepare("21_orientation_1");
        var settings = Xmp("""crs:ParametricLights="-28" crs:ParametricHighlights="-28" """);

        var plan = Plan(n, settings);

        AssertOverride(n, ToneCurvePanel.Parametric(settings, DevelopTuning.Defaults, out _)!, plan);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    [GoldenFact]
    public void In_range_parametric_values_get_no_clamp_note()
    {
        var plan = Plan(Prepare("21_orientation_1"), Xmp("""crs:ParametricShadows="-100" crs:ParametricHighlights="100" """));

        Assert.Empty(plan.Notes);
    }

    [GoldenFact]
    public void Out_of_range_parametric_values_are_clamped_with_a_note()
    {
        var n = Prepare("21_orientation_1");

        var plan = Plan(n, Xmp("""crs:ParametricShadows="-300" crs:ParametricLights="150" """));

        Assert.Equal(["ParametricShadows -300 clamped to -100", "ParametricLights 150 clamped to 100"], plan.Notes);
        Assert.Empty(plan.Unapplied);
        var limit = Xmp("""crs:ParametricShadows="-100" crs:ParametricLights="100" """);
        AssertOverride(n, ToneCurvePanel.Parametric(limit, DevelopTuning.Defaults, out _)!, plan);
    }

    [GoldenFact]
    public void Clamp_note_is_not_given_when_the_parametric_curve_is_declined()
    {
        var n = ProfileToneCurveTests.Relabel(Prepare("21_orientation_1"), profile: null, outputReferred: false);

        var plan = Plan(n, Xmp("""crs:ParametricShadows="-300" """));

        Assert.Equal(["ParametricShadows"], plan.Unapplied);
        Assert.Equal("tone curve not applied: no camera profile", Assert.Single(plan.Notes));
    }

    [GoldenFact]
    public void Identity_point_curve_and_zero_parametric_give_no_override()
    {
        var n = Prepare("21_orientation_1");
        var settings = Xmp("""crs:ParametricShadows="0" crs:ParametricLights="0" """, "0, 0", "128, 128", "255, 255");

        var plan = Plan(n, settings);

        Assert.Null(plan.Settings.ProfileOverride);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
        Assert.Equal(Render(n, DevelopSettings.Empty).Pixels, Render(n, settings).Pixels);
    }

    // The order of the global curves, without the local share of Shadows2012.
    private static readonly DevelopTuning GlobalOnly = DevelopTuning.Defaults.With("Local.ToneBlend", 0);

    [GoldenFact]
    public void Point_curve_runs_after_the_sliders()
    {
        string path = Path.Combine(_dir, "21_orientation_6.dng");
        File.Copy(GoldenData.SamplePath("21_orientation_6"), path);
        File.WriteAllText(Path.ChangeExtension(path, ".xmp"), Packet("""crs:Shadows2012="+50" """, Lifted));
        DecodedImage actual;
        using (var stream = File.OpenRead(path))
        {
            actual = new DngImageDecoder(null, note => Assert.Fail(note), new(ApplyXmpDevelop: true, LookDirectories: [], Tuning: GlobalOnly))
                .Decode(stream, new DecodeContext(path));
        }

        var n = Prepare("21_orientation_6");
        var settings = Xmp("""crs:Shadows2012="+50" """, Lifted);
        var sliders = ToneSliders.Build(settings, DevelopTuning.Defaults)!;
        var point = PointCurve(settings);
        DecodedImage Expected(Func<double, double> curve)
        {
            var render = new RenderSettings { ProfileOverride = ProfileToneCurve.WithGammaCurve(n, new RenderSettings(), curve) };
            var (rgb, width, height) = OrientedImage.Rotate(DngRenderer.RenderRgb8(n, render),
                (int)n.Stage3.Bounds.W, (int)n.Stage3.Bounds.H, 3, DngOrientation.FromTiff(n.Orientation));
            return new DecodedImage(width, height, rgb);
        }

        var inOrder = ImageDiff.Compare(actual, Expected(x => point(sliders(x))));
        var reversed = ImageDiff.Compare(actual, Expected(x => sliders(point(x))));
        output.WriteLine($"in order max {inOrder.Max}, reversed max {reversed.Max}");
        Assert.True(inOrder.Max <= 1, $"max {inOrder.Max}");
        Assert.True(reversed.Max > 2, $"reversed max {reversed.Max}");
    }

    [GoldenFact]
    public void Invalid_point_curve_is_reported_with_its_note()
    {
        var plan = Plan(Prepare("21_orientation_1"), Xmp("", "128, 128"));

        Assert.Null(plan.Settings.ProfileOverride);
        Assert.Equal([Master], plan.Unapplied);
        Assert.Equal("tone curve ToneCurvePV2012 ignored: invalid points", Assert.Single(plan.Notes));
    }

    [GoldenFact]
    public void Invalid_point_curve_stays_reported_when_the_parametric_curve_applies()
    {
        var plan = Plan(Prepare("21_orientation_1"), Xmp("""crs:ParametricDarks="+30" """, "128, 128"));

        Assert.NotNull(plan.Settings.ProfileOverride);
        Assert.Equal([Master], plan.Unapplied);
        Assert.Single(plan.Notes);
    }

    [GoldenFact]
    public void Invalid_splits_are_noted_and_the_curve_still_applies()
    {
        var plan = Plan(Prepare("21_orientation_1"), Xmp("""crs:ParametricDarks="+30" crs:ParametricShadowSplit="80" """));

        Assert.NotNull(plan.Settings.ProfileOverride);
        Assert.Empty(plan.Unapplied);
        Assert.Equal("parametric curve: split points invalid, 25/50/75 used", Assert.Single(plan.Notes));
    }

    [GoldenFact]
    public void Decreasing_master_curve_is_applied_with_a_note()
    {
        var plan = Plan(Prepare("21_orientation_1"), Xmp("", "0, 255", "255, 0"));

        Assert.NotNull(plan.Settings.ProfileOverride);
        Assert.Empty(plan.Unapplied);
        Assert.Equal("tone curve ToneCurvePV2012: decreasing parts flattened", Assert.Single(plan.Notes));
    }

    [GoldenFact]
    public void A_curve_does_not_hide_a_slider_override_that_is_not_applied()
    {
        var overrides = new Dictionary<string, string> { ["Contrast2012"] = "abc", ["ParametricDarks"] = "abc" };
        var settings = Xmp("", Lifted).With(overrides);

        var plan = DevelopRenderer.Plan(Prepare("21_orientation_1"), settings, new(Overrides: overrides));

        Assert.NotNull(plan.Settings.ProfileOverride);
        Assert.Equal(["Contrast2012", "ParametricDarks"], plan.Unapplied);
    }

    private static DevelopPlan PlanWithSetSplit(params (string Name, string Value)[] values)
    {
        var overrides = values.ToDictionary(v => v.Name, v => v.Value);
        return DevelopRenderer.Plan(Prepare("21_orientation_1"), DevelopSettings.Empty.With(overrides), new(Overrides: overrides));
    }

    [GoldenTheory]
    [InlineData("ParametricShadowSplit", "30")]
    [InlineData("ParametricMidtoneSplit", "60")]
    [InlineData("ParametricHighlightSplit", "80")]
    public void A_set_split_with_an_applied_parametric_curve_is_not_reported(string split, string value)
    {
        var plan = PlanWithSetSplit(("ParametricDarks", "20"), (split, value));

        Assert.NotNull(plan.Settings.ProfileOverride);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    [GoldenTheory]
    [InlineData("ParametricShadowSplit", "80")]
    [InlineData("ParametricMidtoneSplit", "10")]
    [InlineData("ParametricHighlightSplit", "abc")]
    public void An_invalid_set_split_is_reported_with_the_fallback_note(string split, string value)
    {
        var plan = PlanWithSetSplit(("ParametricDarks", "20"), (split, value));

        Assert.NotNull(plan.Settings.ProfileOverride);
        Assert.Equal([split], plan.Unapplied);
        Assert.Equal("parametric curve: split points invalid, 25/50/75 used", Assert.Single(plan.Notes));
    }

    [GoldenFact]
    public void A_set_split_without_a_parametric_curve_is_reported()
    {
        var plan = PlanWithSetSplit(("ParametricShadowSplit", "30"));

        Assert.Null(plan.Settings.ProfileOverride);
        Assert.Equal(["ParametricShadowSplit"], plan.Unapplied);
    }

    [GoldenFact]
    public void Hdr_profile_reports_the_curve_and_notes()
    {
        var golden = Prepare("21_orientation_1");
        var hdr = golden.Profile!.CopyForEdit();
        hdr.DynamicRange = ProfileDynamicRange.HighDynamicRange;
        var n = ProfileToneCurveTests.Relabel(golden, hdr, outputReferred: false);

        var plan = Plan(n, Xmp("""crs:ParametricLights="+50" crs:Shadows2012="+50" """, Lifted));

        Assert.Null(plan.Settings.ProfileOverride);
        Assert.Equal(["Shadows2012", "ParametricLights", Master], plan.Unapplied);
        Assert.Equal(["tone sliders not applied: HDR profile", "tone curve not applied: HDR profile"], plan.Notes);
    }

    [GoldenFact]
    public void No_camera_profile_reports_the_curve_and_notes()
    {
        var n = ProfileToneCurveTests.Relabel(Prepare("21_orientation_1"), profile: null, outputReferred: false);

        var plan = Plan(n, Xmp("", Lifted));

        Assert.Null(plan.Settings.ProfileOverride);
        Assert.Equal([Master], plan.Unapplied);
        Assert.Equal("tone curve not applied: no camera profile", Assert.Single(plan.Notes));
    }

    [GpuTheory]
    [InlineData("21_orientation_6")]
    [InlineData("16_synthetic_rgbtables_background")]
    public void Gpu_accepts_and_matches_cpu_within_2_codes(string sample)
    {
        var n = Prepare(sample);
        var settings = Xmp("""
            crs:ParametricLights="+50" crs:Contrast2012="+5" crs:Highlights2012="-60" crs:Shadows2012="+50"
            crs:Whites2012="+10" crs:Blacks2012="-30"
            """, Lifted);
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");

        var plan = Plan(n, settings);
        Assert.NotNull(plan.Settings.ProfileOverride);
        Assert.True(gpu.CanRender(n, plan.Settings), "GPU backend declines the tone curve plan");

        var stats = ImageDiff.Compare(Render(n, settings, gpu), Render(n, settings));
        output.WriteLine($"{sample}: max {stats.Max}, mean {stats.Mean:0.00000}, p99 {stats.P99}");
        Assert.True(stats.Max <= 2, $"{sample}: GPU vs CPU max {stats.Max}, mean {stats.Mean:0.000}");
    }
}
