using System.Text;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Codecs.Dng.Develop.Tone;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Develop.Color;

public sealed class HslDevelopTests(ITestOutputHelper output) : IDisposable
{
    private static readonly DngDecodeOptions Develop = new(ApplyXmpDevelop: true, LookDirectories: []);

    private readonly string _dir = Directory.CreateTempSubdirectory("mige-hsl-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static PreparedNegative Prepare(string sample)
    {
        using var stream = File.OpenRead(GoldenData.SamplePath(sample));
        return DngDevelop.Prepare(stream);
    }

    private static string Packet(string attributes, string curve = "") => $"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {attributes}>
        {curve}
        </rdf:Description></rdf:RDF></x:xmpmeta>
        """;

    private static DevelopSettings Xmp(string attributes, string curve = "") =>
        DevelopSettings.Parse(Encoding.UTF8.GetBytes(Packet(attributes, curve)));

    // Decodes a temp copy of the sample with a sidecar.
    private DecodedImage Decode(string sample, string? attributes)
    {
        string path = Path.Combine(_dir, sample + ".dng");
        File.Copy(GoldenData.SamplePath(sample), path, overwrite: true);
        string sidecar = Path.ChangeExtension(path, ".xmp");
        File.Delete(sidecar);
        if (attributes is not null) File.WriteAllText(sidecar, Packet(attributes));
        using var stream = File.OpenRead(path);
        return new DngImageDecoder(null, note => Assert.DoesNotContain("Adjustment", note), Develop)
            .Decode(stream, new DecodeContext(path));
    }

    private static double MeanSpread(DecodedImage image)
    {
        long sum = 0;
        for (int i = 0; i < image.Pixels.Length; i += 3)
        {
            byte r = image.Pixels[i], g = image.Pixels[i + 1], b = image.Pixels[i + 2];
            sum += Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b));
        }

        return sum / (image.Pixels.Length / 3.0);
    }

    [GoldenFact]
    public void Hsl_gives_a_look_table_override_and_is_not_reported()
    {
        var plan = DevelopRenderer.Plan(Prepare("21_orientation_1"),
            Xmp("""crs:HueAdjustmentRed="+40" crs:SaturationAdjustmentBlue="-50" crs:LuminanceAdjustmentGreen="+30" """), Develop);

        Assert.NotNull(plan.Settings.ProfileOverride?.LookTable);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    // A look table has no gamma-space placement, so HSL applies on an HDR profile too (M4's HDR test, for
    // the colour sliders: ColorDevelopTests.Hdr_profile_applies_colour).
    [GoldenFact]
    public void Hdr_profile_applies_hsl()
    {
        var golden = Prepare("21_orientation_1");
        var hdr = golden.Profile!.CopyForEdit();
        hdr.DynamicRange = ProfileDynamicRange.HighDynamicRange;
        var n = PreparedNegatives.WithProfile(golden, hdr);
        Assert.True(DngRenderer.IsHdrOutput(n, new RenderSettings()));

        var plan = DevelopRenderer.Plan(n, Xmp("""crs:HueAdjustmentRed="+40" crs:SaturationAdjustmentBlue="-50" """), Develop);

        Assert.NotNull(plan.Settings.ProfileOverride?.LookTable);
        Assert.NotSame(n.Profile!.LookTable, plan.Settings.ProfileOverride!.LookTable);
        Assert.Empty(plan.Unapplied);
        Assert.Equal("HSL on an HDR profile: applied, but not checked against Camera Raw", Assert.Single(plan.Notes));
    }

    // The render pins it end to end: on an HDR profile HSL changes the CPU render.
    [GoldenFact]
    public void Hsl_on_an_hdr_profile_is_applied_on_the_cpu()
    {
        var golden = Prepare("21_orientation_1");
        var hdr = golden.Profile!.CopyForEdit();
        hdr.DynamicRange = ProfileDynamicRange.HighDynamicRange;
        var n = PreparedNegatives.WithProfile(golden, hdr);
        var notes = new List<string>();

        var image = DngDevelop.Render(n, Xmp("""crs:HueAdjustmentRed="+40" crs:SaturationAdjustmentBlue="-50" """), Develop, null, notes.Add);

        var plainNotes = new List<string>();
        var plain = DngDevelop.Render(n, DevelopSettings.Empty, Develop, null, plainNotes.Add);
        Assert.NotEqual(plain.Pixels, image.Pixels);
        Assert.Equal(["HSL on an HDR profile: applied, but not checked against Camera Raw"], notes.Except(plainNotes));
    }

    [GoldenFact]
    public void Hsl_composes_with_saturation_and_vibrance()
    {
        var n = Prepare("21_orientation_1");
        var settings = Xmp("""crs:Saturation="20" crs:Vibrance="30" crs:HueAdjustmentRed="30" """);

        var plan = DevelopRenderer.Plan(n, settings, Develop);

        // Plan order: the colour sliders' edit, then HSL's, each composed into the table before it.
        var tuning = DevelopTuning.Defaults;
        var expected = LookTableBuilder.Compose(
            LookTableBuilder.Compose(n.Profile!.LookTable, ColorSliders.Build(settings, tuning)!), HslAdjust.Edit(settings, tuning)!);
        var actual = plan.Settings.ProfileOverride!.LookTable!;
        Assert.Equal((expected.HueDivisions, expected.SatDivisions, expected.ValDivisions),
            (actual.HueDivisions, actual.SatDivisions, actual.ValDivisions));
        Assert.Equal(Data(expected), Data(actual));
        // Both edits are in the table. Their order does not show in it: each is evaluated at the cell's own hue
        // and saturation, so shifts add and scales multiply.
        var colourOnly = LookTableBuilder.Compose(n.Profile!.LookTable, ColorSliders.Build(settings, tuning)!);
        var hslOnly = LookTableBuilder.Compose(n.Profile!.LookTable, HslAdjust.Edit(settings, tuning)!);
        Assert.NotEqual(Data(colourOnly), Data(actual));
        Assert.NotEqual(Data(hslOnly), Data(actual));
        var reversed = LookTableBuilder.Compose(hslOnly, ColorSliders.Build(settings, tuning)!);
        Assert.Equal(Data(reversed), Data(actual));
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    private static float[] Data(HueSatMap map)
    {
        var data = new float[map.EntryCount * 3];
        map.CopyTo(data);
        return data;
    }

    [GoldenFact]
    public void Zero_override_wins_over_xmp()
    {
        var overrides = new Dictionary<string, string> { ["HueAdjustmentRed"] = "0" };
        var settings = Xmp("""crs:HueAdjustmentRed="+20" """).With(overrides);

        var plan = DevelopRenderer.Plan(Prepare("21_orientation_1"), settings, new(Overrides: overrides));

        Assert.Null(plan.Settings.ProfileOverride);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    [GoldenFact]
    public void Zero_hsl_with_a_parametric_curve_adds_no_look_table_edit()
    {
        var n = Prepare("21_orientation_1");

        var plan = DevelopRenderer.Plan(n, Xmp("""crs:ParametricDarks="+30" crs:HueAdjustmentRed="0" """), Develop);

        Assert.Same(n.Profile!.LookTable, plan.Settings.ProfileOverride!.LookTable);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    [GoldenFact]
    public void A_set_value_that_is_not_a_number_stays_reported()
    {
        var overrides = new Dictionary<string, string> { ["HueAdjustmentBlue"] = "abc" };
        var settings = Xmp("""crs:HueAdjustmentRed="+20" """).With(overrides);

        var plan = DevelopRenderer.Plan(Prepare("21_orientation_1"), settings, new(Overrides: overrides));

        Assert.Equal(["HueAdjustmentBlue"], plan.Unapplied);
    }

    [GoldenFact]
    public void No_profile_reports_and_notes()
    {
        var n = PreparedNegatives.WithProfile(Prepare("21_orientation_1"), null);

        var plan = DevelopRenderer.Plan(n, Xmp("""crs:HueAdjustmentRed="+40" crs:LuminanceAdjustmentBlue="-10" """), Develop);

        Assert.Null(plan.Settings.ProfileOverride);
        Assert.Equal(["HueAdjustmentRed", "LuminanceAdjustmentBlue"], plan.Unapplied);
        Assert.Equal("HSL not applied: no camera profile", Assert.Single(plan.Notes));
    }

    [GoldenFact]
    public void In_range_hsl_values_get_no_clamp_note()
    {
        var plan = DevelopRenderer.Plan(Prepare("21_orientation_1"),
            Xmp("""crs:HueAdjustmentRed="100" crs:SaturationAdjustmentBlue="-100" """), Develop);

        Assert.Empty(plan.Notes);
    }

    [GoldenFact]
    public void Out_of_range_hsl_values_are_clamped_with_a_note()
    {
        var n = Prepare("21_orientation_1");

        var plan = DevelopRenderer.Plan(n, Xmp("""crs:HueAdjustmentRed="500" crs:LuminanceAdjustmentBlue="-150" """), Develop);

        Assert.Equal(["HueAdjustmentRed 500 clamped to 100", "LuminanceAdjustmentBlue -150 clamped to -100"], plan.Notes);
        Assert.Empty(plan.Unapplied);
        var limit = DevelopRenderer.Plan(n, Xmp("""crs:HueAdjustmentRed="100" crs:LuminanceAdjustmentBlue="-100" """), Develop);
        Assert.Equal(Data(limit.Settings.ProfileOverride!.LookTable!), Data(plan.Settings.ProfileOverride!.LookTable!));
    }

    [GoldenFact]
    public void Clamp_note_is_not_given_when_hsl_is_declined()
    {
        var n = PreparedNegatives.WithProfile(Prepare("21_orientation_1"), null);

        var plan = DevelopRenderer.Plan(n, Xmp("""crs:HueAdjustmentRed="500" """), Develop);

        Assert.Equal("HSL not applied: no camera profile", Assert.Single(plan.Notes));
    }

    [GoldenFact]
    public void Clamp_note_is_not_given_in_grayscale_where_hsl_has_no_effect()
    {
        var plan = DevelopRenderer.Plan(Prepare("21_orientation_1"),
            Xmp("""crs:ConvertToGrayscale="True" crs:HueAdjustmentRed="500" """), Develop);

        Assert.Empty(plan.Notes);
        Assert.Empty(plan.Unapplied);
    }

    [GoldenFact]
    public void Desaturating_every_band_gives_grey()
    {
        string attributes = string.Concat(HueBands.Names.Select(band => $"""crs:SaturationAdjustment{band}="-100" """));

        double before = MeanSpread(Decode("21_orientation_6", null));
        double after = MeanSpread(Decode("21_orientation_6", attributes));

        output.WriteLine($"mean channel spread: {before:0.000} -> {after:0.000}");
        Assert.True(after < 2, $"mean spread {after:0.000}");
    }

    [GoldenFact]
    public void Hsl_composes_with_the_tone_curve_override()
    {
        var n = Prepare("21_orientation_1");
        const string curve = "<crs:ToneCurvePV2012><rdf:Seq><rdf:li>0, 0</rdf:li><rdf:li>128, 64</rdf:li><rdf:li>255, 255</rdf:li></rdf:Seq></crs:ToneCurvePV2012>";
        var toneOnly = DevelopRenderer.Plan(n, Xmp("", curve), Develop).Settings.ProfileOverride!;

        var plan = DevelopRenderer.Plan(n, Xmp("""crs:HueAdjustmentRed="+40" """, curve), Develop);

        var profile = plan.Settings.ProfileOverride!;
        Assert.Equal(toneOnly.ToneCurve!, profile.ToneCurve!);
        Assert.NotNull(profile.LookTable);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    [GpuTheory]
    [InlineData("21_orientation_6")]
    public void Gpu_accepts_and_matches_cpu_within_2_codes(string sample)
    {
        var n = Prepare(sample);
        var settings = Xmp("""crs:HueAdjustmentRed="+40" crs:SaturationAdjustmentBlue="-50" crs:LuminanceAdjustmentGreen="+30" """);
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");

        // The GPU must accept this plan, or the comparison below would be CPU against CPU.
        var plan = DevelopRenderer.Plan(n, settings, Develop);
        Assert.NotNull(plan.Settings.ProfileOverride?.LookTable);
        Assert.True(gpu.CanRender(n, plan.Settings), "GPU backend declines the HSL plan");

        static void Note(string note)
        {
            if (note.Contains(DngDevelop.GpuFallbackMarker)) Assert.Fail(note);
        }

        var stats = ImageDiff.Compare(DngDevelop.Render(n, settings, Develop, gpu, Note), DngDevelop.Render(n, settings, Develop, null, Note));
        output.WriteLine($"{sample}: max {stats.Max}, mean {stats.Mean:0.00000}, p99 {stats.P99}");
        Assert.True(stats.Max <= 2, $"{sample}: GPU vs CPU max {stats.Max}, mean {stats.Mean:0.000}");
    }
}
