using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Tone;

namespace Mige.Tests.Develop.Tone;

public class HdrSdrCurveTests
{
    private static Func<double, double>? Build(string mode, double strength, double? start = null, double? end = null)
    {
        var tuning = DevelopTuning.Defaults.With("Hdr.SdrStrength", strength);
        if (start is { } a) tuning = tuning.With("Hdr.SdrStart", a);
        if (end is { } e) tuning = tuning.With("Hdr.SdrEnd", e);
        return HdrSdrCurve.Build(DevelopSettings.Empty.With(new Dictionary<string, string> { [HdrSdrCurve.ModeName] = mode }), tuning);
    }

    // Separate from the behaviour tests: a fit changes this default.
    [Fact]
    public void Default_strength_is_the_fitted_value() =>
        Assert.Equal(0.17, Assert.Single(DevelopTuning.Known, p => p.Name == "Hdr.SdrStrength").Default);

    [Fact]
    public void Null_without_hdr_edit_or_strength()
    {
        Assert.Null(Build("0", 0.2));
        Assert.Null(Build("1", 0));
        Assert.Null(HdrSdrCurve.Build(DevelopSettings.Empty, DevelopTuning.Defaults.With("Hdr.SdrStrength", 0.2)));
    }

    [Fact]
    public void Curve_follows_the_bump()
    {
        var f = Build("1", 0.2, start: 0.5, end: 1.5)!;

        Assert.Equal(0.25, f(0.25));
        Assert.Equal(0.8, f(1.0), 1e-3);
        Assert.Equal(0.65, f(0.75), 1e-3);
    }

    [Fact]
    public void Hdr_curve_is_monotone_and_bounded()
    {
        var f = Build("1", 0.5, start: 0, end: 1)!;

        double previous = 0;
        for (int i = 0; i <= 2000; i++)
        {
            double y = f(i / 2000.0);
            Assert.InRange(y, 0, 1);
            Assert.True(y >= previous, $"decreases at {i / 2000.0}");
            previous = y;
        }
    }
}
