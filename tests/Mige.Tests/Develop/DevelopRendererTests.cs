using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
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

    [GoldenFact]
    public void Lists_active_sliders_it_does_not_apply_in_known_order() =>
        Assert.Equal(["Contrast2012", "Highlights2012", "Vibrance", "Sharpness"],
            DevelopRenderer.Plan(N, Settings(("Vibrance", 10), ("Sharpness", 40), ("Highlights2012", -50), ("Contrast2012", 5), ("Exposure2012", 1), ("Saturation", 0)),
                new(ApplyXmpDevelop: true)).Unapplied);

    [GoldenFact]
    public void Crop_with_angle_is_applied_straight_and_reported()
    {
        var p = DevelopRenderer.Plan(N, Settings(("HasCrop", "True"), ("CropTop", 0.1), ("CropLeft", 0.1), ("CropBottom", 0.9), ("CropRight", 0.9), ("CropAngle", 2.5)), new(ApplyXmpDevelop: true));
        Assert.IsType<CropStep>(Assert.Single(p.PostSteps));
        Assert.Contains("CropAngle", p.Unapplied);
    }

    [GoldenFact]
    public void Bad_crop_becomes_a_note_not_a_step()
    {
        var p = DevelopRenderer.Plan(N, Settings(("HasCrop", "True"), ("CropTop", 0.9), ("CropLeft", 0), ("CropBottom", 0.1), ("CropRight", 1)), new(ApplyXmpDevelop: true));
        Assert.Empty(p.PostSteps);
        Assert.Single(p.Notes);
    }
}
