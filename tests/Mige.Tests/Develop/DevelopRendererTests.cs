using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Render;
using System.Text;
using DngSharp.Dng.Sdk.Tiff;
using DngSharp.Dng.Sdk.Imaging.Profile;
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
        Assert.All(p.Notes.Where(n => !n.Contains("table not found") && !n.StartsWith("crop")), n => Assert.Contains("not applied:", n));
    }
}
