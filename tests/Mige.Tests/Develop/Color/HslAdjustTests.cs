using System.Text;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Color;

namespace Mige.Tests.Develop.Color;

public sealed class HslAdjustTests
{
    private static DevelopSettings Xmp(string attributes) => DevelopSettings.Parse(Encoding.UTF8.GetBytes($"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {attributes}/>
        </rdf:RDF></x:xmpmeta>
        """));

    private static Func<double, double, double, HueSatMap.HsbModify> E(string attributes) =>
        HslAdjust.Edit(Xmp(attributes), DevelopTuning.Defaults)!;

    [Fact]
    public void Names_are_the_24_sliders()
    {
        Assert.Equal(24, HslAdjust.Names.Count);
        Assert.Equal("HueAdjustmentRed", HslAdjust.Names[0]);
        Assert.Equal("SaturationAdjustmentRed", HslAdjust.Names[8]);
        Assert.Equal("LuminanceAdjustmentMagenta", HslAdjust.Names[23]);
        Assert.All(HslAdjust.Names, name => Assert.Contains(name, CameraRawDefaults.KnownSliders));
    }

    [Fact]
    public void Red_hue_plus_moves_toward_orange_and_minus_toward_magenta()
    {
        Assert.Equal(15, E("""crs:HueAdjustmentRed="+100" """)(0, 1, 1).HueShift, 4);
        Assert.Equal(-30, E("""crs:HueAdjustmentRed="-100" """)(0, 1, 1).HueShift, 4);
    }

    [Fact]
    public void Blue_saturation_minus_100_desaturates_blue_only()
    {
        var e = E("""crs:SaturationAdjustmentBlue="-100" """);

        Assert.Equal(0, e(240, 1, 1).SatScale, 6);
        Assert.Equal(1, e(60, 1, 1).SatScale, 6);
    }

    [Fact]
    public void Luminance_leaves_greys()
    {
        var e = E("""crs:LuminanceAdjustmentAqua="-100" """);

        Assert.Equal(1, e(180, 0, 1).ValScale, 9);
        Assert.Equal(0.5, e(180, 1, 1).ValScale, 6);
    }

    [Fact]
    public void Every_band_at_the_same_luminance_darkens_evenly_between_centres()
    {
        var e = E(string.Concat(HueBands.Names.Select(band => $"""crs:LuminanceAdjustment{band}="-100" """)));

        Assert.Equal(0.5, e(15, 1, 1).ValScale, 6);
    }

    [Fact]
    public void All_zero_is_null() =>
        Assert.Null(HslAdjust.Edit(Xmp("""crs:HueAdjustmentRed="0" """), DevelopTuning.Defaults));
}
