using System.Text;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Color;

namespace Mige.Tests.Develop.Color;

public sealed class ColorSlidersTests
{
    private static DevelopSettings Xmp(string crsAttributes) => DevelopSettings.Parse(Encoding.UTF8.GetBytes($"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {crsAttributes}/>
        </rdf:RDF></x:xmpmeta>
        """));

    // Round coefficients, so the expected factors can be worked out by hand and do not move with a refit.
    private static readonly DevelopTuning Round = DevelopTuning.Defaults
        .With("Color.SaturationStrength", 1)
        .With("Color.VibranceStrength", 1)
        .With("Color.VibrancePower", 1)
        .With("Color.VibranceNegativeStrength", 1)
        .With("Color.VibranceFalloff", 2)
        .With("Color.VibranceSkinProtect", 0.5);

    private static Func<double, double, double, HueSatMap.HsbModify> E(string crsAttributes) =>
        ColorSliders.Build(Xmp(crsAttributes), Round)!;

    // Hue and saturation at every node of the default 90 by 16 look table grid.
    private static readonly (double Hue, double Sat)[] Cells =
        [.. from i in Enumerable.Range(0, 90) from j in Enumerable.Range(0, 16) select (i * 4.0, j / 15.0)];

    [Fact]
    public void All_zero_is_null()
    {
        Assert.Null(ColorSliders.Build(Xmp("""crs:Vibrance="0" crs:Saturation="0" """), DevelopTuning.Defaults));
        Assert.Null(ColorSliders.Build(DevelopSettings.Empty, DevelopTuning.Defaults));
    }

    [Fact]
    public void Names_are_the_two_sliders() => Assert.Equal(["Vibrance", "Saturation"], ColorSliders.Names);

    [Fact]
    public void Saturation_plus_100_doubles_the_sat_scale_everywhere()
    {
        var e = E("""crs:Saturation="+100" """);
        foreach (var (h, s) in Cells)
        {
            var m = e(h, s, 1);
            Assert.Equal(2f, m.SatScale, 5);
            Assert.Equal(0f, m.HueShift);
            Assert.Equal(1f, m.ValScale);
        }
    }

    [Fact]
    public void Saturation_minus_100_is_grey() => Assert.Equal(0f, E("""crs:Saturation="-100" """)(200, 0.5, 1).SatScale, 6);

    [Fact]
    public void Vibrance_boosts_low_saturation_more()
    {
        var e = E("""crs:Vibrance="+100" """);
        Assert.Equal(1.64f, e(200, 0.2, 1).SatScale, 4);
        Assert.Equal(1.04f, e(200, 0.8, 1).SatScale, 4);
        Assert.Equal(1f, e(200, 1, 1).SatScale, 6);
    }

    [Fact]
    public void Vibrance_protects_skin_hues()
    {
        var e = E("""crs:Vibrance="+100" """);
        Assert.Equal(1.5f, e(35, 0, 1).SatScale, 4);
        Assert.Equal(2f, e(200, 0, 1).SatScale, 4);
        Assert.Equal(2f, e(0, 0, 1).SatScale, 4);
    }

    [Fact]
    public void Negative_vibrance_desaturates_low_saturation() =>
        Assert.Equal(0f, E("""crs:Vibrance="-100" """)(200, 0, 1).SatScale, 6);

    [Fact]
    public void Negative_vibrance_at_minus_100_keeps_muted_colours()
    {
        var e = ColorSliders.Build(Xmp("""crs:Vibrance="-100" """), DevelopTuning.Defaults)!;
        Assert.True(e(200, 0.3, 1).SatScale > 0);
    }

    [Fact]
    public void Negative_vibrance_uses_its_own_strength()
    {
        var tuning = Round.With("Color.VibranceNegativeStrength", 0.5);
        var e = ColorSliders.Build(Xmp("""crs:Vibrance="-100" """), tuning)!;
        Assert.Equal(0.5f, e(200, 0, 1).SatScale, 6);
    }

    [Fact]
    public void Positive_vibrance_ignores_the_negative_strength()
    {
        var settings = Xmp("""crs:Vibrance="+100" """);
        var expected = ColorSliders.Build(settings, DevelopTuning.Defaults)!;
        var changed = ColorSliders.Build(settings, DevelopTuning.Defaults.With("Color.VibranceNegativeStrength", 0))!;
        foreach (var (h, s) in Cells)
        {
            Assert.Equal(expected(h, s, 1).SatScale, changed(h, s, 1).SatScale);
        }
    }

    [Fact]
    public void Factors_multiply() =>
        Assert.Equal(1.6875f, E("""crs:Saturation="+50" crs:Vibrance="+50" """)(200, 0.5, 1).SatScale, 4);

    // Camera Raw's +100 does over four times what its +50 does (exports of 2026-12-30).
    [Fact]
    public void A_power_makes_a_low_vibrance_do_less_than_its_share()
    {
        var squared = Round.With("Color.VibrancePower", 2);
        float At(string vibrance) => ColorSliders.Build(Xmp($"""crs:Vibrance="{vibrance}" """), squared)!(200, 0, 1).SatScale;

        Assert.Equal(2f, At("+100"), 4);
        Assert.Equal(1.25f, At("+50"), 4);
        // Below 0 the slider stays in proportion.
        Assert.Equal(0.5f, At("-50"), 4);
    }

    [Fact]
    public void Extremes_never_go_negative_or_nan()
    {
        var tuning = DevelopTuning.Known.Where(p => p.Name.StartsWith("Color.", StringComparison.Ordinal))
            .Aggregate(DevelopTuning.Defaults, (t, p) => t.With(p.Name, p.Max));
        foreach (var saturation in new[] { -100, 100 })
        {
            foreach (var vibrance in new[] { -100, 100 })
            {
                var e = ColorSliders.Build(Xmp($"""crs:Saturation="{saturation}" crs:Vibrance="{vibrance}" """), tuning)!;
                foreach (var (h, s) in Cells)
                {
                    float scale = e(h, s, 1).SatScale;
                    Assert.True(float.IsFinite(scale) && scale >= 0, $"{saturation}/{vibrance} at {h}, {s}: {scale}");
                }
            }
        }
    }

    [Fact]
    public void Values_beyond_100_are_clamped()
    {
        var beyond = E("""crs:Saturation="250" """);
        var full = E("""crs:Saturation="+100" """);
        for (int i = 0; i < 10; i++)
        {
            var (h, s) = Cells[i * 137];
            Assert.Equal(full(h, s, 1).SatScale, beyond(h, s, 1).SatScale);
        }
    }
}
