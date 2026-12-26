using System.Text;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Tone;

namespace Mige.Tests.Develop.Tone;

public sealed class ToneSlidersTests
{
    private static DevelopSettings Xmp(string crsAttributes) => DevelopSettings.Parse(Encoding.UTF8.GetBytes($"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {crsAttributes}/>
        </rdf:RDF></x:xmpmeta>
        """));

    private static Func<double, double> Curve(string xmpAttrs) => ToneSliders.Build(Xmp(xmpAttrs), DevelopTuning.Defaults)!;

    [Fact]
    public void All_zero_is_null()
    {
        Assert.Null(ToneSliders.Build(Xmp("""crs:Contrast2012="0" """), DevelopTuning.Defaults));
        Assert.Null(ToneSliders.Build(DevelopSettings.Empty, DevelopTuning.Defaults));
    }

    [Fact]
    public void Shadows_lift_darks_and_leave_highlights()
    {
        var f = Curve("""crs:Shadows2012="+100" """);
        Assert.True(f(0.25) > 0.25);
        Assert.Equal(0.9, f(0.9), 9);
    }

    [Fact]
    public void Negative_shadows_darken_darks()
    {
        var f = Curve("""crs:Shadows2012="-100" """);
        Assert.True(f(0.25) < 0.25);
    }

    [Fact]
    public void Highlights_darken_brights_and_leave_darks()
    {
        var f = Curve("""crs:Highlights2012="-100" """);
        Assert.True(f(0.93) < 0.93);
        Assert.Equal(0.2, f(0.2), 9);
        Assert.Equal(1.0, f(1.0), 9);
    }

    [Fact]
    public void Positive_highlights_brighten_brights()
    {
        var f = Curve("""crs:Highlights2012="+100" """);
        Assert.True(f(0.93) > 0.93);
    }

    [Fact]
    public void Whites_and_blacks_move_the_ends()
    {
        // A refit may take a default strength to 0, so the direction is pinned with its own coefficients.
        var tuning = DevelopTuning.Defaults
            .With("Tone.WhitesStrength", 0.25).With("Tone.WhitesPower", 3)
            .With("Tone.BlacksStrength", 0.12).With("Tone.BlacksPower", 4);
        Assert.True(ToneSliders.Build(Xmp("""crs:Whites2012="+100" """), tuning)!(0.9) > 0.9);
        Assert.True(ToneSliders.Build(Xmp("""crs:Blacks2012="-100" """), tuning)!(0.1) < 0.1);
    }

    [Fact]
    public void Contrast_keeps_the_pivot_and_steepens()
    {
        // The fitted default strength is near zero, so the direction is pinned with its own coefficients.
        var tuning = DevelopTuning.Defaults.With("Tone.ContrastStrength", 0.5).With("Tone.ContrastPivot", 0.46);
        var f = ToneSliders.Build(Xmp("""crs:Contrast2012="+100" """), tuning)!;
        Assert.Equal(0.46, f(0.46), 3);
        Assert.True(f(0.25) < 0.25);
        Assert.True(f(0.75) > 0.75);
    }

    [Fact]
    public void Any_combination_stays_in_range_and_non_decreasing()
    {
        var random = new Random(4);
        for (int combo = 0; combo < 200; combo++)
        {
            var settings = Settings(random);
            if (ToneSliders.Build(settings, DevelopTuning.Defaults) is { } f) AssertMonotoneInRange(f);
        }
    }

    [Fact]
    public void Every_corner_stays_in_range_and_non_decreasing()
    {
        string[] values = ["-100", "0", "100"];
        for (int combo = 0; combo < 243; combo++)
        {
            int digits = combo;
            var settings = DevelopSettings.Empty.With(ToneSliders.Names.ToDictionary(n => n, _ =>
            {
                string value = values[digits % 3];
                digits /= 3;
                return value;
            }));
            if (ToneSliders.Build(settings, DevelopTuning.Defaults) is { } f) AssertMonotoneInRange(f);
        }
    }

    // A fit may try any coefficient in range, including fractional powers of values a step pushed below 0.
    [Fact]
    public void Any_coefficients_stay_in_range_and_non_decreasing()
    {
        var random = new Random(5);
        for (int combo = 0; combo < 200; combo++)
        {
            var tuning = DevelopTuning.Known.Aggregate(
                DevelopTuning.Defaults, (t, p) => t.With(p.Name, p.Min + random.NextDouble() * (p.Max - p.Min)));
            if (ToneSliders.Build(Settings(random), tuning) is { } f) AssertMonotoneInRange(f);
        }
    }

    private static DevelopSettings Settings(Random random) => DevelopSettings.Empty.With(
        ToneSliders.Names.ToDictionary(n => n, _ => random.Next(-100, 101).ToString(System.Globalization.CultureInfo.InvariantCulture)));

    private static void AssertMonotoneInRange(Func<double, double> f)
    {
        double previous = 0;
        for (int i = 0; i <= 1000; i++)
        {
            double y = f(i / 1000.0);
            Assert.InRange(y, previous, 1); // also fails on NaN
            previous = y;
        }
    }
}
