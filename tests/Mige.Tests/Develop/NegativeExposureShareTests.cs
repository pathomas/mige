using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Pixels;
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
    private static DecodedImage Develop(double exposure, double? share, PreparedNegative? negative = null) =>
        DngDevelop.Render(negative ?? N, DevelopSettings.Empty, Options(exposure, share), backend: null, _ => { });

    private static DngDecodeOptions Options(double exposure, double? share, params (string Name, string Value)[] more)
    {
        var overrides = new Dictionary<string, string> { ["Exposure2012"] = exposure.ToString(System.Globalization.CultureInfo.InvariantCulture) };
        foreach (var (name, value) in more) overrides[name] = value;
        return new DngDecodeOptions(Overrides: overrides, LookDirectories: [],
            Tuning: share is { } s ? DevelopTuning.Defaults.With(Share, s) : null);
    }

    // A plan as DngDevelop.Render makes it, with the overrides merged into the settings.
    private static DevelopPlan PlanOf(PreparedNegative negative, DngDecodeOptions options) =>
        DevelopRenderer.Plan(negative, DevelopSettings.Empty.With(options.Overrides!), options);

    // A render without develop, with the modes given explicitly.
    private static DecodedImage Native(double exposure, bool linear) =>
        DngDevelop.Render(N, DevelopSettings.Empty, new DngDecodeOptions(Exposure: exposure, RecoverHighlights: true, LinearNegativeExposure: linear),
            backend: null, _ => { });

    // The Stage 3 sample at (row, col) on plane, in Stage 3's own coordinates.
    private static int At(SimpleImage image, int row, int col, uint plane) =>
        (int)(image.Buffer.OffsetBytes(row, col, plane) / sizeof(float));

    private static float[] Snapshot(SimpleImage image) => image.Buffer.AsTypedSpan<float>().ToArray();

    private static double Mean(DecodedImage image) => image.Pixels.Average(b => (double)b);

    [Fact]
    public void Share_is_a_tuning_entry_defaulting_to_the_fitted_value()
    {
        var parameter = Assert.Single(DevelopTuning.Known, p => p.Name == Share);
        Assert.Equal((0.65, 0.0, 1.0), (parameter.Default, parameter.Min, parameter.Max));
    }

    [GoldenFact]
    public void Share_one_matches_the_linear_mode() =>
        Assert.True(ImageDiff.Compare(Develop(-2, 1), Native(-2, linear: true)).Max <= 1);

    [GoldenFact]
    public void Share_zero_matches_native() =>
        Assert.True(ImageDiff.Compare(Develop(-2, 0), Native(-2, linear: false)).Max <= 1);

    [GoldenFact]
    public void A_positive_exposure_is_unchanged()
    {
        Assert.Equal(Develop(1, null).Pixels, Develop(1, 0.5).Pixels);
        Assert.Equal(Develop(0, null).Pixels, Develop(0, 0.5).Pixels);
    }

    [GoldenFact]
    public void Half_share_renders_with_the_gain() =>
        // Not the native render of the reduced exposure alone: the linear half is applied too.
        Assert.True(Mean(Develop(-2, 0.5)) < Mean(Native(-1, linear: false)) - 1);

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
        AssertGained(N.Stage3, plan.Negative.Stage3, Math.Pow(2, -0.5), Snapshot(N.Stage3));
        Assert.Same(N.Stage3, DevelopRenderer.Plan(N, DevelopSettings.Empty, options with { Exposure = 1 }).Negative.Stage3);
        // The --linear-negative-exposure switch keeps the whole exposure in dngSharp's linear mode.
        var forced = DevelopRenderer.Plan(N, DevelopSettings.Empty, options with { LinearNegativeExposure = true });
        Assert.Equal((-2.0, true), (forced.Settings.Exposure, forced.Settings.LinearNegativeExposure));
        Assert.Same(N.Stage3, forced.Negative.Stage3);
    }

    // dngSharp's render recovers highlights only in the SDR native order without overrange, which an HDR profile
    // (overrange) is not: neither share 0 nor share 1 rebuilds there, so the split, whose gain path rebuilds first,
    // is not used and the whole exposure renders in the linear mode, as share 1 does.
    [GoldenFact]
    public void An_hdr_profile_keeps_the_whole_exposure_linear()
    {
        var hdr = N.Profile!.CopyForEdit();
        hdr.DynamicRange = DngSharp.Dng.Sdk.Imaging.Profile.ProfileDynamicRange.HighDynamicRange;
        var negative = Tone.ProfileToneCurveTests.Relabel(N, hdr, outputReferred: false);
        Assert.True(DngRenderer.IsHdrOutput(negative, new RenderSettings()));

        var plan = PlanOf(negative, Options(-2, 0.65));
        Assert.Equal((-2.0, true, true), (plan.Settings.Exposure, plan.Settings.LinearNegativeExposure, plan.Settings.RecoverHighlights));
        Assert.Same(negative.Stage3, plan.Negative.Stage3);

        // So the render is share 1's exactly.
        Assert.Equal(Develop(-2, 1, negative).Pixels, Develop(-2, 0.65, negative).Pixels);
    }

    [GoldenFact]
    public void The_gain_goes_onto_the_white_balanced_copy_and_leaves_the_input_alone()
    {
        float[] before = Snapshot(N.Stage3);
        var balanced = PlanOf(N, Options(-2, 1, ("WhiteBalance", "Daylight"))).Negative.Stage3;
        var plan = PlanOf(N, Options(-2, 0.5, ("WhiteBalance", "Daylight")));
        Assert.NotSame(N.Stage3, balanced);
        Assert.NotSame(N.Stage3, plan.Negative.Stage3);
        Assert.Equal(before, Snapshot(N.Stage3));

        // Away from the clip, the plan's Stage 3 is the white-balanced one times 2^(0.5 * -2).
        AssertGained(balanced, plan.Negative.Stage3, 0.5, before);
    }

    // Away from the clip (every plane of the unbalanced pixel below 0.8), scaled is gain times source plus one small
    // positive offset per plane: the black-point compensation.
    private static void AssertGained(SimpleImage source, SimpleImage scaled, double gain, float[] unbalanced)
    {
        var a = Snapshot(source);
        var b = Snapshot(scaled);
        var offsets = new List<double>[3];
        for (int plane = 0; plane < 3; plane++) offsets[plane] = [];
        var bounds = source.Bounds;
        for (int row = (int)bounds.T; row < (int)bounds.B; row += 5)
        for (int col = (int)bounds.L; col < (int)bounds.R; col += 5)
        {
            int[] at = [At(source, row, col, 0), At(source, row, col, 1), At(source, row, col, 2)];
            if (at.Any(i => unbalanced[i] >= 0.8f)) continue;
            for (int plane = 0; plane < 3; plane++) offsets[plane].Add(b[at[plane]] - gain * a[at[plane]]);
        }

        Assert.True(offsets[0].Count > 10, $"{offsets[0].Count} pixels checked");
        foreach (var plane in offsets)
        {
            Assert.True(plane.Max() - plane.Min() < 1e-5, $"offset varies: {plane.Min()} to {plane.Max()}");
            Assert.InRange(plane[0], 0, 0.01);
        }
    }

    private const int PatchTop = 20, PatchLeft = 20, PatchSize = 40;

    // 21_orientation_1 (orientation 1, so Stage 3 and the output line up) with a patch at value in every channel.
    private static PreparedNegative WithPatch(float value)
    {
        var source = N.Stage3;
        var patched = new SimpleImage(source.Bounds, source.Planes, source.PixelType);
        source.Buffer.AsByteSpan().CopyTo(patched.Buffer.AsByteSpan());
        var values = patched.Buffer.AsTypedSpan<float>();
        int top = (int)source.Bounds.T + PatchTop, left = (int)source.Bounds.L + PatchLeft;
        for (int row = top; row < top + PatchSize; row++)
        for (int col = left; col < left + PatchSize; col++)
        for (uint plane = 0; plane < 3; plane++)
        {
            values[At(patched, row, col, plane)] = value;
        }

        return N.WithStage3(patched);
    }

    // The mean of each channel over the patch, less a 4 pixel margin.
    private static (double R, double G, double B) PatchMean(DecodedImage image)
    {
        double r = 0, g = 0, b = 0;
        int count = 0;
        for (int row = PatchTop + 4; row < PatchTop + PatchSize - 4; row++)
        for (int col = PatchLeft + 4; col < PatchLeft + PatchSize - 4; col++)
        {
            int at = (row * image.Width + col) * 3;
            r += image.Pixels[at]; g += image.Pixels[at + 1]; b += image.Pixels[at + 2];
            count++;
        }

        return (r / count, g / count, b / count);
    }

    // An integer raw clips at 1: a patch blown in every channel is native's neutral white. Near share 0 the gain is
    // close to 1, so the render's own rebuild runs again on the rebuilt values; it must stay neutral there too.
    [GoldenTheory]
    [InlineData(0.5)]
    [InlineData(0.02)]
    public void A_blown_patch_stays_neutral_below_share_one(double share)
    {
        var (red, green, blue) = PatchMean(Develop(-2, share, WithPatch(1f)));
        Assert.True(Math.Abs(red - green) <= 3 && Math.Abs(blue - green) <= 3, $"blown patch renders {red}, {green}, {blue}");
    }

    // Float data above 1 (an HDR merge's) is rebuilt at both ends too, so share 0.75 lies between them on the patch.
    [GoldenFact]
    public void A_patch_above_white_at_three_quarters_lies_between()
    {
        var negative = WithPatch(4f);
        double Luma(double share)
        {
            var (r, g, b) = PatchMean(Develop(-2, share, negative));
            return 0.2126 * r + 0.7152 * g + 0.0722 * b;
        }

        double linear = Luma(1), native = Luma(0), threeQuarters = Luma(0.75);
        Assert.True(linear <= threeQuarters && threeQuarters <= native, $"share 1 {linear}, 0.75 {threeQuarters}, 0 {native}");
    }

    // An HDR edit (HDREditMode 1) at -2, on golden samples clipped at 1 and on a reference HDR merge, which is
    // clipped at 1 too: share 0.75 lies between share 1 and share 0. Without the highlight rebuild before the
    // gain, the merges rendered darker than share 1 (IMG_0908-HDR: LumaShift -2.5 at share 1, -7.8 at 0.75); without
    // the black-point offset, the golden samples did (21_orientation_1: 97.3 at share 1, 96.6 at 0.75, 117.4 at 0).
    [GoldenTheory]
    [InlineData("21_orientation_1")]
    [InlineData("03_jxl_bayer_raw_integer")]
    public void An_hdr_edit_at_three_quarters_lies_between(string sample)
    {
        using var file = File.OpenRead(GoldenData.SamplePath(sample));
        AssertBetween(DngDevelop.Prepare(file), DevelopSettings.Empty, LookDirectories: []);
    }

    [ReferenceSetFact]
    public void A_reference_merge_at_three_quarters_lies_between()
    {
        string path = ReferenceSet.Path("IMG_0962-HDR.dng");
        using var file = File.OpenRead(path);
        var negative = DngDevelop.Prepare(file);
        AssertBetween(negative, XmpSidecar.ReadSettings(path, negative.Xmp, _ => { }), LookDirectories: null, exposure: null);
    }

    private static void AssertBetween(PreparedNegative negative, DevelopSettings settings, IReadOnlyList<string>? LookDirectories, double? exposure = -2)
    {
        DecodedImage Render(double share)
        {
            var overrides = new Dictionary<string, string> { ["HDREditMode"] = "1" };
            if (exposure is { } e) overrides["Exposure2012"] = e.ToString(System.Globalization.CultureInfo.InvariantCulture);
            var options = new DngDecodeOptions(ApplyXmpDevelop: true, Overrides: overrides, LookDirectories: LookDirectories,
                Tuning: DevelopTuning.Defaults.With(Share, share));
            return DngDevelop.Render(negative, settings, options, backend: null, _ => { });
        }

        var linear = Render(1);
        var native = Render(0);
        var threeQuarters = Render(0.75);

        // Within half a code of the range the two ends span: on a dark sample the ends can be that close, in either order.
        static void Between(string what, double one, double zero, double middle) =>
            Assert.True(Math.Min(one, zero) - 0.5 <= middle && middle <= Math.Max(one, zero) + 0.5,
                $"{what}: share 1 {one}, 0.75 {middle}, 0 {zero}");

        Between("whole image", Mean(linear), Mean(native), Mean(threeQuarters));

        // The brightest tenth of the pixels at share 1, so that a darkening of the highlights alone shows too.
        var luma = Luma(linear);
        double threshold = luma.Order().ElementAt((int)(luma.Length * 0.9));
        bool[] bright = [.. luma.Select(v => v >= threshold)];
        double RegionMean(DecodedImage image)
        {
            var values = Luma(image);
            return values.Where((_, i) => bright[i]).Average();
        }

        Between("brightest tenth", RegionMean(linear), RegionMean(native), RegionMean(threeQuarters));
    }

    private static double[] Luma(DecodedImage image)
    {
        var luma = new double[image.Width * image.Height];
        for (int i = 0; i < luma.Length; i++)
        {
            luma[i] = 0.2126 * image.Pixels[3 * i] + 0.7152 * image.Pixels[3 * i + 1] + 0.0722 * image.Pixels[3 * i + 2];
        }

        return luma;
    }
}
