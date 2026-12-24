using System.Text;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Tests.Develop.Post;
using Mige.Tests.Support;

namespace Mige.Tests.Develop.Color;

public sealed class GrayscaleMixTests
{
    private static readonly double[] Zeros = new double[8];

    private static HueSatMap.HsbModify Edit(double hue, double sat, double val, double[] mixer,
        ProfileTableEncoding encoding = ProfileTableEncoding.Linear) =>
        GrayscaleMix.Edit(hue, sat, val, mixer, DevelopTuning.Defaults, encoding);

    // A packet whose look holds these crs: parameters, as attributes of crs:Parameters.
    internal static string LookPacket(string topAttributes, string parameters) => $"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {topAttributes}>
         <crs:Look>
          <rdf:Description crs:Name="Test B&amp;W" crs:Amount="1">
           <crs:Parameters>
            <rdf:Description {parameters}/>
           </crs:Parameters>
          </rdf:Description>
         </crs:Look>
        </rdf:Description></rdf:RDF></x:xmpmeta>
        """;

    [Theory]
    [InlineData(0, 0.5)]
    [InlineData(45, 1)]
    [InlineData(200, 0.1)]
    [InlineData(359, 0)]
    public void Greys_are_unchanged(double hue, double val)
    {
        var mixer = new double[] { 200, -200, 50, 0, 100, -100, 30, -30 };
        foreach (var encoding in new[] { ProfileTableEncoding.Linear, ProfileTableEncoding.Srgb })
        {
            var e = Edit(hue, 0, val, mixer, encoding);
            Assert.Equal(0, e.HueShift);
            Assert.Equal(0, e.SatScale);
            Assert.Equal(1, e.ValScale, 1e-5);
        }
    }

    [Fact]
    public void Mix_zero_is_prophoto_luminance()
    {
        Assert.Equal(0.2880, Edit(0, 1, 1, Zeros).ValScale, 1e-3);
        Assert.Equal(0.7119, Edit(120, 1, 1, Zeros).ValScale, 1e-3);
        Assert.Equal(0, Edit(120, 1, 1, Zeros).SatScale);
    }

    [Fact]
    public void Red_mix_raises_red()
    {
        var red = new double[] { 100, 0, 0, 0, 0, 0, 0, 0 };

        Assert.True(Edit(0, 1, 1, red).ValScale > Edit(0, 1, 1, Zeros).ValScale);
        // Green is not in the red band.
        Assert.Equal(Edit(120, 1, 1, Zeros).ValScale, Edit(120, 1, 1, red).ValScale, 1e-6);
    }

    [Fact]
    public void A_dark_mix_is_floored_at_zero()
    {
        var dark = new double[] { -200, 0, 0, 0, 0, 0, 0, 0 };

        Assert.Equal(0, Edit(0, 1, 1, dark).ValScale);
    }

    [Fact]
    public void Srgb_encoding_scales_the_encoded_value()
    {
        // At the encoded value v the table gives SrgbLinear(v * ValScale), which must be k * SrgbLinear(v).
        const double v = 0.6;
        double k = Edit(0, 1, v, Zeros).ValScale;
        double scale = Edit(0, 1, v, Zeros, ProfileTableEncoding.Srgb).ValScale;

        Assert.Equal(k * Mige.Codecs.Dng.Develop.Post.PostPixels.Linear((float)v),
            Mige.Codecs.Dng.Develop.Post.PostPixels.Linear((float)(v * scale)), 1e-5);
    }

    [GoldenFact]
    public void One_value_division_srgb_table_uses_half()
    {
        // An sRGB-encoded look table with one value division: the cell has no value, so the edit is taken at v_c = 0.5.
        PreparedNegative golden;
        using (var stream = File.OpenRead(GoldenData.SamplePath("21_orientation_1"))) golden = DngDevelop.Prepare(stream);
        var data = new float[90 * 16 * 3];
        for (int i = 0; i < data.Length; i += 3) (data[i + 1], data[i + 2]) = (1, 1);
        var profile = golden.Profile!.CopyForEdit();
        profile.LookTable = new HueSatMap(90, 16, 1, data) { ValueEncoding = ProfileTableEncoding.Srgb };
        var n = PreparedNegatives.WithProfile(golden, profile);
        var settings = DevelopSettings.Empty.With(new Dictionary<string, string> { ["ConvertToGrayscale"] = "True", ["GrayMixerRed"] = "+40" });
        var mixer = GrayscaleMix.Mixer(settings, null, settings.Packet.Span)!;

        var plan = DevelopRenderer.Plan(n, settings, new(ApplyXmpDevelop: true, LookDirectories: []));

        HueSatMap At(double v) => LookTableBuilder.Compose(profile.LookTable,
            (h, sat, _) => GrayscaleMix.Edit(h, sat, v, mixer, DevelopTuning.Defaults, ProfileTableEncoding.Srgb));
        var actual = plan.Settings.ProfileOverride!.LookTable!;
        Assert.Equal(ProfileTableEncoding.Srgb, actual.ValueEncoding);
        Assert.Equal(Data(At(0.5)), Data(actual));
        Assert.NotEqual(Data(At(1)), Data(actual)); // premise: the value the edit is taken at matters
        Assert.Empty(plan.Notes);
    }

    private static float[] Data(HueSatMap map)
    {
        var data = new float[map.EntryCount * 3];
        map.CopyTo(data);
        return data;
    }

    [Fact]
    public void LookParameters_reads_nested_parameters()
    {
        var packet = Encoding.UTF8.GetBytes(LookPacket("", """crs:ConvertToGrayscale="True" crs:GrayMixerRed="+20" """));

        var parameters = LookParameters.Read(packet);

        Assert.Equal("True", parameters["ConvertToGrayscale"]);
        Assert.Equal("+20", parameters["GrayMixerRed"]);
    }

    [Fact]
    public void LookParameters_reads_leaf_elements()
    {
        var packet = Encoding.UTF8.GetBytes("""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/">
             <crs:Look rdf:parseType="Resource">
              <crs:Name>Mono</crs:Name>
              <crs:Parameters rdf:parseType="Resource">
               <crs:GrayMixerBlue>-30</crs:GrayMixerBlue>
              </crs:Parameters>
             </crs:Look>
            </rdf:Description></rdf:RDF></x:xmpmeta>
            """);

        Assert.Equal("-30", LookParameters.Read(packet)["GrayMixerBlue"]);
    }

    [Theory]
    [InlineData("")]
    [InlineData("<not xml")]
    [InlineData("""<x:xmpmeta xmlns:x="adobe:ns:meta/"/>""")]
    public void LookParameters_is_empty_without_a_look(string text) =>
        Assert.Empty(LookParameters.Read(Encoding.UTF8.GetBytes(text)));

    [Fact]
    public void Mixer_is_null_without_grayscale()
    {
        var s = TestImages.Settings("""crs:GrayMixerRed="+40" """);

        Assert.Null(GrayscaleMix.Mixer(s, null, s.Packet.Span));
    }

    [Fact]
    public void Mixer_top_level_wins_then_look_then_zero()
    {
        var packet = Encoding.UTF8.GetBytes(LookPacket("""crs:GrayMixerRed="+10" """,
            """crs:ConvertToGrayscale="True" crs:GrayMixerRed="+20" crs:GrayMixerBlue="-30" """));
        var s = DevelopSettings.Parse(packet);
        var look = new CreativeLook("Test", null, null, Unsupported: ["ConvertToGrayscale", "GrayMixerBlue", "GrayMixerRed"]);

        var mixer = GrayscaleMix.Mixer(s, look, packet);

        Assert.NotNull(mixer);
        Assert.Equal([10, 0, 0, 0, 0, -30, 0, 0], mixer);
    }
}
