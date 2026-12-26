using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Render;
using System.Text;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Imaging.Profile;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Balance;
using Mige.Codecs.Dng.Develop.Tone;
using Mige.Tests.Develop.Tone;
using Mige.Tests.Support;

namespace Mige.Tests.Develop;

public class DevelopRendererTests
{
    // Built once per process: preparing a negative decodes and demosaics the sample.
    private static readonly Lazy<PreparedNegative> Negative = new(() =>
    {
        using var file = File.OpenRead(GoldenData.SamplePath("21_orientation_1"));
        using var stream = new DngStream(file, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
        return DngRenderer.Prepare(stream, DngContainer.Parse(stream), DngImageDecoder.CreateCodecRegistry());
    });

    private static PreparedNegative N => Negative.Value;

    private static DevelopSettings Settings(params (string, object)[] values) =>
        DevelopSettings.Empty.With(values.ToDictionary(v => v.Item1,
            v => Convert.ToString(v.Item2, System.Globalization.CultureInfo.InvariantCulture)!));

    [GoldenFact]
    public void Off_by_default()
    {
        var p = DevelopRenderer.Plan(N, Settings(("Exposure2012", 1.0), ("Contrast2012", 20)), DngDecodeOptions.Default);
        Assert.Equal(new RenderSettings(), p.Settings);
        Assert.Empty(p.PostSteps); Assert.Empty(p.Unapplied); Assert.Empty(p.Notes);
    }

    [GoldenFact]
    public void Xmp_exposure_adds_to_cli_exposure() =>
        Assert.Equal(1.5, DevelopRenderer.Plan(N, Settings(("Exposure2012", 1.0)), new(ApplyXmpDevelop: true, Exposure: 0.5)).Settings.Exposure);

    [GoldenFact]
    public void Cli_exposure_applies_without_xmp_develop() =>
        Assert.Equal(0.5, DevelopRenderer.Plan(N, Settings(("Exposure2012", 1.0)), new(Exposure: 0.5)).Settings.Exposure);

    [GoldenFact]
    public void Overrides_enable_develop_processing() =>
        Assert.Equal(1.0, DevelopRenderer.Plan(N, Settings(("Exposure2012", 1.0)),
            new(Overrides: new Dictionary<string, string> { ["Exposure2012"] = "1" })).Settings.Exposure);

    private static (bool Linear, bool Recover) Modes(DevelopPlan p) => (p.Settings.LinearNegativeExposure, p.Settings.RecoverHighlights);

    // The linear mode in full: Tone.NegativeExposureLinearShare at 1 (the default splits the exposure).
    private static readonly DevelopTuning ShareOne = DevelopTuning.Defaults.With("Tone.NegativeExposureLinearShare", 1);

    [GoldenFact]
    public void Develop_negative_exposure_renders_linearly()
    {
        Assert.Equal((true, true), Modes(PlanOf(Settings(("Exposure2012", -1)), ShareOne)));
        Assert.Equal((false, false), Modes(PlanOf(Settings(("Exposure2012", 0.5)), ShareOne)));
        Assert.Equal((false, false), Modes(PlanOf(Settings(("Exposure2012", 0)), ShareOne)));
        // At the default share the exposure is split: recovery on, the linear mode off.
        Assert.Equal((false, true), Modes(PlanOf(Settings(("Exposure2012", -1)))));
    }

    [GoldenFact]
    public void Adopted_mode_follows_the_combined_exposure()
    {
        Assert.Equal((true, true), Modes(DevelopRenderer.Plan(N, Settings(("Exposure2012", 0)), new(ApplyXmpDevelop: true, Exposure: -2, LookDirectories: [], Tuning: ShareOne))));
        Assert.Equal((false, false), Modes(DevelopRenderer.Plan(N, Settings(("Exposure2012", -0.5)), new(ApplyXmpDevelop: true, Exposure: 1, LookDirectories: [], Tuning: ShareOne))));
    }

    [GoldenFact]
    public void Native_render_keeps_native_negative_exposure()
    {
        // A negative of its own: the shared one must keep its baseline exposure.
        using var file = File.OpenRead(GoldenData.SamplePath("21_orientation_1"));
        var n = DngDevelop.Prepare(file);
        n.Shared.BaselineExposure = -1;

        Assert.Equal((false, false), Modes(DevelopRenderer.Plan(n, Settings(("Exposure2012", -1)), DngDecodeOptions.Default)));
        Assert.Equal((false, false), Modes(DevelopRenderer.Plan(n, DevelopSettings.Empty, new(Exposure: -1))));
    }

    [GoldenFact]
    public void Cli_switch_still_forces_the_mode()
    {
        Assert.Equal((true, false), Modes(DevelopRenderer.Plan(N, DevelopSettings.Empty, new(LinearNegativeExposure: true))));
        Assert.Equal((false, true), Modes(DevelopRenderer.Plan(N, DevelopSettings.Empty, new(RecoverHighlights: true))));
        Assert.Equal((true, true), Modes(DevelopRenderer.Plan(N, Settings(("Exposure2012", 1)),
            new(ApplyXmpDevelop: true, LinearNegativeExposure: true, RecoverHighlights: true, LookDirectories: []))));
    }

    [GoldenFact]
    public void Set_override_exposure_decides_the_mode()
    {
        Assert.Equal((true, true), Modes(PlanWithOverrides(Settings(("Exposure2012", 0.7)), ShareOne, ("Exposure2012", "-1"))));
        Assert.Equal((false, false), Modes(PlanWithOverrides(Settings(("Exposure2012", -0.7)), ShareOne, ("Exposure2012", "1"))));
    }

    [GoldenFact]
    public void Lists_active_sliders_it_does_not_apply_in_known_order() =>
        Assert.Equal(["PerspectiveVertical", "ShadowTint"],
            DevelopRenderer.Plan(N, Settings(("ShadowTint", 40), ("PerspectiveVertical", 10), ("Clarity2012", -50), ("Texture", 5), ("Exposure2012", 1), ("Saturation", 0)),
                new(ApplyXmpDevelop: true)).Unapplied);

    private static DevelopSettings AngledCrop(object angle) =>
        Settings(("HasCrop", "True"), ("CropTop", 0.1), ("CropLeft", 0.1), ("CropBottom", 0.9), ("CropRight", 0.9), ("CropAngle", angle));

    [GoldenFact]
    public void Valid_angle_is_applied_and_not_reported()
    {
        var p = PlanOf(AngledCrop(2.5));
        Assert.Equal(2.5, Assert.IsType<CropStep>(Assert.Single(p.PostSteps)).AngleDegrees);
        Assert.Empty(p.Unapplied);
        Assert.Empty(p.Notes);
    }

    private static string AngleProblem(string angle) => angle == "abc"
        ? "crop angle ignored: 'abc' is not a number"
        : $"crop angle ignored: {angle} is outside -45..45";

    [GoldenTheory]
    [InlineData("60")]
    [InlineData("abc")]
    public void Invalid_angle_is_noted_and_reported(string angle)
    {
        var p = PlanOf(AngledCrop(angle));
        Assert.Equal(0, Assert.IsType<CropStep>(Assert.Single(p.PostSteps)).AngleDegrees);
        Assert.Equal(AngleProblem(angle), Assert.Single(p.Notes));
        Assert.Equal(["CropAngle"], p.Unapplied);
    }

    [GoldenTheory]
    [InlineData("abc")]
    [InlineData("60")]
    public void An_invalid_angle_with_an_invalid_rectangle_is_noted_and_reported(string angle)
    {
        var p = PlanOf(Settings(("HasCrop", "True"), ("CropTop", 0.9), ("CropBottom", 0.1), ("CropAngle", angle)));
        Assert.Empty(p.PostSteps);
        Assert.Equal(2, p.Notes.Count);
        Assert.StartsWith("crop ignored: invalid rectangle", p.Notes[0]);
        Assert.Equal(AngleProblem(angle), p.Notes[1]);
        Assert.Equal(["CropAngle"], p.Unapplied);
    }

    [GoldenFact]
    public void Crop_angle_counts_only_with_has_crop()
    {
        Assert.Empty(Unapplied(Settings(("CropAngle", 2.5))));
        Assert.Empty(Unapplied(Settings(("HasCrop", "False"), ("CropAngle", 2.5))));
        Assert.Empty(Unapplied(Settings(("HasCrop", "True"), ("CropAngle", 2.5))));
        Assert.Equal(["CropAngle"], PlanWithOverrides(DevelopSettings.Empty, ("CropAngle", "2.5")).Unapplied);
    }

    [GoldenFact]
    public void Angle_applies_in_the_upright_frame()
    {
        using var file = File.OpenRead(GoldenData.SamplePath("21_orientation_6"));
        using var stream = new DngStream(file, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
        var n = DngRenderer.Prepare(stream, DngContainer.Parse(stream), DngImageDecoder.CreateCodecRegistry());
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []);
        var upright = DngDevelop.Render(n, DevelopSettings.Empty, options, null, _ => { });

        var angled = DngDevelop.Render(n, AngledCrop(5), options, null, _ => { });

        var straight = new CropStep(0.1, 0.1, 0.9, 0.9).Apply(upright, _ => { });
        Assert.Equal((straight.Width, straight.Height), (angled.Width, angled.Height));
        Assert.Equal(new CropStep(0.1, 0.1, 0.9, 0.9, 5).Apply(upright, _ => { }).Pixels, angled.Pixels);
    }

    private static DevelopPlan PlanOf(DevelopSettings s, DevelopTuning? tuning = null) =>
        DevelopRenderer.Plan(N, s, new(ApplyXmpDevelop: true, LookDirectories: [], Tuning: tuning));

    [GoldenFact]
    public void A_legacy_pv2010_packet_is_reported_as_unrecognised_with_a_process_version_note()
    {
        var p = PlanOf(Xmp("""crs:ProcessVersion="5.7" crs:Exposure="+0.50" crs:FillLight="20" crs:PerspectiveVertical="+10" """));
        Assert.Equal(["PerspectiveVertical"], p.Unapplied);
        Assert.Equal(["Exposure", "FillLight"], p.Unrecognised);
        Assert.Equal("process version 5.7 settings (pre-2012) are not supported", Assert.Single(p.Notes));
    }

    [GoldenFact]
    public void Unknown_future_settings_are_reported_scalar_and_structured_in_ordinal_order()
    {
        var p = PlanOf(Xmp("""crs:ProcessVersion="15.4" crs:ZetaBoost="+12" crs:Empty="" crs:Off="False" crs:Version="15.4" """,
            "<crs:AlphaMasks><rdf:Seq><rdf:li>1</rdf:li></rdf:Seq></crs:AlphaMasks><crs:Look><rdf:Description crs:Name=\"X\"/></crs:Look>"));
        Assert.Equal(["AlphaMasks", "ZetaBoost"], p.Unrecognised);
        Assert.Empty(p.Unapplied);
        Assert.DoesNotContain(p.Notes, n => n.Contains("process version"));
    }

    [GoldenFact]
    public void Known_and_applied_names_are_not_unrecognised() =>
        Assert.Empty(PlanOf(Xmp("""crs:Exposure2012="+1" crs:Contrast2012="+5" crs:HasCrop="True" crs:CropTop="0.1" crs:CropLeft="0" crs:CropBottom="1" crs:CropRight="1" crs:CameraProfile="Adobe Standard" crs:LookTable="0123456789ABCDEF0123456789ABCDEF" crs:WhiteBalance="Daylight" crs:RawFileName="a.dng" """)).Unrecognised);

    [GoldenFact]
    public void Inline_look_tables_are_not_unrecognised() =>
        Assert.Empty(PlanOf(Xmp("""crs:Table_0123456789ABCDEF0123456789ABCDEF="abc" crs:Table_FEDCBA9876543210FEDCBA9876543210="def" """)).Unrecognised);

    [GoldenFact]
    public void Nothing_is_unrecognised_without_develop() =>
        Assert.Empty(DevelopRenderer.Plan(N, Xmp("""crs:FillLight="20" crs:ProcessVersion="5.7" """), DngDecodeOptions.Default).Unrecognised);

    [GoldenFact]
    public void Bad_crop_becomes_a_note_not_a_step()
    {
        var p = DevelopRenderer.Plan(N, Settings(("HasCrop", "True"), ("CropTop", 0.9), ("CropLeft", 0), ("CropBottom", 0.1), ("CropRight", 1)), new(ApplyXmpDevelop: true));
        Assert.Empty(p.PostSteps);
        Assert.Single(p.Notes);
    }

    // As the decoder does: the overrides are applied on top of the file's settings and also passed in the options.
    private static DevelopPlan PlanWithOverrides(DevelopSettings file, params (string, string)[] overrides) =>
        PlanWithOverrides(file, null, overrides);

    private static DevelopPlan PlanWithOverrides(DevelopSettings file, DevelopTuning? tuning, params (string, string)[] overrides)
    {
        var o = overrides.ToDictionary(v => v.Item1, v => v.Item2);
        return DevelopRenderer.Plan(N, file.With(o), new(Overrides: o, LookDirectories: [], Tuning: tuning));
    }

    private static DevelopSettings Xmp(string crsAttributes, string children = "") => DevelopSettings.Parse(Encoding.UTF8.GetBytes($"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {crsAttributes}>{children}</rdf:Description>
        </rdf:RDF></x:xmpmeta>
        """));

    private static IReadOnlyList<string> Unapplied(DevelopSettings s) =>
        DevelopRenderer.Plan(N, s, new(ApplyXmpDevelop: true, LookDirectories: [])).Unapplied;

    [GoldenFact]
    public void An_override_that_is_not_applied_is_reported()
    {
        // As Shot: the file's own Temperature/Tint are not an edit, but an explicit --set is. On an
        // output-referred file it can't be applied, so it is reported.
        var output = PreparedNegatives.WithProfile(N, N.Profile, outputReferred: true);
        var file = Settings(("WhiteBalance", "As Shot"), ("Temperature", 5200), ("Tint", 3));
        Assert.Empty(Unapplied(file));
        var o = new Dictionary<string, string> { ["Tint"] = "10", ["Temperature"] = "4000" };
        Assert.Equal(["Temperature", "Tint"],
            DevelopRenderer.Plan(output, file.With(o), new(Overrides: o, LookDirectories: [])).Unapplied);
    }

    [GoldenFact]
    public void Applied_overrides_are_not_reported() =>
        Assert.Empty(PlanWithOverrides(DevelopSettings.Empty, ("Exposure2012", "1"), ("HasCrop", "True"), ("CropTop", "0.1")).Unapplied);

    [GoldenFact]
    public void Overrides_are_reported_in_known_order_then_ordinal()
    {
        // Premise: N can take a white balance, so Daylight is applied and not listed.
        Assert.True(WhiteBalanceResolver.CanApply(N, new RenderSettings(), out string? reason), reason);
        var p = PlanWithOverrides(DevelopSettings.Empty,
            ("HasCrop", "False"), ("WhiteBalance", "Daylight"), ("Contrast2012", "0"), ("Exposure2012", "1"), ("CropLeft", "0.2"), ("PerspectiveVertical", "5"));
        Assert.Equal(["PerspectiveVertical", "CropLeft"], p.Unapplied);
    }

    [GoldenFact]
    public void Overrides_at_their_default_are_not_reported() =>
        Assert.Empty(PlanWithOverrides(DevelopSettings.Empty,
            ("Contrast2012", "0"), ("HasCrop", "False"), ("WhiteBalance", "As Shot"), ("CropBottom", "1"), ("Sharpness", "0")).Unapplied);

    // A sample whose negative carries a named camera profile (21_orientation_1 has none).
    private static readonly Lazy<PreparedNegative> Profiled = new(() =>
    {
        using var file = File.OpenRead(GoldenData.SamplePath("01_jxl_linear_raw_integer"));
        using var stream = new DngStream(file, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
        return DngRenderer.Prepare(stream, DngContainer.Parse(stream), DngImageDecoder.CreateCodecRegistry());
    });

    private static IReadOnlyList<string> ProfiledUnapplied(DevelopSettings s) =>
        DevelopRenderer.Plan(Profiled.Value, s, new(ApplyXmpDevelop: true, LookDirectories: [])).Unapplied;

    [GoldenFact]
    public void The_rendered_camera_profile_is_not_reported()
    {
        string rendered = Profiled.Value.Profile?.Name ?? "";
        Assert.NotEqual("", rendered); // premise: the sample embeds a named profile
        Assert.Empty(ProfiledUnapplied(Settings(("CameraProfile", " " + rendered + " "))));
        Assert.Empty(ProfiledUnapplied(Settings(("CameraProfile", "Embedded"))));
        Assert.Empty(ProfiledUnapplied(DevelopSettings.Empty));
    }

    [GoldenFact]
    public void Another_camera_profile_is_reported_with_its_look_table_not_listed()
    {
        Assert.Equal(["PerspectiveVertical", "CameraProfile"], ProfiledUnapplied(Settings(
            ("CameraProfile", "Mige Test Profile"), ("LookTable", "0123456789ABCDEF0123456789ABCDEF"), ("PerspectiveVertical", 5))));
        Assert.Equal(["CameraProfile"], Unapplied(Settings(("CameraProfile", "Adobe Standard")))); // no profile rendered
    }

    [GoldenFact]
    public void White_balance_is_applied_and_not_reported()
    {
        Assert.Empty(PlanWithOverrides(DevelopSettings.Empty, ("WhiteBalance", "Daylight")).Unapplied);
        Assert.Empty(Unapplied(Settings(("WhiteBalance", "Custom"), ("Temperature", 6000), ("Tint", 10))));
        Assert.Empty(Unapplied(Settings(("WhiteBalance", "As Shot"))));
        Assert.Equal(["WhiteBalance"], Unapplied(Settings(("WhiteBalance", "Auto"))));
    }

    [GoldenFact]
    public void Crop_values_without_has_crop_are_reported()
    {
        var p = PlanWithOverrides(DevelopSettings.Empty, ("CropTop", "0.1"), ("CropBottom", "0.9"));
        Assert.Empty(p.PostSteps);
        Assert.Equal(["CropBottom", "CropTop"], p.Unapplied);
    }

    [GoldenFact]
    public void A_bad_crop_override_is_noted_not_reported()
    {
        var p = PlanWithOverrides(DevelopSettings.Empty, ("HasCrop", "True"), ("CropTop", "0.9"), ("CropBottom", "0.1"));
        Assert.Single(p.Notes);
        Assert.Empty(p.Unapplied);
    }

    private const string Identity = "<rdf:Seq><rdf:li>0, 0</rdf:li><rdf:li>255, 255</rdf:li></rdf:Seq>";
    private const string SCurve = "<rdf:Seq><rdf:li>0, 0</rdf:li><rdf:li>64, 50</rdf:li><rdf:li>192, 205</rdf:li><rdf:li>255, 255</rdf:li></rdf:Seq>";

    [GoldenFact]
    public void Identity_tone_curves_are_not_reported_and_an_unapplied_real_one_is()
    {
        Assert.Empty(Unapplied(Xmp("", $"""
            <crs:ToneCurvePV2012>{Identity}</crs:ToneCurvePV2012><crs:ToneCurvePV2012Red>{Identity}</crs:ToneCurvePV2012Red>
            <crs:ToneCurvePV2012Green>{Identity}</crs:ToneCurvePV2012Green><crs:ToneCurvePV2012Blue>{Identity}</crs:ToneCurvePV2012Blue>
            """)));
        // Real curves are applied; an unusable one is not.
        Assert.Equal(["ToneCurvePV2012Green"], Unapplied(Xmp("", $"""
            <crs:ToneCurvePV2012>{SCurve}</crs:ToneCurvePV2012><crs:ToneCurvePV2012Red>{Identity}</crs:ToneCurvePV2012Red>
            <crs:ToneCurvePV2012Blue>{SCurve}</crs:ToneCurvePV2012Blue><crs:ToneCurvePV2012Green><rdf:Seq><rdf:li>128, 128</rdf:li></rdf:Seq></crs:ToneCurvePV2012Green>
            """)));
    }

    [GoldenFact]
    public void Non_empty_masks_and_retouching_are_reported()
    {
        const string Item = "<rdf:Seq><rdf:li><rdf:Description crs:What=\"Correction\"/></rdf:li></rdf:Seq>";
        Assert.Equal(["MaskGroupBasedCorrections", "RetouchAreas"], Unapplied(Xmp("", $"""
            <crs:RetouchAreas>{Item}</crs:RetouchAreas><crs:MaskGroupBasedCorrections>{Item}</crs:MaskGroupBasedCorrections>
            <crs:PaintBasedCorrections><rdf:Seq/></crs:PaintBasedCorrections>
            """)));
    }

    [GoldenFact]
    public void Grayscale_conversion_is_applied()
    {
        Assert.Empty(Unapplied(Xmp("""crs:ConvertToGrayscale="True" """)));
        Assert.Empty(Unapplied(Xmp("""crs:ConvertToGrayscale="False" """)));
    }

    [GoldenFact]
    public void A_hue_only_colour_grade_is_not_reported()
    {
        Assert.Empty(Unapplied(Settings(("ColorGradeGlobalHue", 120), ("ColorGradeMidtoneHue", 40), ("SplitToningShadowHue", 200))));
        // With a saturation the grade is applied, so it is not reported either.
        Assert.Empty(Unapplied(Settings(("ColorGradeGlobalHue", 120), ("ColorGradeGlobalSat", 15))));
    }

    [GoldenFact]
    public void Structured_settings_are_not_read_without_develop() =>
        Assert.Empty(DevelopRenderer.Plan(N, Xmp("""crs:ConvertToGrayscale="True" """, $"<crs:ToneCurvePV2012>{SCurve}</crs:ToneCurvePV2012>"),
            DngDecodeOptions.Default).Unapplied);

    private const string Digest = "0123456789ABCDEF0123456789ABCDEF";

    private static DevelopSettings WithLook(string parameters) => DevelopSettings.Parse(Encoding.UTF8.GetBytes($"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:Exposure2012="+0.50">
        <crs:Look><rdf:Description crs:Name="Vivid" crs:Amount="1"><crs:Parameters><rdf:Description {parameters}/></crs:Parameters></rdf:Description></crs:Look>
        </rdf:Description></rdf:RDF></x:xmpmeta>
        """));

    private static string EmptyDir()
    {
        string dir = Path.Combine(Path.GetTempPath(), "mige-look-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [GoldenFact]
    public void A_look_whose_table_is_missing_is_set_and_noted()
    {
        string dir = EmptyDir();
        try
        {
            var p = DevelopRenderer.Plan(N, WithLook($"""crs:LookTable="{Digest}" """), new(ApplyXmpDevelop: true, LookDirectories: [dir]));
            Assert.NotNull(p.Settings.Look);
            Assert.Equal($"look 'Vivid': table not found (digest {Digest}); install Camera Raw profiles or pass --look-dir", Assert.Single(p.Notes));
        }
        finally { Directory.Delete(dir); }
    }

    [GoldenFact]
    public void Unsupported_look_parameters_are_noted()
    {
        var p = DevelopRenderer.Plan(N, WithLook("""crs:Contrast2012="+30" crs:Vibrance="+10" """), new(ApplyXmpDevelop: true, LookDirectories: []));
        Assert.NotNull(p.Settings.Look);
        Assert.Equal("look 'Vivid': not applied: Contrast2012, Vibrance", Assert.Single(p.Notes));
    }

    [GoldenFact]
    public void A_look_with_no_unsupported_parameters_has_no_notes()
    {
        var p = DevelopRenderer.Plan(N, WithLook(""), new(ApplyXmpDevelop: true, LookDirectories: []));
        Assert.NotNull(p.Settings.Look);
        Assert.Empty(p.Notes);
    }

    [ReferenceSetFact]
    public void A_real_look_is_read_and_its_notes_are_about_the_table_or_unsupported_parameters()
    {
        using var file = File.OpenRead(ReferenceSet.Path("IMG_9630-HDR.dng"));
        using var stream = new DngSharp.Dng.Sdk.IO.DngStream(file, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
        var container = DngSharp.Dng.Sdk.Container.DngContainer.Parse(stream);
        var xmp = container.TopLevelIfds[0].Find(DngTagCode.XMP)!;
        var settings = DevelopSettings.Parse(CameraProfileReader.ReadTagBytes(stream, xmp).Span);

        var p = DevelopRenderer.Plan(N, settings, new(ApplyXmpDevelop: true));
        Assert.NotNull(p.Settings.Look);
        // Holds with or without Camera Raw profiles installed: a missing table is the only table note.
        Assert.All(p.Notes.Where(n => n.Contains("table not found")), n => Assert.StartsWith("look '", n));
        Assert.All(p.Notes.Where(n => !n.Contains("table not found") && !n.StartsWith("crop")
            // The 96 px sample is too small for the colour noise radius.
            && !n.StartsWith("colour noise reduction:")), n => Assert.Contains("not applied:", n));
    }

    private static DevelopPlan HdrPlan(PreparedNegative n, DevelopSettings settings, double strength = 0.2,
        Dictionary<string, string>? overrides = null) =>
        DevelopRenderer.Plan(n, overrides is null ? settings : settings.With(overrides), new(ApplyXmpDevelop: true,
            Overrides: overrides, LookDirectories: [], Tuning: DevelopTuning.Defaults.With("Hdr.SdrStrength", strength)));

    [GoldenFact]
    public void Hdr_curve_applies_and_marks_the_mode_applied()
    {
        var p = HdrPlan(N, Settings(("HDREditMode", 1)));

        Assert.NotNull(p.Settings.ProfileOverride);
        Assert.Empty(p.Unapplied);
        Assert.Empty(p.Notes);
    }

    [GoldenFact]
    public void Hdr_curve_off_at_strength_0()
    {
        var p = HdrPlan(N, Settings(("HDREditMode", 1), ("SDRContrast", 20)), strength: 0);

        Assert.Null(p.Settings.ProfileOverride);
        Assert.Equal(["HDREditMode"], p.Unapplied);
        Assert.Empty(p.Notes);
    }

    [GoldenFact]
    public void Hdr_curve_declined_without_sdr_profile_render()
    {
        var hdr = N.Profile!.CopyForEdit();
        hdr.DynamicRange = ProfileDynamicRange.HighDynamicRange;
        (PreparedNegative, string)[] cases =
        [
            (ProfileToneCurveTests.Relabel(N, hdr, outputReferred: false), "HDR profile"),
            (ProfileToneCurveTests.Relabel(N, profile: null, outputReferred: false), "no camera profile"),
        ];

        foreach (var (n, reason) in cases)
        {
            var p = HdrPlan(n, Settings(("HDREditMode", 1), ("SDRContrast", 20)));

            Assert.Null(p.Settings.ProfileOverride);
            Assert.Equal($"HDR edit SDR curve not applied: {reason}", Assert.Single(p.Notes));
            Assert.Equal(["HDREditMode"], p.Unapplied);
        }
    }

    [GoldenFact]
    public void Set_override_turns_the_hdr_curve_off()
    {
        var p = HdrPlan(N, Xmp("""crs:HDREditMode="1" crs:SDRContrast="20" """),
            overrides: new() { ["HDREditMode"] = "0" });

        Assert.Null(p.Settings.ProfileOverride);
        Assert.Empty(p.Unapplied);
        Assert.Empty(p.Notes);
        Assert.Empty(p.Unrecognised);
    }

    [GoldenFact]
    public void Sdr_sliders_are_reported_only_in_hdr_edits()
    {
        var edit = HdrPlan(N, Settings(("HDREditMode", 1), ("SDRContrast", 20), ("SDRBlend", 0), ("HDRMaxValue", "+4.00")));
        Assert.Equal(["SDRContrast"], edit.Unapplied);

        var all = HdrPlan(N, Settings([("HDREditMode", 1), .. HdrSdrCurve.SdrNames.Select(n => (n, (object)5))]));
        Assert.Equal(["SDRBrightness", "SDRContrast", "SDRClarity", "SDRHighlights", "SDRShadows", "SDRWhites", "SDRBlend"], all.Unapplied);

        var given = HdrPlan(N, Settings(("HDREditMode", 1)), overrides: new() { ["SDRContrast"] = "20" });
        Assert.Equal(["SDRContrast"], given.Unapplied);

        Assert.Empty(HdrPlan(N, Settings(("HDREditMode", 0), ("SDRContrast", 20))).Unapplied);
    }

    [GoldenFact]
    public void Hdr_curve_composes_after_the_tone_sliders()
    {
        var settings = Settings(("Contrast2012", 50), ("HDREditMode", 1));
        var tuning = DevelopTuning.Defaults.With("Hdr.SdrStrength", 0.2).With("Tone.ContrastStrength", 1);
        var sliders = ToneSliders.Build(settings, tuning, tuning["Local.ToneBlend"])!;
        var hdr = HdrSdrCurve.Build(settings, tuning)!;

        var p = DevelopRenderer.Plan(N, settings, new(ApplyXmpDevelop: true, LookDirectories: [], Tuning: tuning));

        var expected = ProfileToneCurve.WithGammaCurve(N, new RenderSettings(), x => hdr(sliders(x))).ToneCurve!;
        var reversed = ProfileToneCurve.WithGammaCurve(N, new RenderSettings(), x => sliders(hdr(x))).ToneCurve!;
        Assert.NotEqual(expected, reversed); // premise: the order shows in the points
        Assert.Equal(expected, p.Settings.ProfileOverride!.ToneCurve!);
    }
}
