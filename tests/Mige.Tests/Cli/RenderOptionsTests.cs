using DngSharp.Dng.Sdk.Imaging.Profile;
using Mige.Cli;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Codecs.Dng.Develop.Tone;

namespace Mige.Tests.Cli;

public class RenderOptionsTests
{
    private static DngDecodeOptions Extract(ref string[] args)
    {
        Assert.True(RenderOptions.TryExtract(ref args, out var options, out var error), error);
        Assert.Null(error);
        return options;
    }

    [Fact]
    public void No_options_gives_default_and_leaves_args()
    {
        string[] args = ["a.dng", "b.jpg"];
        var o = Extract(ref args);
        Assert.Equal(DngDecodeOptions.Default, o);
        Assert.Null(o.Overrides);
        Assert.Null(o.LookDirectories);
        Assert.False(o.DevelopEnabled);
        Assert.Equal(["a.dng", "b.jpg"], args);
    }

    [Fact]
    public void Set_accepts_the_detail_modifiers()
    {
        string[] args = ["--set", "SharpenRadius=2", "--set", "SharpenDetail=30", "--set", "SharpenEdgeMasking=10",
            "--set", "ColorNoiseReductionDetail=60", "--set", "ColorNoiseReductionSmoothness=10"];
        var o = Extract(ref args);
        Assert.Equal(["ColorNoiseReductionDetail", "ColorNoiseReductionSmoothness", "SharpenDetail", "SharpenEdgeMasking", "SharpenRadius"],
            o.Overrides!.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Set_accepts_every_tone_panel_hsl_and_crop_angle_name()
    {
        string[] names = [.. ToneCurvePanel.ParametricNames, .. ToneCurvePanel.SplitNames, .. HslAdjust.Names, "CropAngle"];
        string[] args = [.. names.SelectMany(name => new[] { "--set", name + "=10" })];
        var o = Extract(ref args);
        Assert.Equal(names.Order(StringComparer.Ordinal), o.Overrides!.Keys.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Every_parametric_and_hsl_slider_has_the_slider_range()
    {
        foreach (string name in ToneCurvePanel.ParametricNames.Concat(HslAdjust.Names))
        {
            Assert.True(CameraRawSet.TryGetRange(name, out double min, out double max), name);
            Assert.Equal((-100, 100), (min, max));
        }
    }

    // Every M9 slider and modifier the plan applies, at a value inside its range.
    public static TheoryData<string> M9Names => new(
    [
        "ConvertToGrayscale", .. GrayscaleMix.Names,
        "PostCropVignetteAmount", "PostCropVignetteMidpoint", "PostCropVignetteFeather", "PostCropVignetteRoundness",
        "PostCropVignetteStyle", "PostCropVignetteHighlightContrast", "GrainAmount", "GrainSize", "GrainFrequency",
        "SplitToningShadowHue", "SplitToningShadowSaturation", "SplitToningHighlightHue",
        "SplitToningHighlightSaturation", "SplitToningBalance", "ColorGradeShadowHue", "ColorGradeShadowSat",
        "ColorGradeHighlightHue", "ColorGradeHighlightSat", "ColorGradeBalance", "ColorGradeMidtoneHue",
        "ColorGradeMidtoneSat", "ColorGradeGlobalHue", "ColorGradeGlobalSat", "ColorGradeShadowLum",
        "ColorGradeMidtoneLum", "ColorGradeHighlightLum", "ColorGradeGlobalLum", "ColorGradeBlending",
        "Clarity2012", "Texture", "Dehaze", "LuminanceSmoothing", "LuminanceNoiseReductionDetail",
        "LuminanceNoiseReductionContrast",
    ]);

    [Theory]
    [MemberData(nameof(M9Names))]
    public void Set_accepts_every_M9_name_inside_its_range(string name)
    {
        string value = name == "ConvertToGrayscale" ? "true" : name == "PostCropVignetteStyle" ? "2" : "1";
        string[] args = ["--set", $"{name}={value}"];
        var o = Extract(ref args);
        Assert.Equal(name == "ConvertToGrayscale" ? "True" : value, o.Overrides![name]);

        if (name == "ConvertToGrayscale") return;
        Assert.True(CameraRawSet.TryGetRange(name, out double min, out double max), name);
        foreach (double edge in new[] { min, max })
        {
            args = ["--set", FormattableString.Invariant($"{name}={edge}")];
            Assert.Single(Extract(ref args).Overrides!);
        }

        foreach (double outside in new[] { min - 1, max + 1 })
        {
            args = ["--set", FormattableString.Invariant($"{name}={outside}")];
            Assert.False(RenderOptions.TryExtract(ref args, out _, out var error));
            Assert.Contains(FormattableString.Invariant($"expects a number from {min} to {max}"), error);
        }
    }

    [Theory]
    [InlineData("ParametricShadowSplit=0")]
    [InlineData("ParametricHighlightSplit=100")]
    public void Set_accepts_a_split_at_the_ends_of_its_range(string assignment)
    {
        string[] args = ["--set", assignment];
        Assert.Single(Extract(ref args).Overrides!);
    }

    [Theory]
    [InlineData("Contrast2012")]
    [InlineData("Highlights2012")]
    [InlineData("Shadows2012")]
    [InlineData("Whites2012")]
    [InlineData("Blacks2012")]
    [InlineData("Saturation")]
    [InlineData("Vibrance")]
    [InlineData("ParametricShadows")]
    [InlineData("ParametricDarks")]
    [InlineData("ParametricLights")]
    [InlineData("ParametricHighlights")]
    [InlineData("HueAdjustmentRed")]
    [InlineData("SaturationAdjustmentMagenta")]
    [InlineData("LuminanceAdjustmentAqua")]
    public void Set_accepts_a_tone_or_colour_slider_at_the_ends_of_its_range(string name)
    {
        string[] args = ["--set", $"{name}=-100", "--set", $"{name}=100"];
        Assert.Equal("100", Extract(ref args).Overrides![name]);
        Assert.True(CameraRawSet.TryGetRange(name, out double min, out double max), name);
        Assert.Equal((-100, 100), (min, max));
    }

    [Fact]
    public void Xmp_develop()
    {
        string[] args = ["a.dng", "--xmp-develop", "b.jpg"];
        var o = Extract(ref args);
        Assert.True(o.ApplyXmpDevelop);
        Assert.Equal(["a.dng", "b.jpg"], args);
    }

    [Theory]
    [InlineData("0.5", 0.5)]
    [InlineData("+0.50", 0.5)]
    [InlineData("-1.25", -1.25)]
    [InlineData("10", 10)]
    [InlineData("-10", -10)]
    public void Exposure(string text, double expected)
    {
        string[] args = ["a.dng", "--exposure", text, "b.jpg"];
        var o = Extract(ref args);
        Assert.Equal(expected, o.Exposure);
        Assert.False(o.ApplyXmpDevelop);
        Assert.Equal(["a.dng", "b.jpg"], args);
    }

    [Fact]
    public void Flags()
    {
        string[] args = ["--recover-highlights", "a.dng", "--linear-negative-exposure", "b.jpg"];
        var o = Extract(ref args);
        Assert.True(o.RecoverHighlights);
        Assert.True(o.LinearNegativeExposure);
        Assert.False(o.DevelopEnabled);
        Assert.Equal(["a.dng", "b.jpg"], args);
    }

    [Fact]
    public void Set_implies_develop_and_last_wins()
    {
        string[] args = ["a.dng", "b.jpg", "--set", "Exposure2012=0.5", "--set", "Exposure2012=+1.0", "--set", "HasCrop=true", "--set", "WhiteBalance=Daylight"];
        var o = Extract(ref args);
        Assert.True(o.ApplyXmpDevelop);
        Assert.True(o.DevelopEnabled);
        Assert.Equal("+1.0", o.Overrides!["Exposure2012"]);
        Assert.Equal("True", o.Overrides["HasCrop"]);
        Assert.Equal("Daylight", o.Overrides["WhiteBalance"]);
        Assert.Equal(["a.dng", "b.jpg"], args);
    }

    [Fact]
    public void All_options_together()
    {
        string dir = Path.GetTempPath();
        string[] args = ["a.dng", "--xmp-develop", "--exposure", "1", "--recover-highlights",
            "--linear-negative-exposure", "--set", "CropTop=0.1", "--look-dir", dir, "b.jpg"];
        var o = Extract(ref args);
        Assert.True(o.ApplyXmpDevelop);
        Assert.Equal(1, o.Exposure);
        Assert.True(o.RecoverHighlights);
        Assert.True(o.LinearNegativeExposure);
        Assert.Equal("0.1", o.Overrides!["CropTop"]);
        Assert.Equal(dir, o.LookDirectories![0]);
        Assert.Equal(1 + XmpLook.DefaultSearchDirectories.Count, o.LookDirectories.Count);
        Assert.Equal(["a.dng", "b.jpg"], args);
    }

    [Fact]
    public void Look_dir_implies_develop()
    {
        string dir = Path.GetTempPath();
        string[] args = ["a.dng", "--look-dir", dir, "b.jpg"];
        var o = Extract(ref args);
        Assert.True(o.ApplyXmpDevelop);
        Assert.True(o.DevelopEnabled);
        Assert.Null(o.Overrides);
        Assert.Equal(["a.dng", "b.jpg"], args);
    }

    [Theory]
    [InlineData("as shot")]
    [InlineData("AS SHOT")]
    [InlineData("As Shot")]
    public void Set_white_balance_as_shot_is_normalised(string value)
    {
        string[] args = ["a.dng", "--set", "WhiteBalance=" + value, "b.jpg"];
        Assert.Equal("As Shot", Extract(ref args).Overrides!["WhiteBalance"]);
    }

    [Fact]
    public void Set_white_balance_other_values_are_kept()
    {
        string[] args = ["a.dng", "--set", "WhiteBalance=daylight", "b.jpg"];
        Assert.Equal("daylight", Extract(ref args).Overrides!["WhiteBalance"]);
    }

    [Theory]
    [InlineData(new[] { "a.dng", "--exposure" }, "--exposure requires a number")]
    [InlineData(new[] { "a.dng", "--exposure", "lots" }, "--exposure requires a number")]
    [InlineData(new[] { "a.dng", "--exposure", "NaN" }, "--exposure requires a number")]
    [InlineData(new[] { "a.dng", "--exposure", "Infinity" }, "--exposure requires a number")]
    [InlineData(new[] { "a.dng", "--exposure", "-Infinity" }, "--exposure requires a number")]
    [InlineData(new[] { "a.dng", "--exposure", "11" }, "between -10 and 10")]
    [InlineData(new[] { "a.dng", "--exposure", "-10.5" }, "between -10 and 10")]
    [InlineData(new[] { "a.dng", "--set" }, "--set requires a value")]
    [InlineData(new[] { "a.dng", "--set", "Exposure2012" }, "--set expects Name=value")]
    [InlineData(new[] { "a.dng", "--set", "=5" }, "--set expects Name=value")]
    [InlineData(new[] { "a.dng", "--set", "Contrast=5" }, "unknown setting 'Contrast'")]
    [InlineData(new[] { "a.dng", "--set", "exposure2012=5" }, "unknown setting 'exposure2012'")]
    [InlineData(new[] { "a.dng", "--set", "Exposure2012=big" }, "--set Exposure2012 expects a number")]
    [InlineData(new[] { "a.dng", "--set", "HasCrop=maybe" }, "True or False")]
    [InlineData(new[] { "a.dng", "--set", "ConvertToGrayscale=1" }, "--set ConvertToGrayscale expects True or False")]
    [InlineData(new[] { "a.dng", "--set", "PostCropVignetteStyle=1.5" }, "expects 1, 2 or 3")]
    [InlineData(new[] { "a.dng", "--set", "GrainSize=-5" }, "from 0 to 100")]
    [InlineData(new[] { "a.dng", "--set", "GrayMixerRed=201" }, "from -200 to 200")]
    [InlineData(new[] { "a.dng", "--set", "Saturation=150" }, "--set Saturation expects a number from -100 to 100, got '150'")]
    [InlineData(new[] { "a.dng", "--set", "Contrast2012=-101" }, "--set Contrast2012 expects a number from -100 to 100, got '-101'")]
    [InlineData(new[] { "a.dng", "--set", "HueAdjustmentRed=500" }, "--set HueAdjustmentRed expects a number from -100 to 100, got '500'")]
    [InlineData(new[] { "a.dng", "--set", "LuminanceAdjustmentBlue=-101" }, "--set LuminanceAdjustmentBlue expects a number from -100 to 100")]
    [InlineData(new[] { "a.dng", "--set", "ParametricShadows=-300" }, "--set ParametricShadows expects a number from -100 to 100, got '-300'")]
    [InlineData(new[] { "a.dng", "--set", "ParametricHighlights=101" }, "--set ParametricHighlights expects a number from -100 to 100")]
    [InlineData(new[] { "a.dng", "--look-dir" }, "--look-dir requires a value")]
    [InlineData(new[] { "a.dng", "--look-dir", "Z:\\no\\such\\dir\\ever" }, "look directory not found")]
    [InlineData(new[] { "a.dng", "--set", "ParametricShadowSplit=-1" }, "from 0 to 100")]
    [InlineData(new[] { "a.dng", "--set", "ParametricMidtoneSplit=101" }, "from 0 to 100")]
    [InlineData(new[] { "a.dng", "--set", "ParametricHighlightSplit=high" }, "--set ParametricHighlightSplit expects a number")]
    [InlineData(new[] { "a.dng", "--set", "ToneCurvePV2012=0, 0" }, "unknown setting 'ToneCurvePV2012'")]
    public void Rejects_bad_usage(string[] args, string messagePart)
    {
        Assert.False(RenderOptions.TryExtract(ref args, out _, out var error));
        Assert.Contains(messagePart, error);
    }
}
