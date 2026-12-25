using System.Text.RegularExpressions;
using Mige.Codecs.Dng.Develop;

namespace Mige.Tests.Develop;

public sealed class DevelopTuningTests
{
    [Fact]
    public void Defaults_return_each_default()
    {
        Assert.NotEmpty(DevelopTuning.Known);
        Assert.All(DevelopTuning.Known, p => Assert.Equal(p.Default, DevelopTuning.Defaults[p.Name]));
        Assert.Empty(DevelopTuning.Defaults.Overrides);
    }

    [Fact]
    public void With_overrides_one_value_and_keeps_the_rest()
    {
        var tuned = DevelopTuning.Defaults.With("Tone.ContrastStrength", 1.5);

        Assert.Equal(1.5, tuned["Tone.ContrastStrength"]);
        Assert.Equal(new Dictionary<string, double> { ["Tone.ContrastStrength"] = 1.5 }, tuned.Overrides);
        Assert.All(DevelopTuning.Known.Where(p => p.Name != "Tone.ContrastStrength"), p => Assert.Equal(p.Default, tuned[p.Name]));
        Assert.Equal(0.00621, DevelopTuning.Defaults["Tone.ContrastStrength"]);
        Assert.Empty(DevelopTuning.Defaults.Overrides);
    }

    [Fact]
    public void Unknown_names_throw()
    {
        Assert.Throws<KeyNotFoundException>(() => DevelopTuning.Defaults["Nope.X"]);
        Assert.Throws<KeyNotFoundException>(() => DevelopTuning.Defaults.With("Nope.X", 0));
    }

    [Theory]
    [InlineData(-0.001)]
    [InlineData(2.001)]
    [InlineData(double.NaN)]
    public void Out_of_range_throws(double value) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => DevelopTuning.Defaults.With("Tone.ContrastStrength", value));

    [Fact]
    public void LumSatPower_has_a_positive_minimum()
    {
        // At 0, pow(0, 0) = 1 would scale greys.
        var parameter = Assert.Single(DevelopTuning.Known, p => p.Name == "Hsl.LumSatPower");

        Assert.Equal(0.1, parameter.Min);
        Assert.Equal(1, parameter.Default);
        Assert.Throws<ArgumentOutOfRangeException>(() => DevelopTuning.Defaults.With("Hsl.LumSatPower", 0));
    }

    [Fact]
    public void Highlights_start_allows_up_to_0_95()
    {
        // Part B's fit found it at its old 0.8 bound.
        var parameter = Assert.Single(DevelopTuning.Known, p => p.Name == "Tone.HighlightsStart");

        Assert.Equal(0.95, parameter.Max);
        Assert.Equal(0.95, DevelopTuning.Defaults.With("Tone.HighlightsStart", 0.95)["Tone.HighlightsStart"]);
    }

    [Fact]
    public void Names_are_unique_and_family_dot_name()
    {
        var names = DevelopTuning.Known.Select(p => p.Name).ToList();
        Assert.Equal(names.Count, names.Distinct(StringComparer.Ordinal).Count());
        Assert.All(names, n => Assert.Matches(new Regex(@"^[A-Z][A-Za-z0-9]*\.[A-Z][A-Za-z0-9]*$"), n));
    }
}
