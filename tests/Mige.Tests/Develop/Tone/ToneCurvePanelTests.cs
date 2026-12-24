using System.Text;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Tone;

namespace Mige.Tests.Develop.Tone;

public sealed class ToneCurvePanelTests
{
    private const string SplitProblem = "parametric curve: split points invalid, 25/50/75 used";

    private static DevelopSettings Xmp(string crsAttributes, string crsElements = "") => DevelopSettings.Parse(Encoding.UTF8.GetBytes($"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {crsAttributes}>
        {crsElements}
        </rdf:Description></rdf:RDF></x:xmpmeta>
        """));

    private static DevelopSettings Curve(string name, params string[] points) =>
        Xmp("", $"<crs:{name}><rdf:Seq>{string.Concat(points.Select(p => $"<rdf:li>{p}</rdf:li>"))}</rdf:Seq></crs:{name}>");

    private static Func<double, double> P(string crsAttributes) =>
        ToneCurvePanel.Parametric(Xmp(crsAttributes), DevelopTuning.Defaults, out _)!;

    private static Func<double, double> Pt(params string[] points) =>
        ToneCurvePanel.Point(Curve("ToneCurvePV2012", points), "ToneCurvePV2012", out _)!;

    [Fact]
    public void Parametric_names_are_the_four_regions() => Assert.Equal(
        ["ParametricShadows", "ParametricDarks", "ParametricLights", "ParametricHighlights"], ToneCurvePanel.ParametricNames);

    [Fact]
    public void All_zero_parametric_is_null()
    {
        Assert.Null(ToneCurvePanel.Parametric(Xmp("""crs:ParametricShadows="0" """), DevelopTuning.Defaults, out string? problem));
        Assert.Null(problem);
        Assert.Null(ToneCurvePanel.Parametric(DevelopSettings.Empty, DevelopTuning.Defaults, out _));
    }

    [Fact]
    public void Parametric_shadows_lift_shadows_and_keep_the_ends()
    {
        var f = P("""crs:ParametricShadows="+100" """);
        Assert.True(f(0.125) > 0.125);
        Assert.Equal(0.0, f(0), 9);
        Assert.Equal(1.0, f(1), 9);
        Assert.Equal(0.8, f(0.8), 9);
    }

    [Fact]
    public void Parametric_highlights_minus_darkens_only_the_top()
    {
        var f = P("""crs:ParametricHighlights="-100" """);
        Assert.True(f(0.875) < 0.875);
        Assert.Equal(0.3, f(0.3), 9);
    }

    // The peak is the tuned strength bounded by the room: R tanh(strength / R), R = gap / pi, and the gap
    // above the shadow centre (0.125) is 0.25. (Before the bound the peaks were 0.375 and 0.225.)
    [Fact]
    public void Parametric_peak_is_the_tuned_strength_within_the_room()
    {
        const double room = 0.25 / Math.PI;
        var settings = Xmp("""crs:ParametricShadows="+100" """);
        Assert.Equal(0.125 + room * Math.Tanh(0.25 / room), ToneCurvePanel.Parametric(settings, DevelopTuning.Defaults, out _)!(0.125), 9);
        var tuned = DevelopTuning.Defaults.With("Curve.ParametricStrength", 0.1);
        Assert.Equal(0.125 + room * Math.Tanh(0.1 / room), ToneCurvePanel.Parametric(settings, tuned, out _)!(0.125), 9);
    }

    [Fact]
    public void Small_amounts_shift_by_about_the_strength()
    {
        var f = P("""crs:ParametricDarks="+4" """);
        Assert.Equal(0.375 + 0.01, f(0.375), 3); // 0.00995: tanh(u) ~ u
    }

    [Fact]
    public void Darkening_has_the_room_below_and_lifting_the_room_above()
    {
        // The shadow centre has 0.125 below it and 0.25 above it.
        Assert.Equal(0.125 - 0.125 / Math.PI * Math.Tanh(0.25 / (0.125 / Math.PI)), P("""crs:ParametricShadows="-100" """)(0.125), 9);
        Assert.Equal(0.875 + 0.125 / Math.PI * Math.Tanh(0.25 / (0.125 / Math.PI)), P("""crs:ParametricHighlights="+100" """)(0.875), 9);
    }

    public static TheoryData<string> SplitSets => new()
    {
        "",
        """crs:ParametricShadowSplit="10" crs:ParametricMidtoneSplit="40" crs:ParametricHighlightSplit="90" """,
        """crs:ParametricShadowSplit="30" crs:ParametricMidtoneSplit="60" crs:ParametricHighlightSplit="80" """,
        """crs:ParametricShadowSplit="5" crs:ParametricMidtoneSplit="50" crs:ParametricHighlightSplit="55" """,
    };

    // Every combination of the four regions at -100/-50/0/50/100 (strength at its default and at its maximum)
    // is strictly increasing from 0 to 1 and stays inside (0, 1) between them, with nothing flattened.
    [Theory]
    [MemberData(nameof(SplitSets))]
    public void Every_slider_combination_is_strictly_increasing(string splits)
    {
        int[] values = [-100, -50, 0, 50, 100];
        foreach (double strength in new[] { 0.25, 1.0 })
        {
            var tuning = DevelopTuning.Defaults.With("Curve.ParametricStrength", strength);
            foreach (int a in values)
            foreach (int b in values)
            foreach (int c in values)
            foreach (int d in values)
            {
                if (a == 0 && b == 0 && c == 0 && d == 0) continue;
                var settings = Xmp($"""crs:ParametricShadows="{a}" crs:ParametricDarks="{b}" crs:ParametricLights="{c}" crs:ParametricHighlights="{d}" {splits}""");
                var f = ToneCurvePanel.Parametric(settings, tuning, out string? problem, out bool flattened)!;
                string at = $"{a}/{b}/{c}/{d} strength {strength} {splits}";
                Assert.True(problem is null, at);
                Assert.False(flattened, at);
                Assert.Equal(0.0, f(0), 12);
                Assert.Equal(1.0, f(1), 12);
                double last = 0;
                for (int i = 1; i < 512; i++)
                {
                    double y = f(i / 512.0);
                    Assert.True(y > last && y < 1, $"{at}: f({i}/512) = {y} after {last}");
                    last = y;
                }
            }
        }
    }

    [Fact]
    public void Parametric_never_turns_back()
    {
        var tuning = DevelopTuning.Defaults.With("Curve.ParametricStrength", 1);
        var f = ToneCurvePanel.Parametric(Xmp("""crs:ParametricShadows="+100" crs:ParametricDarks="-100" """), tuning, out _)!;
        double last = f(0);
        for (int i = 1; i <= 1000; i++)
        {
            double y = f(i / 1000.0);
            Assert.InRange(y, last, 1);
            last = y;
        }
    }

    // Neighbouring regions' weights sum to 1, so centres shifted alike lift what lies between them alike.
    // The bound gives Darks and Lights (0.25 of room above each) the same shift, so the lift is uniform
    // between their centres. (Before the bound all four shifts were 0.1 and the lift was uniform from 0.125
    // to 0.875.)
    [Fact]
    public void Equal_regions_lift_the_middle_uniformly()
    {
        const double room = 0.25 / Math.PI;
        var f = P("""crs:ParametricShadows="+40" crs:ParametricDarks="+40" crs:ParametricLights="+40" crs:ParametricHighlights="+40" """);
        for (int i = 0; i <= 10; i++)
        {
            double x = 0.375 + i * 0.025;
            Assert.Equal(room * Math.Tanh(0.1 / room), f(x) - x, 9);
        }
    }

    [Fact]
    public void Splits_move_the_regions()
    {
        var moved = P("""crs:ParametricShadows="+100" crs:ParametricShadowSplit="40" crs:ParametricMidtoneSplit="60" """);
        Assert.True(moved(0.2) > P("""crs:ParametricShadows="+100" """)(0.2));
    }

    [Theory]
    [InlineData("""crs:ParametricShadowSplit="60" crs:ParametricMidtoneSplit="50" """)]
    [InlineData("""crs:ParametricShadowSplit="0" """)]
    [InlineData("""crs:ParametricHighlightSplit="100" """)]
    public void Invalid_splits_fall_back_with_a_problem(string splits)
    {
        var f = ToneCurvePanel.Parametric(Xmp("""crs:ParametricDarks="+100" """ + splits), DevelopTuning.Defaults, out string? problem)!;
        var expected = P("""crs:ParametricDarks="+100" """);
        Assert.Equal(SplitProblem, problem);
        for (int i = 0; i <= 20; i++) Assert.Equal(expected(i / 20.0), f(i / 20.0), 12);
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("0")]
    public void A_point_curve_stored_as_a_scalar_is_invalid(string value)
    {
        Assert.Null(ToneCurvePanel.Point(Xmp($"""crs:ToneCurvePV2012="{value}" """), "ToneCurvePV2012", out string? problem));
        Assert.Equal("tone curve ToneCurvePV2012 ignored: invalid points", problem);
    }

    [Theory]
    [InlineData("""crs:ParametricShadowSplit="abc" """)]
    [InlineData("""crs:ParametricMidtoneSplit="NaN" crs:ParametricShadowSplit="40" """)]
    [InlineData("""crs:ParametricHighlightSplit="x" """)]
    public void Unparseable_splits_fall_back_with_a_problem(string splits) => Invalid_splits_fall_back_with_a_problem(splits);

    [Fact]
    public void Point_curve_passes_through_its_points()
    {
        var f = Pt("0, 0", "64, 96", "255, 255");
        Assert.Equal(96 / 255.0, f(64 / 255.0), 6);
    }

    [Theory]
    [InlineData("ToneCurvePV2012Red")]
    [InlineData("ToneCurvePV2012Green")]
    [InlineData("ToneCurvePV2012Blue")]
    public void Point_reads_the_named_curve(string name)
    {
        var f = ToneCurvePanel.Point(Curve(name, "0, 255", "255, 0"), name, out string? problem)!;
        Assert.Null(problem);
        Assert.Equal(0.75, f(0.25), 9);
    }

    [Fact]
    public void Identity_and_absent_point_curves_are_null()
    {
        Assert.Null(ToneCurvePanel.Point(Curve("ToneCurvePV2012", "0, 0", "255, 255"), "ToneCurvePV2012", out string? identity));
        Assert.Null(identity);
        Assert.Null(ToneCurvePanel.Point(DevelopSettings.Empty, "ToneCurvePV2012", out string? absent));
        Assert.Null(absent);
    }

    [Fact]
    public void A_diagonal_that_stops_short_of_the_ends_clips()
    {
        var f = Pt("0, 0", "200, 200");
        Assert.Equal(200 / 255.0, f(1), 9);
    }

    [Theory]
    [InlineData("0, 0")]
    [InlineData("0, 0|128, 100|128, 140|255, 255")]
    [InlineData("0, 0|300, 255")]
    [InlineData("0, -1|255, 255")]
    [InlineData("0, 0|a, b")]
    [InlineData("0, 0|255")]
    [InlineData("0, 0|NaN, 255")]
    public void Invalid_point_curves_are_null_with_a_problem(string points)
    {
        Assert.Null(ToneCurvePanel.Point(Curve("ToneCurvePV2012", points.Split('|')), "ToneCurvePV2012", out string? problem));
        Assert.Equal("tone curve ToneCurvePV2012 ignored: invalid points", problem);
    }

    [Fact]
    public void An_inverted_curve_is_reported_as_decreasing()
    {
        Assert.True(ToneCurvePanel.Decreases(Pt("0, 255", "255, 0")));
        Assert.False(ToneCurvePanel.Decreases(Pt("0, 0", "64, 96", "255, 255")));
    }

    [Theory]
    [InlineData(0.99, false)]
    [InlineData(1.01, true)]
    public void A_dip_counts_as_decreasing_only_beyond_one_code(double codes, bool expected) =>
        Assert.Equal(expected, ToneCurvePanel.Decreases(x => x < 0.5 ? 0.5 : 0.5 - codes / 255));

    [Fact]
    public void Decreases_allows_one_code_of_dip()
    {
        const double code = 1.0 / 255;
        Assert.False(ToneCurvePanel.Decreases(x => x < 0.5 ? 0.5 : 0.5 - code));
        Assert.True(ToneCurvePanel.Decreases(x => x < 0.5 ? 0.5 : 0.5 - 2 * code));

        // A smooth S-shaped fall of two codes between 0.4 and 0.6, rising again on both sides.
        Assert.True(ToneCurvePanel.Decreases(x =>
            x < 0.4 ? x + 0.1 + code
            : x > 0.6 ? x - 0.1 - code
            : 0.5 + code * Math.Cos(Math.PI * (x - 0.4) / 0.2)));
    }

    [Fact]
    public void Compose_applies_in_order_and_skips_nulls()
    {
        var f = ToneCurvePanel.Compose(x => x / 2, null, x => x + 0.25)!;
        Assert.Equal(0.5, f(0.5), 12);
        Assert.Null(ToneCurvePanel.Compose(null, null));
    }
}
