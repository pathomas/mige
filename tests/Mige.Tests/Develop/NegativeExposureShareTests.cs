using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Develop;

// A negative develop exposure is split into a linear share (a uniform Stage 3 gain) and a native remainder.
public class NegativeExposureShareTests
{
    private const string Share = "Tone.NegativeExposureLinearShare";
    private const string Sample = "21_orientation_1";

    // Built once per process: preparing a negative decodes and demosaics the sample.
    private static readonly Lazy<PreparedNegative> Negative = new(() =>
    {
        using var file = File.OpenRead(GoldenData.SamplePath(Sample));
        return DngDevelop.Prepare(file);
    });

    private static PreparedNegative N => Negative.Value;

    // A develop render with Exposure2012 from --set at the given share.
    private static DecodedImage Develop(double exposure, double? share) =>
        DngDevelop.Render(N, DevelopSettings.Empty, new DngDecodeOptions(
            Overrides: new Dictionary<string, string> { ["Exposure2012"] = exposure.ToString(System.Globalization.CultureInfo.InvariantCulture) },
            LookDirectories: [],
            Tuning: share is { } s ? DevelopTuning.Defaults.With(Share, s) : null), backend: null, _ => { });

    // A render without develop, with the modes given explicitly.
    private static DecodedImage Native(double exposure, bool linear) =>
        DngDevelop.Render(N, DevelopSettings.Empty, new DngDecodeOptions(Exposure: exposure, RecoverHighlights: true, LinearNegativeExposure: linear),
            backend: null, _ => { });

    private static double Mean(DecodedImage image) => image.Pixels.Average(b => (double)b);

    [Fact]
    public void Share_is_a_tuning_entry_defaulting_to_one()
    {
        var parameter = Assert.Single(DevelopTuning.Known, p => p.Name == Share);
        Assert.Equal((1.0, 0.0, 1.0), (parameter.Default, parameter.Min, parameter.Max));
    }

    [GoldenFact]
    public void Share_one_matches_the_linear_mode() =>
        Assert.True(ImageDiff.Compare(Develop(-2, 1), Native(-2, linear: true)).Max <= 1);

    [GoldenFact]
    public void Share_zero_matches_native() =>
        Assert.True(ImageDiff.Compare(Develop(-2, 0), Native(-2, linear: false)).Max <= 1);

    [GoldenFact]
    public void A_positive_exposure_is_unchanged() =>
        Assert.Equal(Develop(1, null).Pixels, Develop(1, 0.5).Pixels);

    [GoldenFact]
    public void Half_share_lies_between()
    {
        double linear = Mean(Develop(-2, 1)), native = Mean(Develop(-2, 0)), half = Mean(Develop(-2, 0.5));
        Assert.True(linear < half && half < native, $"linear {linear}, half {half}, native {native}");
    }

    [GoldenFact]
    public void Plan_splits_the_exposure()
    {
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, Exposure: -2, LookDirectories: [],
            Tuning: DevelopTuning.Defaults.With(Share, 0.25));
        var plan = DevelopRenderer.Plan(N, DevelopSettings.Empty, options);
        Assert.Equal(-1.5, plan.Settings.Exposure, 12);
        Assert.False(plan.Settings.LinearNegativeExposure);
        Assert.True(plan.Settings.RecoverHighlights);
        // The linear share is a uniform gain of 2^(0.25 * -2) on Stage 3.
        var source = N.Stage3.Buffer.AsTypedSpan<float>();
        var scaled = plan.Negative.Stage3.Buffer.AsTypedSpan<float>();
        int at = 0;
        while (!(source[at] > 0.1f)) at++;
        Assert.Equal(source[at] * Math.Pow(2, -0.5), scaled[at], 5);
        Assert.Same(N.Stage3, DevelopRenderer.Plan(N, DevelopSettings.Empty, options with { Exposure = 1 }).Negative.Stage3);
        // The --linear-negative-exposure switch keeps the whole exposure in dngSharp's linear mode.
        var forced = DevelopRenderer.Plan(N, DevelopSettings.Empty, options with { LinearNegativeExposure = true });
        Assert.Equal((-2.0, true), (forced.Settings.Exposure, forced.Settings.LinearNegativeExposure));
        Assert.Same(N.Stage3, forced.Negative.Stage3);
    }
}
