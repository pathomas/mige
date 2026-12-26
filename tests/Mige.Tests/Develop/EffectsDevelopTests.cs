using System.Text;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Codecs.Dng.Develop.Detail;
using Mige.Codecs.Dng.Develop.Effects;
using Mige.Codecs.Dng.Develop.Local;
using Mige.Codecs.Dng.Develop.Tone;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;
using Mige.Tests.Develop.Color;
using Mige.Tests.Develop.Post;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Develop;

/// <summary>The M9 effects through the decoder, with a sidecar next to a copy of a golden sample.</summary>
public sealed class EffectsDevelopTests(ITestOutputHelper output) : IDisposable
{
    private const string Sample = "21_orientation_1";

    private readonly string _dir = Directory.CreateTempSubdirectory("mige-effects-").FullName;
    private int _copies;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private DecodedImage Decode(string crsAttributes, List<string>? notes = null) =>
        Decode(Decoder(notes), Copy(crsAttributes));

    private static DngImageDecoder Decoder(List<string>? notes = null, IRenderBackend? backend = null, DevelopTuning? tuning = null) =>
        new(backend, notes is null ? null : notes.Add, new(ApplyXmpDevelop: true, LookDirectories: [], Tuning: tuning));

    private static DecodedImage Decode(DngImageDecoder decoder, string path)
    {
        using var stream = File.OpenRead(path);
        return decoder.Decode(stream, new DecodeContext(path));
    }

    // A copy of the sample, named as given, with a sidecar next to it.
    private string Copy(string crsAttributes, string name = Sample)
    {
        string folder = Path.Combine(_dir, (_copies++).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, name + ".dng");
        File.Copy(GoldenData.SamplePath(Sample), path);
        File.WriteAllText(Path.ChangeExtension(path, ".xmp"), $"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:ProcessVersion="15.4" {crsAttributes}/>
             </rdf:RDF>
            </x:xmpmeta>
            """);
        return path;
    }

    private static DevelopPlan Plan(string crsAttributes, IReadOnlyDictionary<string, string>? overrides = null,
        DevelopTuning? tuning = null)
    {
        using var file = File.OpenRead(GoldenData.SamplePath(Sample));
        using var stream = new DngStream(file, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
        var negative = DngRenderer.Prepare(stream, DngContainer.Parse(stream), DngImageDecoder.CreateCodecRegistry());
        var settings = TestImages.Settings(crsAttributes);
        if (overrides is not null) settings = settings.With(overrides);
        return DevelopRenderer.Plan(negative, settings, new(ApplyXmpDevelop: true, Overrides: overrides, LookDirectories: [], Tuning: tuning));
    }

    [GoldenFact]
    public void Vignette_is_applied_and_not_reported()
    {
        const string vignette = """crs:PostCropVignetteAmount="-50" """;
        var notes = new List<string>();

        Assert.NotEqual(Decode("").Pixels, Decode(vignette, notes).Pixels);
        Assert.Empty(notes);
        Assert.Empty(Plan(vignette).Unapplied);
    }

    [GoldenFact]
    public void Vignette_override_is_not_reported()
    {
        var overrides = new Dictionary<string, string> { ["PostCropVignetteAmount"] = "-50" };

        var plan = Plan("", overrides);

        Assert.Empty(plan.Unapplied);
        Assert.IsType<VignetteStep>(Assert.Single(plan.PostSteps));
    }

    [GoldenFact]
    public void Unknown_style_keeps_the_amount_reported()
    {
        var plan = Plan("""crs:PostCropVignetteAmount="-50" crs:PostCropVignetteStyle="4" """);

        Assert.Equal(["PostCropVignetteAmount"], plan.Unapplied);
        Assert.Contains("post-crop vignette not applied: unknown style 4", plan.Notes);
        Assert.Empty(plan.PostSteps);
    }

    [GoldenFact]
    public void Vignette_centre_is_the_crop_centre()
    {
        const string crop = """crs:HasCrop="True" crs:CropTop="0.1" crs:CropLeft="0.4" crs:CropBottom="0.7" crs:CropRight="0.95" """;
        var plain = Decode(crop);
        // Paint overlay scales the gamma values, so the share taken from a pixel is the mask itself.
        var dark = Decode(crop + """ crs:PostCropVignetteAmount="-100" crs:PostCropVignetteStyle="3" """);

        // The share of the light taken from a patch at the middle of a side edge.
        double Taken(int x)
        {
            double before = 0, after = 0;
            for (int y = plain.Height / 2 - 4; y <= plain.Height / 2 + 4; y++)
            {
                for (int i = (y * plain.Width + x) * 3, end = i + 3; i < end; i++)
                {
                    before += plain.Pixels[i];
                    after += dark.Pixels[i];
                }
            }

            return 1 - after / before;
        }

        double left = Taken(0), right = Taken(plain.Width - 1);
        Assert.True(left > 0.3);
        Assert.InRange((left - right) * 255, -2, 2);
    }

    [GoldenFact]
    public void Vignette_modifier_overrides_are_applied_with_the_step()
    {
        var overrides = new Dictionary<string, string>
        {
            ["PostCropVignetteAmount"] = "-50",
            ["PostCropVignetteMidpoint"] = "30",
            ["PostCropVignetteFeather"] = "80",
            ["PostCropVignetteRoundness"] = "20",
            ["PostCropVignetteStyle"] = "2",
            ["PostCropVignetteHighlightContrast"] = "40",
        };

        Assert.Empty(Plan("", overrides).Unapplied);
    }

    [GoldenFact]
    public void Modifier_overrides_without_their_step_are_reported()
    {
        var overrides = new Dictionary<string, string> { ["PostCropVignetteStyle"] = "2", ["GrainSize"] = "60" };

        Assert.Equal(["GrainSize", "PostCropVignetteStyle"], Plan("", overrides).Unapplied);
    }

    [GoldenFact]
    public void Modifier_overrides_at_their_defaults_are_not_reported()
    {
        var overrides = new Dictionary<string, string>
        {
            ["PostCropVignetteStyle"] = "1",
            ["PostCropVignetteRoundness"] = "0",
            ["PostCropVignetteHighlightContrast"] = "0",
            ["GrainSize"] = "25",
            ["GrainFrequency"] = "50",
        };

        Assert.Empty(Plan("", overrides).Unapplied);
    }

    [GoldenFact]
    public void Grain_is_applied_and_not_reported()
    {
        var overrides = new Dictionary<string, string>
        {
            ["GrainAmount"] = "40", ["GrainSize"] = "60", ["GrainFrequency"] = "70",
        };

        var plan = Plan("", overrides);

        Assert.Empty(plan.Unapplied);
        Assert.IsType<GrainStep>(Assert.Single(plan.PostSteps));
    }

    private const string Grain = """crs:GrainAmount="40" """;

    [GoldenFact]
    public void Grain_is_identical_across_runs_and_backends()
    {
        var notes = new List<string>();
        string first = Copy(Grain, "first"), second = Copy(Grain, "second");

        var alone = Decode(Decoder(notes), first);

        Assert.Empty(notes);
        Assert.NotEqual(Decode("").Pixels, alone.Pixels);
        Assert.Equal(alone.Pixels, Decode(Decoder(), first).Pixels);

        // A batch: one decoder, two files.
        var batch = Decoder();
        var batchFirst = Decode(batch, first);
        var batchSecond = Decode(batch, second);
        Assert.Equal(alone.Pixels, batchFirst.Pixels);
        Assert.Equal(Decode(Decoder(), second).Pixels, batchSecond.Pixels);

        // The files differ in their names only.
        Assert.NotEqual(batchFirst.Pixels, batchSecond.Pixels);
    }

    [GoldenFact]
    public void Stream_without_a_path_keeps_the_callers_SourceName()
    {
        var overrides = new Dictionary<string, string> { ["GrainAmount"] = "40" };
        DngImageDecoder WithName(string? name) =>
            new(null, null, new(Overrides: overrides, LookDirectories: [], SourceName: name));
        DecodedImage FromStream(string? name)
        {
            using var stream = File.OpenRead(GoldenData.SamplePath(Sample));
            return WithName(name).Decode(stream, new DecodeContext());
        }

        var named = FromStream("first.dng");

        // The grain is seeded as for a file of that name, not with the seed of no name. The copy's sidecar is
        // deleted, since the stream (no path) has none; the sample is an integer file, so neither gets Camera Raw's
        // defaults.
        string first = Copy("", "first");
        File.Delete(Path.ChangeExtension(first, ".xmp"));
        Assert.Equal(Decode(WithName(null), first).Pixels, named.Pixels);
        Assert.NotEqual(FromStream(null).Pixels, named.Pixels);
    }

    [GpuTheory]
    [InlineData(Sample)]
    public void Grain_on_the_gpu_render_matches_the_cpu(string sample)
    {
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");
        string path = Copy(Grain, sample);
        var notes = new List<string>();
        // The GPU takes the plan, so a silent CanRender fallback to the CPU cannot pass this test.
        var n = Prepare(sample);
        Assert.True(gpu.CanRender(n, DevelopRenderer.Plan(n, TestImages.Settings(Grain), Develop).Settings),
            "GPU backend declines the grain plan");

        var stats = ImageDiff.Compare(Decode(Decoder(notes, gpu), path), Decode(Decoder(), path));

        // No note, so the GPU render did not fall back to the CPU.
        Assert.Empty(notes);
        // 2 codes of parity and 1 of rounding.
        Assert.True(stats.Max <= 3, $"{sample}: GPU vs CPU max {stats.Max}, mean {stats.Mean:0.000}");
    }

    [GoldenFact]
    public void Post_steps_follow_PostStepOrder()
    {
        // A channel curve is an element, so this packet is not made of attributes alone.
        var settings = DevelopSettings.Parse(Encoding.UTF8.GetBytes("""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/"
              crs:GrainAmount="30" crs:PostCropVignetteAmount="-50" crs:Sharpness="40" crs:ColorGradeGlobalLum="+10"
              crs:Texture="+10" crs:Clarity2012="+10" crs:Dehaze="+10" crs:Shadows2012="+20"
              crs:LuminanceSmoothing="30" crs:ColorNoiseReduction="100"
              crs:HasCrop="True" crs:CropTop="0.1" crs:CropLeft="0.1" crs:CropBottom="0.9" crs:CropRight="0.9">
            <crs:ToneCurvePV2012Red><rdf:Seq><rdf:li>0, 0</rdf:li><rdf:li>128, 140</rdf:li><rdf:li>255, 255</rdf:li></rdf:Seq></crs:ToneCurvePV2012Red>
            </rdf:Description></rdf:RDF></x:xmpmeta>
            """));
        // The sample is so small that the colour noise radius rounds to 0 at its default.
        var tuning = DevelopTuning.Defaults.With("Local.ToneBlend", 0.5).With("Detail.ChromaRadius", 20);

        var plan = DevelopRenderer.Plan(Prepare(), settings, Develop with { Tuning = tuning });

        // Every step there is, in the fixed order. Plan sorts by PostStepOrder, so the list is spelled out.
        Type[] order =
        [
            typeof(CropStep), typeof(ChannelCurveStep), typeof(ColorNoiseStep), typeof(LuminanceNoiseStep),
            typeof(DehazeStep), typeof(LocalContrastStep), typeof(LocalToneStep), typeof(ColorGradeStep),
            typeof(SharpenStep), typeof(VignetteStep), typeof(GrainStep),
        ];
        Assert.Equal(order, DevelopRenderer.PostStepOrder);
        Assert.Equal(order, plan.PostSteps.Select(s => s.GetType()));
    }

    [GoldenFact]
    public void Clarity_and_texture_are_applied_and_not_reported()
    {
        const string contrast = """crs:Clarity2012="+60" crs:Texture="+40" """;
        var notes = new List<string>();

        Assert.NotEqual(Decode("").Pixels, Decode(contrast, notes).Pixels);
        Assert.Empty(notes);
        var plan = Plan(contrast);
        Assert.Empty(plan.Unapplied);
        Assert.IsType<LocalContrastStep>(Assert.Single(plan.PostSteps));
    }

    [GoldenFact]
    public void Clarity_and_texture_overrides_are_not_reported()
    {
        var overrides = new Dictionary<string, string> { ["Clarity2012"] = "-30", ["Texture"] = "0" };

        var plan = Plan("""crs:Texture="+40" """, overrides);

        Assert.Empty(plan.Unapplied);
        Assert.IsType<LocalContrastStep>(Assert.Single(plan.PostSteps));
    }

    [GoldenTheory]
    [InlineData("+60")]
    [InlineData("-60")]
    public void Dehaze_is_applied_and_not_reported(string amount)
    {
        string dehaze = $"""crs:Dehaze="{amount}" """;
        var notes = new List<string>();

        Assert.NotEqual(Decode("").Pixels, Decode(dehaze, notes).Pixels);
        Assert.Empty(notes);
        var plan = Plan(dehaze);
        Assert.Empty(plan.Unapplied);
        Assert.IsType<DehazeStep>(Assert.Single(plan.PostSteps));
    }

    [GoldenFact]
    public void Dehaze_override_is_not_reported()
    {
        var plan = Plan("", new Dictionary<string, string> { ["Dehaze"] = "25" });

        Assert.Empty(plan.Unapplied);
        Assert.IsType<DehazeStep>(Assert.Single(plan.PostSteps));
    }

    private const string LocalTone = """crs:Highlights2012="-60" crs:Shadows2012="+50" """;

    private static DevelopTuning ToneBlend(double share) => DevelopTuning.Defaults.With("Local.ToneBlend", share);

    [GoldenFact]
    public void Blend_0_is_M4_exactly()
    {
        var n = Prepare();
        var settings = TestImages.Settings(LocalTone);
        var options = Develop with { Tuning = ToneBlend(0) };

        var plan = DevelopRenderer.Plan(n, settings, options);

        // M4's curve, built and rendered without the plan.
        var m4 = ProfileToneCurve.WithGammaCurve(n, new RenderSettings(), ToneSliders.Build(settings, ToneBlend(0))!);
        Assert.Equal(m4.ToneCurve!, plan.Settings.ProfileOverride!.ToneCurve!);
        Assert.Empty(plan.PostSteps);
        Assert.Empty(plan.Unapplied);
        var expected = DngRenderer.RenderRgb8(n, new RenderSettings { ProfileOverride = m4 });
        Assert.Equal(expected, DngDevelop.Render(n, settings, options, null, note => Assert.Fail(note)).Pixels);
        // The fitted default gives a share to the local step, so the default render is no longer M4's.
        Assert.IsType<LocalToneStep>(Assert.Single(DevelopRenderer.Plan(n, settings, Develop).PostSteps));
    }

    [GoldenFact]
    public void Full_local_share_still_applies_and_does_not_report()
    {
        var plan = Plan("""crs:Highlights2012="-60" """, tuning: ToneBlend(1));

        Assert.Null(plan.Settings.ProfileOverride);
        Assert.IsType<LocalToneStep>(Assert.Single(plan.PostSteps));
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    [GoldenFact]
    public void Full_local_share_keeps_the_other_curves()
    {
        var plan = Plan("""crs:Shadows2012="+40" crs:ParametricShadows="+30" """, tuning: ToneBlend(1));

        Assert.NotNull(plan.Settings.ProfileOverride?.ToneCurve);
        Assert.IsType<LocalToneStep>(Assert.Single(plan.PostSteps));
        Assert.Empty(plan.Unapplied);
    }

    [GoldenFact]
    public void Hdr_output_creates_no_local_step()
    {
        var golden = Prepare();
        var hdr = golden.Profile!.CopyForEdit();
        hdr.DynamicRange = ProfileDynamicRange.HighDynamicRange;
        var n = PreparedNegatives.WithProfile(golden, hdr, outputReferred: false);

        var plan = DevelopRenderer.Plan(n, TestImages.Settings("""crs:Shadows2012="+50" """), Develop with { Tuning = ToneBlend(1) });

        Assert.Empty(plan.PostSteps);
        Assert.Equal(["Shadows2012"], plan.Unapplied);
        Assert.Equal("tone sliders not applied: HDR profile", Assert.Single(plan.Notes));
    }

    [GoldenFact]
    public void Tuning_ToneBlend_changes_the_decode()
    {
        string path = Copy(LocalTone);
        var notes = new List<string>();

        // Global only (share 0) against half of the two sliders in the local step.
        var global = Decode(Decoder(notes, tuning: ToneBlend(0)), path);
        var shared = Decode(Decoder(notes, tuning: ToneBlend(0.5)), path);

        Assert.Empty(notes);
        Assert.NotEqual(global.Pixels, shared.Pixels);
    }

    [GoldenFact]
    public void Luminance_noise_reduction_is_applied_and_not_reported()
    {
        const string smoothing = """crs:LuminanceSmoothing="60" """;
        var notes = new List<string>();

        Assert.NotEqual(Decode("").Pixels, Decode(smoothing, notes).Pixels);
        Assert.Empty(notes);
        var plan = Plan(smoothing);
        Assert.Empty(plan.Unapplied);
        Assert.IsType<LuminanceNoiseStep>(Assert.Single(plan.PostSteps));
    }

    [GoldenFact]
    public void Luminance_noise_modifier_overrides_follow_their_step()
    {
        var overrides = new Dictionary<string, string>
        {
            ["LuminanceNoiseReductionDetail"] = "70", ["LuminanceNoiseReductionContrast"] = "20",
        };
        var defaults = new Dictionary<string, string>
        {
            ["LuminanceNoiseReductionDetail"] = "50", ["LuminanceNoiseReductionContrast"] = "0",
        };

        Assert.Empty(Plan("""crs:LuminanceSmoothing="40" """, overrides).Unapplied);
        Assert.Equal(["LuminanceNoiseReductionContrast", "LuminanceNoiseReductionDetail"], Plan("", overrides).Unapplied);
        Assert.Empty(Plan("", defaults).Unapplied);
    }

    private const string SplitToning = """
        crs:SplitToningShadowHue="240" crs:SplitToningShadowSaturation="60" crs:SplitToningHighlightHue="40"
        crs:SplitToningHighlightSaturation="50" crs:SplitToningBalance="+20" crs:ColorGradeBlending="70"
        """;

    [GoldenFact]
    public void Split_toning_alone_is_applied_and_not_reported()
    {
        var notes = new List<string>();

        Assert.NotEqual(Decode("").Pixels, Decode(SplitToning, notes).Pixels);
        Assert.Empty(notes);
        var plan = Plan(SplitToning);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Unrecognised);
        Assert.IsType<ColorGradeStep>(Assert.Single(plan.PostSteps));
    }

    [GoldenFact]
    public void Hue_without_saturation_is_not_reported()
    {
        var plan = Plan("""crs:SplitToningShadowHue="240" crs:ColorGradeGlobalHue="120" crs:ColorGradeShadowHue="30" crs:ColorGradeHighlightHue="60" """);

        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Unrecognised);
        Assert.Empty(plan.PostSteps);
    }

    [GoldenFact]
    public void Colour_grade_overrides_are_applied_with_the_step()
    {
        var overrides = new Dictionary<string, string>
        {
            ["ColorGradeShadowHue"] = "200", ["ColorGradeShadowSat"] = "30",
            ["ColorGradeHighlightHue"] = "40", ["ColorGradeHighlightSat"] = "20",
            ["ColorGradeBlending"] = "70", ["ColorGradeBalance"] = "10", ["SplitToningBalance"] = "-10",
        };

        // The alias balance wins, so the other one is not applied.
        Assert.Equal(["SplitToningBalance"], Plan("", overrides).Unapplied);
    }

    [GoldenFact]
    public void Colour_grade_modifier_overrides_without_their_step_are_reported_unless_default()
    {
        var overrides = new Dictionary<string, string>
        {
            ["ColorGradeBlending"] = "70", ["ColorGradeBalance"] = "10", ["SplitToningBalance"] = "-10",
        };
        var defaults = new Dictionary<string, string>
        {
            ["ColorGradeBlending"] = "50", ["ColorGradeBalance"] = "0", ["SplitToningBalance"] = "0",
        };

        Assert.Equal(["ColorGradeBalance", "ColorGradeBlending", "SplitToningBalance"], Plan("", overrides).Unapplied);
        Assert.Empty(Plan("", defaults).Unapplied);
    }

    private const string AliasGrade = """
        crs:ColorGradeShadowHue="240" crs:ColorGradeShadowSat="50" crs:ColorGradeHighlightHue="120"
        crs:ColorGradeHighlightSat="30" crs:ColorGradeBalance="40"
        """;

    // What the plan's one step makes of a grey ramp.
    private static byte[] Graded(DevelopPlan plan) =>
        Assert.IsType<ColorGradeStep>(Assert.Single(plan.PostSteps)).Apply(TestImages.Ramp(256), _ => { }).Pixels;

    private static Dictionary<string, string> SplitToningOverrides() => new()
    {
        ["SplitToningShadowHue"] = "20", ["SplitToningShadowSaturation"] = "80",
        ["SplitToningHighlightHue"] = "300", ["SplitToningHighlightSaturation"] = "70",
        ["SplitToningBalance"] = "-60",
    };

    [GoldenFact]
    public void Split_toning_override_beats_a_file_alias()
    {
        var plan = Plan(AliasGrade, SplitToningOverrides());

        Assert.Empty(plan.Unapplied);
        var expected = Plan("""
            crs:ColorGradeShadowHue="20" crs:ColorGradeShadowSat="80" crs:ColorGradeHighlightHue="300"
            crs:ColorGradeHighlightSat="70" crs:ColorGradeBalance="-60"
            """);
        Assert.Equal(Graded(expected), Graded(plan));
    }

    [GoldenFact]
    public void Alias_override_beats_the_split_toning_override_which_is_reported()
    {
        var overrides = SplitToningOverrides();
        overrides["ColorGradeShadowHue"] = "240";
        overrides["ColorGradeShadowSat"] = "50";
        overrides["ColorGradeHighlightHue"] = "120";
        overrides["ColorGradeHighlightSat"] = "30";
        overrides["ColorGradeBalance"] = "40";

        var plan = Plan("", overrides);

        Assert.Equal(Graded(Plan(AliasGrade)), Graded(plan));
        Assert.Equal(
            ["SplitToningShadowSaturation", "SplitToningHighlightSaturation", "SplitToningShadowHue", "SplitToningHighlightHue", "SplitToningBalance"],
            plan.Unapplied);
    }

    [GoldenFact]
    public void File_alias_wins_over_the_file_split_toning_names_without_a_report()
    {
        var plan = Plan(AliasGrade + " " + SplitToning);

        Assert.Empty(plan.Unapplied);
        Assert.Equal(Graded(Plan(AliasGrade + """ crs:ColorGradeBlending="70" """)), Graded(plan));
    }

    [GoldenFact]
    public void Split_toning_override_of_zero_turns_off_a_file_alias_quietly()
    {
        var overrides = new Dictionary<string, string> { ["SplitToningShadowSaturation"] = "0" };

        var plan = Plan("""crs:ColorGradeShadowHue="240" crs:ColorGradeShadowSat="50" """, overrides);

        Assert.Empty(plan.PostSteps);
        Assert.Empty(plan.Unapplied);
    }

    [GoldenFact]
    public void Hue_override_of_a_wheel_turned_off_by_override_does_nothing_and_is_not_reported()
    {
        var overrides = new Dictionary<string, string>
        {
            ["SplitToningShadowSaturation"] = "0", ["SplitToningShadowHue"] = "200",
        };

        var plan = Plan("""crs:ColorGradeShadowSat="50" """, overrides);

        Assert.Empty(plan.PostSteps);
        Assert.Empty(plan.Unapplied);
    }

    // A hue on a grey wheel does nothing, so a --set hue there is not listed: with no step, and with a step made
    // for another wheel.
    [GoldenTheory]
    [InlineData("")]
    [InlineData("""crs:ColorGradeMidtoneSat="30" """)]
    public void Set_hue_on_a_zero_saturation_wheel_is_not_reported(string otherWheel)
    {
        var overrides = new Dictionary<string, string> { ["ColorGradeShadowHue"] = "40" };

        var plan = Plan("""crs:ColorGradeShadowSat="0" """ + otherWheel, overrides);

        if (otherWheel.Length > 0) Assert.Single(plan.PostSteps);
        else Assert.Empty(plan.PostSteps);
        Assert.DoesNotContain("ColorGradeShadowHue", plan.Unapplied);
    }

    // The alias hue wins on a wheel that is at 50 under the alias saturation, so the other spelling's hue is not
    // applied, and the wheel is not grey: it is reported.
    [GoldenFact]
    public void Set_hue_under_the_losing_spelling_of_an_active_wheel_is_reported()
    {
        var overrides = new Dictionary<string, string> { ["ColorGradeShadowHue"] = "40", ["SplitToningShadowHue"] = "200" };

        var plan = Plan("""crs:ColorGradeShadowSat="50" """, overrides);

        Assert.Single(plan.PostSteps);
        Assert.Equal(["SplitToningShadowHue"], plan.Unapplied);
    }

    [GoldenFact]
    public void Set_hue_on_an_active_wheel_is_applied()
    {
        var overrides = new Dictionary<string, string> { ["ColorGradeShadowHue"] = "40" };

        var plan = Plan("""crs:ColorGradeShadowSat="50" """, overrides);

        Assert.Single(plan.PostSteps);
        Assert.Empty(plan.Unapplied);
        Assert.NotEqual(Graded(Plan("""crs:ColorGradeShadowSat="50" """)), Graded(plan));
    }

    private static PreparedNegative Prepare(string sample = Sample)
    {
        using var stream = File.OpenRead(GoldenData.SamplePath(sample));
        return DngDevelop.Prepare(stream);
    }

    private static readonly DngDecodeOptions Develop = new(ApplyXmpDevelop: true, LookDirectories: []);

    // The largest difference between the channels of one pixel.
    private static int MaxSpread(DecodedImage image)
    {
        int max = 0;
        for (int i = 0; i < image.Pixels.Length; i += 3)
        {
            byte r = image.Pixels[i], g = image.Pixels[i + 1], b = image.Pixels[i + 2];
            max = Math.Max(max, Math.Max(r, Math.Max(g, b)) - Math.Min(r, Math.Min(g, b)));
        }

        return max;
    }

    private const string Grayscale = """crs:ConvertToGrayscale="True" """;

    [GoldenFact]
    public void Grayscale_render_is_grey()
    {
        var notes = new List<string>();

        var grey = Decode(Grayscale, notes);
        output.WriteLine($"max channel spread {MaxSpread(grey)}");

        Assert.Empty(notes);
        Assert.True(MaxSpread(grey) <= 2, $"max channel spread {MaxSpread(grey)}");
        Assert.Empty(Plan(Grayscale).Unapplied);
    }

    [GoldenFact]
    public void GrayMixer_red_brightens_red_areas()
    {
        var colour = Decode("");
        var plain = Decode(Grayscale);
        var red = Decode(Grayscale + """ crs:GrayMixerRed="+100" """);

        double sumPlain = 0, sumRed = 0;
        int count = 0;
        for (int i = 0; i < colour.Pixels.Length; i += 3)
        {
            byte r = colour.Pixels[i], g = colour.Pixels[i + 1], b = colour.Pixels[i + 2];
            if (r < g + 40 || r < b + 40) continue;
            count++;
            sumPlain += plain.Pixels[i];
            sumRed += red.Pixels[i];
        }

        Assert.True(count > 100, $"{count} red pixels");
        output.WriteLine($"mean {sumPlain / count:0.00} -> {sumRed / count:0.00} over {count} red pixels");
        Assert.True(sumRed > sumPlain, $"mean {sumPlain / count:0.00} -> {sumRed / count:0.00} over {count} red pixels");
    }

    [GoldenFact]
    public void GrayMixer_without_grayscale_is_not_reported()
    {
        var plan = Plan("""crs:GrayMixerRed="+40" crs:GrayMixerBlue="-20" """);

        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Unrecognised);
        Assert.Null(plan.Settings.ProfileOverride);
    }

    [GoldenFact]
    public void GrayMixer_is_clamped_with_a_note()
    {
        var plan = Plan(Grayscale + """ crs:GrayMixerRed="500" """);

        Assert.Contains("GrayMixerRed 500 clamped to 200", plan.Notes);
        Assert.Empty(plan.Unapplied);
    }

    [GoldenFact]
    public void Look_grayscale_is_applied_and_left_out_of_the_look_note()
    {
        var n = Prepare();
        var settings = DevelopSettings.Parse(Encoding.UTF8.GetBytes(GrayscaleMixTests.LookPacket("",
            """crs:ConvertToGrayscale="True" crs:GrayMixerRed="+20" crs:Clarity2012="+10" """)));

        var plan = DevelopRenderer.Plan(n, settings, Develop);

        Assert.NotNull(plan.Settings.ProfileOverride?.LookTable);
        Assert.Empty(plan.Unapplied);
        // The look's other parameter is still named.
        Assert.Equal("look 'Test B&W': not applied: Clarity2012", Assert.Single(plan.Notes));
        Assert.True(MaxSpread(DngDevelop.Render(n, settings, Develop, null, _ => { })) <= 2);
    }

    private const string LookGrayscale = """crs:ConvertToGrayscale="True" crs:GrayMixerRed="+20" """;

    [GoldenFact]
    public void Set_ConvertToGrayscale_False_beats_the_look()
    {
        string path = Copy("");
        File.WriteAllText(Path.ChangeExtension(path, ".xmp"), GrayscaleMixTests.LookPacket("""crs:ProcessVersion="15.4" """, LookGrayscale));
        var overrides = new Dictionary<string, string> { ["ConvertToGrayscale"] = "False" };
        var notes = new List<string>();
        var decoder = new DngImageDecoder(null, notes.Add, new(ApplyXmpDevelop: true, Overrides: overrides, LookDirectories: []));

        var image = Decode(decoder, path);

        // A colour render: the look's grayscale is not applied, and the look note says so.
        output.WriteLine($"max channel spread {MaxSpread(image)}");
        Assert.True(MaxSpread(image) > 20, $"max channel spread {MaxSpread(image)}");
        string note = Assert.Single(notes);
        Assert.Contains("look 'Test B&W': not applied: ", note);
        Assert.Contains("ConvertToGrayscale", note);
        Assert.Contains("GrayMixerRed", note);

        var settings = DevelopSettings.Parse(Encoding.UTF8.GetBytes(GrayscaleMixTests.LookPacket("", LookGrayscale)));
        var plan = DevelopRenderer.Plan(Prepare(), settings.With(overrides), Develop with { Overrides = overrides });
        Assert.Null(plan.Settings.ProfileOverride);
        Assert.Empty(plan.Unapplied);
    }

    [GoldenFact]
    public void File_ConvertToGrayscale_False_next_to_a_grayscale_look_stays_grey()
    {
        var n = Prepare();
        var settings = DevelopSettings.Parse(Encoding.UTF8.GetBytes(GrayscaleMixTests.LookPacket(
            """crs:ConvertToGrayscale="False" """, LookGrayscale)));

        var plan = DevelopRenderer.Plan(n, settings, Develop);

        Assert.NotNull(plan.Settings.ProfileOverride?.LookTable);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
        Assert.True(MaxSpread(DngDevelop.Render(n, settings, Develop, null, _ => { })) <= 2);
    }

    [GoldenFact]
    public void Look_grayscale_alone_gives_no_look_note()
    {
        var settings = DevelopSettings.Parse(Encoding.UTF8.GetBytes(GrayscaleMixTests.LookPacket("",
            """crs:ConvertToGrayscale="True" crs:GrayMixerRed="+20" """)));

        var plan = DevelopRenderer.Plan(Prepare(), settings, Develop);

        Assert.Empty(plan.Notes);
        Assert.Empty(plan.Unapplied);
    }

    [GoldenFact]
    public void Grayscale_with_srgb_look_and_hsl_is_grey_and_quiet()
    {
        var golden = Prepare();
        var profile = golden.Profile!.CopyForEdit();
        var data = new float[36 * 8 * 3 * 3];
        for (int i = 0; i < data.Length; i += 3) (data[i + 1], data[i + 2]) = (1.2f, 1.1f);
        profile.LookTable = new HueSatMap(36, 8, 3, data) { ValueEncoding = ProfileTableEncoding.Srgb };
        profile.LookTableEncoding = ProfileTableEncoding.Srgb;
        var n = PreparedNegatives.WithProfile(golden, profile);
        var settings = TestImages.Settings(Grayscale + """ crs:HueAdjustmentRed="+40" crs:SaturationAdjustmentBlue="-30" """);
        var notes = new List<string>();

        var plan = DevelopRenderer.Plan(n, settings, Develop);
        var image = DngDevelop.Render(n, settings, Develop, null, notes.Add);

        Assert.Equal(ProfileTableEncoding.Srgb, plan.Settings.ProfileOverride!.LookTable!.ValueEncoding);
        Assert.Equal(ProfileTableEncoding.Srgb, plan.Settings.ProfileOverride.LookTableEncoding);
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
        Assert.Empty(notes);
        output.WriteLine($"sRGB look: max channel spread {MaxSpread(image)}");
        Assert.True(MaxSpread(image) <= 2, $"max channel spread {MaxSpread(image)}");
    }

    [GoldenFact]
    public void Grayscale_skips_the_hsl_edit()
    {
        const string hsl = """ crs:LuminanceAdjustmentRed="+80" """;

        Assert.Equal(Decode(Grayscale).Pixels, Decode(Grayscale + hsl).Pixels);
    }

    [GoldenFact]
    public void Grayscale_without_profile_is_reported()
    {
        var n = PreparedNegatives.WithProfile(Prepare(), null);

        var plan = DevelopRenderer.Plan(n, TestImages.Settings(Grayscale + """ crs:GrayMixerRed="+20" """), Develop);

        Assert.Null(plan.Settings.ProfileOverride);
        Assert.Equal(["ConvertToGrayscale"], plan.Unapplied);
        Assert.Equal("grayscale not applied: no camera profile", Assert.Single(plan.Notes));
    }

    [GpuTheory]
    [InlineData("21_orientation_6")]
    public void Grayscale_gpu_matches_cpu_within_2_codes(string sample)
    {
        var n = Prepare(sample);
        var settings = TestImages.Settings(Grayscale + """ crs:GrayMixerBlue="-40" """);
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");

        var plan = DevelopRenderer.Plan(n, settings, Develop);
        Assert.NotNull(plan.Settings.ProfileOverride?.LookTable);
        Assert.True(gpu.CanRender(n, plan.Settings), "GPU backend declines the grayscale plan");

        static void Note(string note)
        {
            if (note.Contains(DngDevelop.GpuFallbackMarker)) Assert.Fail(note);
        }

        var onGpu = DngDevelop.Render(n, settings, Develop, gpu, Note);
        var stats = ImageDiff.Compare(onGpu, DngDevelop.Render(n, settings, Develop, null, Note));
        output.WriteLine($"{sample}: max {stats.Max}, mean {stats.Mean:0.00000}, p99 {stats.P99}; GPU spread {MaxSpread(onGpu)}");
        Assert.True(stats.Max <= 2, $"{sample}: GPU vs CPU max {stats.Max}, mean {stats.Mean:0.000}");
        Assert.True(MaxSpread(onGpu) <= 2, $"{sample}: GPU max channel spread {MaxSpread(onGpu)}");
    }
}
