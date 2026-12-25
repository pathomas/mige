using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Local;
using Mige.Codecs.Dng.Develop.Tone;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Develop.Tone;

public sealed class ToneDevelopTests(ITestOutputHelper output) : IDisposable
{
    // The reference-set medians, and the combination that bends the curve furthest.
    private const string Median = "median";
    private const string Extreme = "extreme";

    private readonly string _dir = Directory.CreateTempSubdirectory("mige-tone-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static PreparedNegative Prepare(string sample)
    {
        using var stream = File.OpenRead(GoldenData.SamplePath(sample));
        return DngDevelop.Prepare(stream);
    }

    private static Dictionary<string, string> Sliders(string combination)
    {
        string[] values = combination == Median ? ["+5", "-60", "+50", "+10", "-30"] : ["+100", "-100", "+100", "+100", "-100"];
        return ToneSliders.Names.Zip(values).ToDictionary(v => v.First, v => v.Second);
    }

    private static DevelopSettings Settings(params (string, string)[] values) =>
        DevelopSettings.Empty.With(values.ToDictionary(v => v.Item1, v => v.Item2));

    private static DevelopPlan Plan(PreparedNegative n, DevelopSettings settings, DevelopTuning? tuning = null) =>
        DevelopRenderer.Plan(n, settings, new(ApplyXmpDevelop: true, LookDirectories: [], Tuning: tuning));

    private static DecodedImage Render(PreparedNegative n, DevelopSettings settings, DngDecodeOptions options, IRenderBackend? backend = null) =>
        DngDevelop.Render(n, settings, options, backend, note => Assert.Fail(note));

    [GoldenFact]
    public void Tone_sliders_give_a_profile_override_and_are_not_reported()
    {
        var n = Prepare("21_orientation_1");
        var settings = DevelopSettings.Empty.With(Sliders(Median));

        var plan = Plan(n, settings);

        // The global curve keeps the share that Local.ToneBlend does not give to the local step.
        var expected = ProfileToneCurve.WithGammaCurve(n, new RenderSettings(),
            ToneSliders.Build(settings, DevelopTuning.Defaults, DevelopTuning.Defaults["Local.ToneBlend"])!);
        Assert.Equal(expected.ToneCurve!, plan.Settings.ProfileOverride!.ToneCurve!);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    [GoldenFact]
    public void Tone_sliders_given_as_overrides_are_not_reported()
    {
        var overrides = Sliders(Median);
        var plan = DevelopRenderer.Plan(Prepare("21_orientation_1"), DevelopSettings.Empty.With(overrides), new(Overrides: overrides));

        Assert.NotNull(plan.Settings.ProfileOverride);
        Assert.Empty(plan.Unapplied);
    }

    [GoldenFact]
    public void The_tuning_in_the_options_shapes_the_curve()
    {
        var n = Prepare("21_orientation_1");
        var settings = Settings(("Contrast2012", "+50"));

        var plain = Plan(n, settings).Settings.ProfileOverride!.ToneCurve!;
        var tuned = Plan(n, settings, DevelopTuning.Defaults.With("Tone.ContrastStrength", 2)).Settings.ProfileOverride!.ToneCurve!;

        Assert.NotEqual(plain, tuned);
    }

    [Fact]
    public void Negative_strengths_reverse_contrast_and_whites()
    {
        var settings = Settings(("Contrast2012", "+100"), ("Whites2012", "+100"));
        double pivot = DevelopTuning.Defaults["Tone.ContrastPivot"], step = 1.0 / 1024;
        Func<double, double> Curve(double contrast, double whites) => ToneSliders.Build(settings,
            DevelopTuning.Defaults.With("Tone.ContrastStrength", contrast).With("Tone.WhitesStrength", whites))!;
        double Slope(Func<double, double> f) => (f(pivot + step) - f(pivot - step)) / (2 * step);

        var reversed = Curve(-0.45, -0.286);

        Assert.True(Slope(reversed) < 1, $"slope {Slope(reversed)}");
        Assert.True(reversed(1.0) < 1.0, $"white {reversed(1.0)}");
        double previous = 0;
        for (int i = 0; i <= 1024; i++)
        {
            double y = reversed(i * step);
            Assert.InRange(y, previous, 1); // also fails on NaN
            previous = y;
        }

        var forward = Curve(0.45, 0.286);
        Assert.True(Slope(forward) > 1, $"slope {Slope(forward)}");

        // Contrast alone: Whites by itself moves the slope across 1, which would hide a wrong Contrast sign.
        Func<double, double> ContrastOnly(double strength) => ToneSliders.Build(Settings(("Contrast2012", "+100")),
            DevelopTuning.Defaults.With("Tone.ContrastStrength", strength))!;
        double flatter = Slope(ContrastOnly(-0.45)), steeper = Slope(ContrastOnly(0.45));
        Assert.True(flatter < 1, $"slope {flatter}");
        Assert.True(steeper > 1, $"slope {steeper}");
    }

    [GoldenFact]
    public void All_zero_gives_no_override()
    {
        var plan = Plan(Prepare("21_orientation_1"), Settings(("Contrast2012", "0"), ("Whites2012", "0")));

        Assert.Null(plan.Settings.ProfileOverride);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    [GoldenFact]
    public void Override_to_zero_wins_over_xmp()
    {
        var overrides = new Dictionary<string, string> { ["Contrast2012"] = "0" };
        var settings = Settings(("Contrast2012", "+5")).With(overrides);

        var plan = DevelopRenderer.Plan(Prepare("21_orientation_1"), settings, new(Overrides: overrides));

        Assert.Null(plan.Settings.ProfileOverride);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    [GoldenFact]
    public void Hdr_profile_reports_and_notes()
    {
        var golden = Prepare("21_orientation_1");
        var hdr = golden.Profile!.CopyForEdit();
        hdr.DynamicRange = ProfileDynamicRange.HighDynamicRange;
        var n = ProfileToneCurveTests.Relabel(golden, hdr, outputReferred: false);

        var plan = Plan(n, Settings(("Contrast2012", "+5"), ("Shadows2012", "+50")));

        Assert.Null(plan.Settings.ProfileOverride);
        Assert.Equal(["Contrast2012", "Shadows2012"], plan.Unapplied);
        Assert.Equal("tone sliders not applied: HDR profile", Assert.Single(plan.Notes));
    }

    [GoldenFact]
    public void No_camera_profile_reports_and_notes()
    {
        var n = ProfileToneCurveTests.Relabel(Prepare("21_orientation_1"), profile: null, outputReferred: false);

        var plan = Plan(n, Settings(("Blacks2012", "-30")));

        Assert.Null(plan.Settings.ProfileOverride);
        Assert.Equal(["Blacks2012"], plan.Unapplied);
        Assert.Equal("tone sliders not applied: no camera profile", Assert.Single(plan.Notes));
    }

    [GoldenFact]
    public void Out_of_range_tone_value_is_noted_once()
    {
        var n = Prepare("21_orientation_1");

        var plan = Plan(n, Settings(("Contrast2012", "150")));

        Assert.Equal("Contrast2012 150 clamped to 100", Assert.Single(plan.Notes));
        Assert.Equal(Plan(n, Settings(("Contrast2012", "100"))).Settings.ProfileOverride!.ToneCurve!,
            plan.Settings.ProfileOverride!.ToneCurve!);
    }

    [GoldenFact]
    public void Out_of_range_highlights_are_noted_once()
    {
        // Highlights2012 is read by the global curve and by LocalToneStep; the clamp is noted once.
        var plan = Plan(Prepare("21_orientation_1"), Settings(("Highlights2012", "150")));

        Assert.Equal("Highlights2012 150 clamped to 100", Assert.Single(plan.Notes));
        // Without this step (Local.ToneBlend 0) there would be only one reader, and nothing to note twice.
        Assert.Contains(plan.PostSteps, step => step is LocalToneStep);
    }

    [GoldenFact]
    public void Non_numeric_tone_value_gets_no_clamp_note()
    {
        var plan = Plan(Prepare("21_orientation_1"), Settings(("Contrast2012", "abc")));

        Assert.DoesNotContain(plan.Notes, note => note.Contains("clamped"));
    }

    [GoldenFact]
    public void Clamp_note_is_not_given_when_tone_is_declined()
    {
        var n = ProfileToneCurveTests.Relabel(Prepare("21_orientation_1"), profile: null, outputReferred: false);

        var plan = Plan(n, Settings(("Contrast2012", "150")));

        Assert.Equal("tone sliders not applied: no camera profile", Assert.Single(plan.Notes));
    }

    [GpuFact]
    public void Look_and_tone_together()
    {
        var n = Prepare("21_orientation_1");

        var plan = DevelopRenderer.Plan(n, WithInlineLook("""crs:Contrast2012="50" """), new(ApplyXmpDevelop: true, LookDirectories: []));

        // The look is set, and the one profile override carries the tone curve, built as without the look.
        Assert.NotNull(plan.Settings.Look?.Table);
        var toneOnly = Plan(n, Settings(("Contrast2012", "50")));
        Assert.Equal(toneOnly.Settings.ProfileOverride!.ToneCurve!, plan.Settings.ProfileOverride!.ToneCurve!);
        // The override keeps the profile's own look table: the look is not composed into it as well.
        Assert.Same(n.Profile!.LookTable, plan.Settings.ProfileOverride!.LookTable);
        Assert.Empty(plan.Notes);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Unrecognised);
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");
        Assert.True(gpu.CanRender(n, plan.Settings), "GPU backend declines a plan with a look and a tone curve");
    }

    // A packet with the given crs: attributes and crs:Look naming a small inline look table (crs:Table_<digest>).
    private static DevelopSettings WithInlineLook(string crsAttributes)
    {
        var data = new float[4 * 3 * 1 * 3];
        for (int i = 0; i < data.Length; i += 3) { data[i] = 10 * (i % 5); data[i + 1] = 1.2f; data[i + 2] = 0.9f; }
        var table = new XmpLookTable(new HueSatMap(4, 3, 1, data), 1.0, 1.0, 0);
        string digest = XmpBigTable.Digest(table);
        return DevelopSettings.Parse(System.Text.Encoding.UTF8.GetBytes($"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {crsAttributes}
             crs:Table_{digest}="{XmpBigTable.EncodeLookTable(table)}">
            <crs:Look><rdf:Description crs:Name="Mige Test Look" crs:Amount="1"><crs:Parameters>
            <rdf:Description crs:LookTable="{digest}"/></crs:Parameters></rdf:Description></crs:Look>
            </rdf:Description></rdf:RDF></x:xmpmeta>
            """));
    }

    [GoldenFact]
    public void Decode_with_tone_sliders_differs_from_without()
    {
        string path = Path.Combine(_dir, "21_orientation_1.dng");
        File.Copy(GoldenData.SamplePath("21_orientation_1"), path);
        DecodedImage Decode()
        {
            using var stream = File.OpenRead(path);
            var decoder = new DngImageDecoder(null, note => Assert.Fail(note), new(ApplyXmpDevelop: true));
            return decoder.Decode(stream, new DecodeContext(path));
        }

        var without = Decode();
        File.WriteAllText(Path.ChangeExtension(path, ".xmp"), """
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:Shadows2012="+50"/>
            </rdf:RDF></x:xmpmeta>
            """);

        Assert.NotEqual(without.Pixels, Decode().Pixels);
    }

    [GoldenTheory]
    [InlineData("21_orientation_6")]
    [InlineData("14_hdr_sdr_profiles")] // the profile's own tone curve
    public void An_extreme_combination_renders(string sample)
    {
        var n = Prepare(sample);
        var settings = DevelopSettings.Empty.With(Sliders(Extreme));
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []);

        var points = Plan(n, settings).Settings.ProfileOverride!.ToneCurve!;
        for (int i = 0; i < points.Length; i++)
        {
            Assert.InRange(points[i].Output, i == 0 ? 0 : points[i - 1].Output, 1); // also fails on NaN
        }

        var image = Render(n, settings, options);
        Assert.NotEqual(Render(n, DevelopSettings.Empty, options).Pixels, image.Pixels);
    }

    [GpuTheory]
    [InlineData("21_orientation_6", Median)]
    [InlineData("21_orientation_6", Extreme)]
    [InlineData("14_hdr_sdr_profiles", Median)]
    [InlineData("14_hdr_sdr_profiles", Extreme)]
    public void Gpu_accepts_and_matches_cpu_within_2_codes(string sample, string combination)
    {
        var n = Prepare(sample);
        var settings = DevelopSettings.Empty.With(Sliders(combination));
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []);
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");

        // The GPU must accept this plan, or the comparison below would be CPU against CPU.
        var plan = DevelopRenderer.Plan(n, settings, options);
        Assert.NotNull(plan.Settings.ProfileOverride);
        Assert.True(gpu.CanRender(n, plan.Settings), "GPU backend declines the tone curve plan");

        // Render fails the test on any note, so a GPU failure cannot fall back to the CPU unnoticed.
        var stats = ImageDiff.Compare(Render(n, settings, options, gpu), Render(n, settings, options));
        output.WriteLine($"{sample} {combination}: max {stats.Max}, mean {stats.Mean:0.00000}, p99 {stats.P99}");
        Assert.True(stats.Max <= 2, $"{sample} {combination}: GPU vs CPU max {stats.Max}, mean {stats.Mean:0.000}");
    }
}
