using System.Diagnostics;
using Mige.Codecs.Dng.Develop;
using Mige.DevelopFit;
using Mige.Tests.Support;
using ReferenceSet = Mige.DevelopFit.ReferenceSet;
using TestData = Mige.Tests.Support.ReferenceSet;

namespace Mige.Tests.DevelopFit;

public sealed class ReferenceSetScanTests : IDisposable
{
    private const string Plain = "21_orientation_1"; // no embedded Camera Raw settings
    private const string Float = "14_hdr_sdr_profiles"; // floating point, no Camera Raw settings
    private const string Developed = "01_jxl_linear_raw_integer"; // embedded exposure, shadows and white balance

    private readonly string _dir = Directory.CreateTempSubdirectory("mige-scan-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private string Dng(string name, string sample = Plain)
    {
        string path = Path.Combine(_dir, name + ".dng");
        File.Copy(GoldenData.SamplePath(sample), path);
        return path;
    }

    private string Touch(string fileName)
    {
        string path = Path.Combine(_dir, fileName);
        File.WriteAllBytes(path, [0]);
        return path;
    }

    private void Sidecar(string name, string crsAttributes, string crsElements = "") =>
        File.WriteAllText(Path.Combine(_dir, name + ".xmp"), $"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:ProcessVersion="15.4" {crsAttributes}>
               {crsElements}
              </rdf:Description>
             </rdf:RDF>
            </x:xmpmeta>
            """);

    private const string Look = """<crs:Look><rdf:Description crs:Name="Adobe Color"/></crs:Look>""";

    private const string OneItem = """<rdf:Seq><rdf:li><rdf:Description crs:What="Correction"/></rdf:li></rdf:Seq>""";

    private ReferenceCase Single() => Assert.Single(ReferenceSet.Scan(_dir));

    [GoldenFact]
    public void Pairs_and_orphans_are_found()
    {
        string b = Dng("b"), a = Dng("a"), upper = Dng("B2");
        string jpeg = Touch("a.jpg");
        string orphan = Touch("lonely.jpg");
        Touch("notes.txt");
        Directory.CreateDirectory(Path.Combine(_dir, "sub"));
        File.Copy(a, Path.Combine(_dir, "sub", "nested.dng"));

        var cases = ReferenceSet.Scan(_dir);

        Assert.Equal(["B2", "a", "b"], cases.Select(c => c.Name)); // ordinal
        Assert.Equal([upper, a, b], cases.Select(c => c.DngPath));
        Assert.Equal([null, jpeg, null], cases.Select(c => c.JpegPath));
        Assert.Equal([orphan], ReferenceSet.Orphans(_dir));
    }

    [GoldenFact]
    public void The_file_glob_filters_cases_by_dng_file_name()
    {
        Dng("IMG_1");
        Dng("IMG_2");
        Dng("other");

        Assert.Equal(["IMG_1", "IMG_2"], ReferenceSet.Scan(_dir, "img_*").Select(c => c.Name));
    }

    [GoldenFact]
    public void Test_jpegs_are_not_references()
    {
        Dng("a");
        Touch("a.cpu.test.jpg");
        Touch("a.gpu.test.jpg");
        Dng("x.cpu.test");
        Touch("x.cpu.test.jpg");

        Assert.All(ReferenceSet.Scan(_dir), c => Assert.Null(c.JpegPath));
        Assert.Empty(ReferenceSet.Orphans(_dir));
    }

    [GoldenFact]
    public void Group_names_follow_the_fixed_order()
    {
        Dng("a");
        Sidecar("a", """crs:Shadows2012="+20" crs:Exposure2012="+1" """, Look);

        var found = Single();

        Assert.Equal("Exposure2012+Shadows2012+Look", found.Group);
        Assert.Null(found.ExcludeReason);
        Assert.Equal(
            ["Exposure2012", "Contrast2012", "Highlights2012", "Shadows2012", "Whites2012", "Blacks2012", "Vibrance", "Saturation", "Temperature", "Tint"],
            ReferenceSet.GroupNames);
    }

    [GoldenFact]
    public void Family_tokens_follow_the_fixed_order()
    {
        Dng("a");
        Sidecar("a", """crs:SaturationAdjustmentRed="+10" crs:ParametricDarks="+20" crs:Shadows2012="+20" """, Look);

        Assert.Equal("Shadows2012+Parametric+HSL+Look", Single().Group);
    }

    [GoldenFact]
    public void Curves_and_the_crop_angle_are_family_tokens()
    {
        Dng("a");
        Sidecar("a", """crs:HasCrop="True" crs:CropAngle="2" """,
            "<crs:ToneCurvePV2012Blue><rdf:Seq><rdf:li>0, 0</rdf:li><rdf:li>128, 140</rdf:li><rdf:li>255, 255</rdf:li></rdf:Seq></crs:ToneCurvePV2012Blue>");

        Assert.Equal("ToneCurve+CropAngle", Single().Group);
    }

    [GoldenFact]
    public void No_sliders_is_group_none()
    {
        Dng("a");
        Sidecar("a", ""); // processed by Camera Raw, nothing changed

        var found = Single();

        Assert.Equal("none", found.Group);
        Assert.Null(found.ExcludeReason);
        Assert.Null(found.SidecarNote);
    }

    [GoldenFact]
    public void An_unprocessed_float_file_is_group_defaults()
    {
        // No settings at all, so Camera Raw's defaults; their Adobe Color look is not a look of the file's own.
        Dng("a", Float);

        var found = Single();

        Assert.Equal("Defaults", found.Group);
        Assert.Null(found.ExcludeReason);
        Assert.Equal(CameraRawDefaults.UnprocessedNote, found.SidecarNote);
    }

    [GoldenFact]
    public void An_unprocessed_integer_file_is_group_none()
    {
        Dng("a");

        var found = Single();

        Assert.Equal("none", found.Group);
        Assert.Null(found.SidecarNote);
    }

    [GoldenFact]
    public void An_unprocessed_float_file_with_its_own_look_keeps_the_look_token()
    {
        Dng("a", Float);
        File.WriteAllText(Path.Combine(_dir, "a.xmp"), $"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:Exposure2012="+1">{Look}</rdf:Description>
            </rdf:RDF></x:xmpmeta>
            """);

        Assert.Equal("Exposure2012+Look+Defaults", Single().Group);
    }

    [GoldenTheory]
    [InlineData("MaskGroupBasedCorrections")]
    [InlineData("GradientBasedCorrections")]
    [InlineData("CircularGradientBasedCorrections")]
    [InlineData("PaintBasedCorrections")]
    [InlineData("RetouchAreas")]
    [InlineData("RemoveAreas")]
    public void Masks_exclude_the_case(string name)
    {
        Dng("a");
        Sidecar("a", """crs:Exposure2012="+1" """, $"<crs:{name}>{OneItem}</crs:{name}>");

        var found = Single();

        Assert.Equal($"local adjustments: {name}", found.ExcludeReason);
        Assert.Equal("Exposure2012", found.Group);
    }

    [GoldenFact]
    public void Point_colours_and_lens_blur_are_named_together()
    {
        Dng("a");
        Sidecar("a", "",
            """<crs:PointColors><rdf:Seq><rdf:li>1, 2, 3</rdf:li></rdf:Seq></crs:PointColors><crs:LensBlur crs:Active="True"/>""");

        Assert.Equal("local adjustments: PointColors, LensBlur", Single().ExcludeReason);
    }

    [GoldenFact]
    public void Sidecar_beats_embedded_for_grouping()
    {
        Dng("a", Developed);
        string embedded = Single().Group;
        Assert.StartsWith("Exposure2012+", embedded);
        Assert.Contains("Shadows2012", embedded);

        Sidecar("a", """crs:Vibrance="+10" """);

        Assert.Equal("Vibrance", Single().Group);
    }

    [GoldenFact]
    public void A_broken_sidecar_falls_back_to_the_embedded_settings()
    {
        Dng("a", Developed);
        string embedded = Single().Group;

        File.WriteAllText(Path.Combine(_dir, "a.xmp"), "<not xml");

        var found = Single();

        Assert.Equal(embedded, found.Group);
        Assert.StartsWith("sidecar 'a.xmp' ignored", found.SidecarNote);
    }

    [Fact]
    public void A_file_that_is_not_a_dng_is_still_a_case()
    {
        Touch("bad.dng");

        var found = Single();

        Assert.Equal("none", found.Group); // not floating point, so no defaults
        Assert.Null(found.ExcludeReason);
    }

    // The plan expected no such file. IMG_0983-HDR has ParametricLights and ParametricHighlights -28, so it is
    // the one reference file whose render M8 changes (docs/develop-baseline-2026-12.md).
    [ReferenceSetFact]
    public void Only_IMG_0983_HDR_uses_the_M8_settings()
    {
        string[] m8 = ["ToneCurve", "Parametric", "HSL", "CropAngle"];

        var users = ReferenceSet.Scan(TestData.Root!).Where(c => c.Group.Split('+').Intersect(m8).Any());

        Assert.Equal(["IMG_0983-HDR"], users.Select(c => c.Name));
    }

    [ReferenceSetFact]
    public void Reference_set_scans_in_under_ten_seconds()
    {
        var clock = Stopwatch.StartNew();

        var cases = ReferenceSet.Scan(TestData.Root!);

        clock.Stop();
        Assert.Equal(266, cases.Count);
        Assert.Equal(248, cases.Count(c => c.JpegPath is not null));
        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(10), $"scan took {clock.Elapsed}");
    }
}
