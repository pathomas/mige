using System.Text;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Tiff;
using Mige.Codecs.Dng.Develop;
using Mige.Tests.Support;

namespace Mige.Tests.Develop;

public class DevelopSettingsTests
{
    private static DevelopSettings P(string crsAttributes, string children = "") => DevelopSettings.Parse(Encoding.UTF8.GetBytes($"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {crsAttributes}>{children}</rdf:Description>
        </rdf:RDF></x:xmpmeta>
        """));

    [Fact] public void Reads_attribute_form_with_leading_plus() =>
        Assert.Equal(0.5, P("""crs:Exposure2012="+0.50" """).GetDouble("Exposure2012", 0));

    [Fact] public void Knows_whether_the_packet_has_any_camera_raw_content()
    {
        Assert.False(DevelopSettings.Empty.HasCameraRawContent);
        Assert.False(DevelopSettings.Parse(Encoding.UTF8.GetBytes("""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/" dc:format="image/dng"/>
            </rdf:RDF></x:xmpmeta>
            """)).HasCameraRawContent);
        Assert.True(P("""crs:Exposure2012="0" """).HasCameraRawContent);
        Assert.True(P("", "<crs:PaintBasedCorrections><rdf:Seq/></crs:PaintBasedCorrections>").HasCameraRawContent); // an empty crs: element
        Assert.True(P("", "<crs:Exposure2012></crs:Exposure2012>").HasCameraRawContent);
        Assert.True(DevelopSettings.Empty.With(new Dictionary<string, string> { ["Exposure2012"] = "1" }).HasCameraRawContent);
    }

    [Fact] public void Reads_element_form() =>
        Assert.Equal(-1.25, P("", "<crs:Exposure2012>-1.25</crs:Exposure2012>").GetDouble("Exposure2012", 0));

    [Fact] public void Skips_structured_children() =>
        Assert.DoesNotContain("ToneCurvePV2012", P("", "<crs:ToneCurvePV2012><rdf:Seq><rdf:li>0, 0</rdf:li></rdf:Seq></crs:ToneCurvePV2012>").Names);

    [Fact] public void Records_structured_children_that_have_content()
    {
        var s = P("", """
            <crs:ToneCurvePV2012><rdf:Seq><rdf:li>0, 0</rdf:li><rdf:li>255, 255</rdf:li></rdf:Seq></crs:ToneCurvePV2012>
            <crs:RetouchAreas><rdf:Seq><rdf:li><rdf:Description crs:SpotType="heal"/></rdf:li></rdf:Seq></crs:RetouchAreas>
            <crs:LensBlur crs:Version="1" crs:Active="true"/>
            <crs:PaintBasedCorrections><rdf:Seq/></crs:PaintBasedCorrections>
            """);
        Assert.Equal(["0, 0", "255, 255"], s.Structured["ToneCurvePV2012"].Items);
        Assert.Single(s.Structured["RetouchAreas"].Items);
        Assert.Equal("true", s.Structured["LensBlur"].Fields["Active"]);
        Assert.DoesNotContain("PaintBasedCorrections", s.Structured.Keys); // no content
        Assert.DoesNotContain("LensBlur", s.Names);
    }

    [Fact] public void Overrides_keep_the_structured_children()
    {
        var s = P("", "<crs:ToneCurvePV2012><rdf:Seq><rdf:li>0, 10</rdf:li></rdf:Seq></crs:ToneCurvePV2012>");
        Assert.Contains("ToneCurvePV2012", s.With(new Dictionary<string, string> { ["Vibrance"] = "1" }).Structured.Keys);
        Assert.Empty(DevelopSettings.Empty.Structured);
    }

    [Fact] public void Ignores_nested_descriptions_inside_structured_values()
    {
        var s = P("""crs:ConvertToGrayscale="False" crs:Exposure2012="+0.50" """,
            """
            <crs:Look><rdf:Description crs:Name="Vivid" crs:Amount="1" crs:UUID="X">
            <crs:Parameters><rdf:Description crs:ConvertToGrayscale="True" crs:Exposure2012="+9.00"/></crs:Parameters>
            </rdf:Description></crs:Look>
            """);
        Assert.Equal(0.5, s.GetDouble("Exposure2012", 0));
        Assert.Equal("False", s.GetString("ConvertToGrayscale"));
        Assert.DoesNotContain("Name", s.Names);
        Assert.DoesNotContain("Amount", s.Names);
        Assert.DoesNotContain("UUID", s.Names);
    }

    [Fact] public void Several_descriptions_are_merged()
    {
        var s = DevelopSettings.Parse(Encoding.UTF8.GetBytes("""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:Exposure2012="+0.50"/>
            <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:Contrast2012="+20"/>
            </rdf:RDF></x:xmpmeta>
            """));
        Assert.Equal(0.5, s.GetDouble("Exposure2012", 0));
        Assert.Equal(20, s.GetDouble("Contrast2012", 0));
    }

    [Fact] public void Empty_packet_is_Empty() => Assert.Same(DevelopSettings.Empty, DevelopSettings.Parse(default));

    [Fact] public void Malformed_xml_throws_FormatException() =>
        Assert.Throws<FormatException>(() => DevelopSettings.Parse("<x:xmpmeta><rdf:RDF"u8));

    [Fact] public void Overrides_win_and_keep_the_packet()
    {
        var s = P("""crs:Contrast2012="+5" """);
        var o = s.With(new Dictionary<string, string> { ["Contrast2012"] = "20", ["Vibrance"] = "10" });
        Assert.Equal(20, o.GetDouble("Contrast2012", 0)); Assert.Equal(10, o.GetDouble("Vibrance", 0));
        Assert.True(o.Packet.Span.SequenceEqual(s.Packet.Span));
    }

    [Fact] public void Packet_without_crs_properties_keeps_the_packet_but_has_no_names()
    {
        var s = P("");
        Assert.NotSame(DevelopSettings.Empty, s);
        Assert.Empty(s.Names);
        Assert.False(s.Packet.IsEmpty);
    }

    [Fact] public void Reads_a_packet_with_bom_xpacket_wrapper_and_trailing_padding()
    {
        string xml = "<?xpacket begin='\uFEFF' id='W5M0MpCehiHzreSzNTczkc9d'?>"
            + """<x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">"""
            + """<rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:Vibrance="+12"/>"""
            + "</rdf:RDF></x:xmpmeta>" + new string(' ', 200) + "\n<?xpacket end='w'?>";
        byte[] body = Encoding.UTF8.GetBytes(xml);
        byte[] withBom = [0xEF, 0xBB, 0xBF, .. body];
        Assert.Equal(12, DevelopSettings.Parse(body).GetDouble("Vibrance", 0));
        Assert.Equal(12, DevelopSettings.Parse(withBom).GetDouble("Vibrance", 0));
        Assert.Equal(12, DevelopSettings.Parse(Encoding.UTF8.GetBytes(xml[xml.IndexOf("<x:xmpmeta", StringComparison.Ordinal)..])).GetDouble("Vibrance", 0));
    }

    [Fact] public void Accessors()
    {
        var s = P("""crs:HasCrop="True" crs:WhiteBalance="As Shot" crs:Bad="abc" """);
        Assert.True(s.GetBool("HasCrop"));
        Assert.False(s.GetBool("Missing"));
        Assert.Equal("As Shot", s.GetString("WhiteBalance"));
        Assert.Null(s.GetString("Missing"));
        Assert.False(s.TryGetDouble("Bad", out _));
        Assert.Equal(7, s.GetDouble("Bad", 7));
    }

    [Theory]
    [InlineData("""crs:Contrast2012="+5" """, "Contrast2012", true)]
    [InlineData("""crs:Contrast2012="0" """, "Contrast2012", false)]
    [InlineData("""crs:SharpenRadius="+1.0" """, "SharpenRadius", false)]
    [InlineData("""crs:Sharpness="40" """, "Sharpness", true)]
    [InlineData("""crs:Sharpness="0" """, "Sharpness", false)]
    [InlineData("""crs:Temperature="5200" crs:WhiteBalance="As Shot" """, "Temperature", false)]
    [InlineData("""crs:Temperature="5200" crs:WhiteBalance="Custom" """, "Temperature", true)]
    [InlineData("""crs:Temperature="5200" """, "Temperature", false)]
    [InlineData("""crs:LensProfileEnable="1" """, "LensProfileEnable", true)]
    [InlineData("""crs:LensProfileEnable="0" """, "LensProfileEnable", false)]
    [InlineData("""crs:Contrast2012="abc" """, "Contrast2012", false)]
    [InlineData("", "Vibrance", false)]
    [InlineData("""crs:ColorGradeGlobalHue="120" """, "ColorGradeGlobalHue", false)] // hue only: no effect
    [InlineData("""crs:ColorGradeGlobalHue="120" crs:ColorGradeGlobalSat="20" """, "ColorGradeGlobalHue", true)]
    [InlineData("""crs:SplitToningShadowHue="200" """, "SplitToningShadowHue", false)]
    [InlineData("""crs:PerspectiveScale="100" """, "PerspectiveScale", false)]
    [InlineData("""crs:PerspectiveScale="90" """, "PerspectiveScale", true)]
    [InlineData("""crs:WhiteBalance="As Shot" """, "WhiteBalance", false)]
    [InlineData("""crs:WhiteBalance="Daylight" """, "WhiteBalance", true)]
    [InlineData("""crs:ConvertToGrayscale="False" """, "ConvertToGrayscale", false)]
    [InlineData("""crs:ConvertToGrayscale="True" """, "ConvertToGrayscale", true)]
    public void IsActive(string attrs, string name, bool expected) =>
        Assert.Equal(expected, CameraRawDefaults.IsActive(P(attrs), name));

    [Fact] public void Known_sliders_are_complete_and_have_defaults()
    {
        Assert.Equal(KnownSlidersCount, CameraRawDefaults.KnownSliders.Count);
        Assert.Equal(CameraRawDefaults.KnownSliders.Count, CameraRawDefaults.KnownSliders.Distinct().Count());
        Assert.All(CameraRawDefaults.KnownSliders, n => Assert.Contains(n, CameraRawDefaults.Defaults.Keys));
        Assert.Equal(40, CameraRawDefaults.Defaults["Sharpness"]);
        Assert.Equal(50, CameraRawDefaults.Defaults["ColorGradeBlending"]);
        Assert.Equal(0, CameraRawDefaults.Defaults["Exposure2012"]);
    }

    [Fact] public void No_effect_names_are_neither_sliders_nor_checks()
    {
        Assert.Empty(CameraRawDefaults.NoEffect.Intersect(CameraRawDefaults.KnownSliders));
        Assert.Empty(CameraRawDefaults.NoEffect.Intersect(CameraRawDefaults.OtherChecks));
        Assert.Empty(CameraRawDefaults.OtherChecks.Intersect(CameraRawDefaults.KnownSliders));
    }

    [Theory]
    [InlineData("<rdf:li>0, 0</rdf:li><rdf:li>255, 255</rdf:li>", false)]
    [InlineData("<rdf:li>0, 0</rdf:li><rdf:li>128, 128</rdf:li><rdf:li>255, 255</rdf:li>", false)]
    [InlineData("<rdf:li>0, 0</rdf:li><rdf:li>128, 150</rdf:li><rdf:li>255, 255</rdf:li>", true)]
    [InlineData("<rdf:li>0, 20</rdf:li><rdf:li>255, 255</rdf:li>", true)]
    [InlineData("<rdf:li>not a point</rdf:li>", true)]
    [InlineData("<rdf:li>0, 0</rdf:li><rdf:li>200, 200</rdf:li>", true)] // clips
    [InlineData("<rdf:li>128, 128</rdf:li>", true)] // invalid
    public void Tone_curve_is_active_unless_identity(string items, bool expected) =>
        Assert.Equal(expected, CameraRawDefaults.IsActive(
            P("", $"<crs:ToneCurvePV2012Red><rdf:Seq>{items}</rdf:Seq></crs:ToneCurvePV2012Red>"), "ToneCurvePV2012Red"));

    [Fact] public void A_tone_curve_stored_as_a_scalar_is_active() =>
        Assert.True(CameraRawDefaults.IsActive(P("""crs:ToneCurvePV2012="abc" """), "ToneCurvePV2012"));

    [Theory]
    [InlineData("-1.000000, -1.000000, -1.000000", false)] // Camera Raw's unused placeholder
    [InlineData("-1.000000, 0.350000, -1.000000", true)]
    public void Point_colors_are_active_unless_placeholder(string item, bool expected) =>
        Assert.Equal(expected, CameraRawDefaults.IsActive(
            P("", $"<crs:PointColors><rdf:Seq><rdf:li>{item}</rdf:li></rdf:Seq></crs:PointColors>"), "PointColors"));

    // 13 basics + 24 colour mixer + 4 parametric + Sharpness, LuminanceSmoothing, ColorNoiseReduction
    // + PostCropVignetteAmount, GrainAmount + 3 colour grading + CropAngle, LensProfileEnable, PerspectiveRotate
    // + 9 colour grading (hues, global, luminance) + 12 lens and perspective + 7 calibration + HDREditMode
    // + Glow, ReshapeAmount + 4 colour grading aliases (shadow and highlight hue and saturation)
    private const int KnownSlidersCount = 13 + 24 + 4 + 3 + 2 + 3 + 3 + 9 + 12 + 7 + 1 + 2 + 4;

    [ReferenceSetFact]
    public void Parses_a_real_camera_raw_packet()
    {
        var s = EmbeddedXmp("IMG_9630-HDR.dng");
        Assert.True(s.GetBool("HasCrop"));
        Assert.Equal(0.229861, s.GetDouble("CropTop", 0), 6);
        Assert.Equal("As Shot", s.GetString("WhiteBalance"));
        Assert.DoesNotContain("Amount", s.Names);
        Assert.DoesNotContain("UUID", s.Names);
    }

    /// <summary>
    /// Reads the XMP tag (700) of IFD 0 straight from the container: no Prepare, so no
    /// decode of the (up to 60 MP) raster.
    /// </summary>
    private static DevelopSettings EmbeddedXmp(string fileName)
    {
        using var file = File.OpenRead(ReferenceSet.Path(fileName));
        using var stream = new DngStream(file, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
        var container = DngContainer.Parse(stream);
        var xmp = container.TopLevelIfds[0].Find(DngTagCode.XMP);
        Assert.NotNull(xmp);
        return DevelopSettings.Parse(CameraProfileReader.ReadTagBytes(stream, xmp).Span);
    }
}
