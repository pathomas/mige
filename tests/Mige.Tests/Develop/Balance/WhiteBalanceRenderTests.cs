using System.Globalization;
using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Math;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Balance;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Develop.Balance;

/// <summary>
/// A white balance is the render's white (<see cref="RenderSettings.WhiteXy"/>): the picture is that of a file whose
/// own white is the target. On a synthetic dual-illuminant file, so without the golden samples.
/// </summary>
public sealed class WhiteBalanceRenderTests
{
    private const int Width = 48, Height = 16;

    // Far from the file's white, which is near daylight, so that the blend of the two illuminants counts.
    private const double Kelvin = 3000, Tint = 10;

    private static HueSatMap Map(float hueShift)
    {
        var data = new float[6 * 2 * 3];
        for (int i = 0; i < data.Length; i += 3) (data[i], data[i + 1], data[i + 2]) = (hueShift, 1, 1);
        return new HueSatMap(6, 2, 1, data);
    }

    // The matrices and the HueSatMap differ per illuminant, so all of them move with the white.
    private static DngCameraProfile Dual(bool forward = false)
    {
        var profile = new DngCameraProfile { Name = "dual" };
        profile.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 2856,
            WhitePoint = XyCoord.StdA,
            ColorMatrix = DngMatrix.Matrix3x3(0.95, -0.25, -0.05, -0.35, 1.2, 0.15, 0.0, 0.1, 0.6),
            ForwardMatrix = forward ? DngMatrix.Matrix3x3(0.7, 0.15, 0.11, 0.3, 0.75, -0.05, 0.02, -0.1, 0.9) : null,
            HueSatMap = Map(30),
        });
        profile.Illuminants.Add(new CalibrationIlluminant
        {
            Kelvin = 6504,
            WhitePoint = XyCoord.D65,
            ColorMatrix = DngMatrix.Matrix3x3(0.8, -0.15, -0.1, -0.45, 1.3, 0.1, -0.05, 0.15, 0.7),
            ForwardMatrix = forward ? DngMatrix.Matrix3x3(0.6, 0.25, 0.11, 0.25, 0.8, -0.05, 0.01, -0.05, 0.86) : null,
            HueSatMap = Map(0),
        });
        return profile;
    }

    // Colours from black to beyond the clip, so that the highlight rebuild and the black point count too.
    private static SimpleImage Colours()
    {
        var image = new SimpleImage(new DngRect(0, 0, Height, Width), 3, PixelType.Float32);
        var samples = image.Buffer.AsTypedSpan<float>();
        for (int plane = 0; plane < 3; plane++)
        for (int row = 0; row < Height; row++)
        for (int col = 0; col < Width; col++)
        {
            double wave = 0.6 + 0.4 * Math.Cos(2 * Math.PI * (col / (double)Width - plane / 3.0));
            samples[(int)(image.Buffer.OffsetBytes(row, col, (uint)plane) / sizeof(float))] = (float)(1.3 * row / (Height - 1) * wave);
        }

        return image;
    }

    private static PreparedNegative Negative(XyCoord? white = null, DngCameraProfile? profile = null, SimpleImage? stage3 = null)
    {
        var shared = new DngShared();
        if (white is { } xy) shared.SetAsShotWhiteXy(xy);
        else shared.SetAsShotNeutral(DngVector.Of(0.55, 1.0, 0.68));
        stage3 ??= Colours();
        return new() { Stage3 = stage3, Shared = shared, Profile = profile ?? Dual(), UncroppedBounds = stage3.Bounds, Orientation = 1 };
    }

    private static string Text(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static DngDecodeOptions Options(double? kelvin, double tint = Tint, double exposure = 0)
    {
        var overrides = new Dictionary<string, string> { ["Exposure2012"] = Text(exposure) };
        if (kelvin is { } k) (overrides["Temperature"], overrides["Tint"]) = (Text(k), Text(tint));
        return new(Overrides: overrides, LookDirectories: []);
    }

    private static DevelopPlan Plan(PreparedNegative n, DngDecodeOptions options)
    {
        var plan = DngDevelop.Plan(n, DevelopSettings.Empty, options);
        Assert.Empty(plan.Notes);
        Assert.Empty(plan.Unapplied);
        return plan;
    }

    private static DecodedImage Render(PreparedNegative n, DngDecodeOptions options, int bitDepth = 16) =>
        DngDevelop.Render(n, DevelopSettings.Empty, options, null, note => Assert.Fail(note), bitDepth);

    [Fact]
    public void The_plan_has_the_white_and_the_same_negative()
    {
        var n = Negative();

        var plan = Plan(n, Options(Kelvin));

        Assert.Equal(new DngTemperature(Kelvin, Tint).GetXy(), plan.Settings.WhiteXy);
        Assert.Same(n, plan.Negative);
        Assert.Null(Plan(n, Options(null)).Settings.WhiteXy);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-2)] // the split exposure, which scales a copy
    public void The_source_negative_is_not_changed(double exposure)
    {
        var n = Negative();
        byte[] before = n.Stage3.Buffer.AsByteSpan().ToArray();

        var plan = Plan(n, Options(Kelvin, exposure: exposure));

        Assert.NotNull(plan.Settings.WhiteXy);
        Assert.Equal(exposure == 0, ReferenceEquals(n, plan.Negative));
        Assert.Equal(before, n.Stage3.Buffer.AsByteSpan().ToArray());
    }

    [Theory]
    [InlineData(0, 8)]
    [InlineData(0, 16)]
    [InlineData(1, 16)]
    [InlineData(-2, 8)] // the split exposure: its highlight rebuild and black offset follow the white too
    [InlineData(-2, 16)]
    public void The_picture_is_that_of_a_file_with_the_target_white(double exposure, int bitDepth)
    {
        foreach (bool forward in new[] { false, true })
        {
            var profile = Dual(forward);
            var file = Negative(new DngTemperature(Kelvin, Tint).GetXy(), profile);

            var actual = Render(Negative(profile: profile), Options(Kelvin, exposure: exposure), bitDepth);

            Assert.Equal(0, ImageDiff.Compare(Render(file, Options(null, exposure: exposure), bitDepth), actual).Max);
            Assert.NotEqual(0, ImageDiff.Compare(Render(Negative(profile: profile), Options(null, exposure: exposure), bitDepth), actual).Max);
        }
    }

    [Fact]
    public void The_as_shot_white_as_target_is_as_shot()
    {
        var n = Negative();
        var asShot = Render(n, Options(null));

        // The white itself gives the same bytes; through a temperature and tint it is rounded.
        var white = Stage3Renderer.ResolveWhiteXy(n.Profile, n.Shared);
        Assert.NotNull(white);
        Assert.Equal(asShot.Pixels16, DngRenderer.RenderRgb16(n, Plan(n, Options(Kelvin)).Settings with { WhiteXy = white }));

        var t = WhiteBalanceResolver.AsShotTemperature(n.Profile!, n.Shared);
        Assert.InRange(ImageDiff.Compare(asShot, Render(n, Options(t.Kelvin, t.Tint))).Max, 0, 16);
    }

    [Theory]
    [InlineData(Kelvin, Tint)]
    [InlineData(9000, -30)]
    public void A_neutral_of_the_target_white_comes_out_neutral(double kelvin, double tint)
    {
        var n = Negative();
        var camera = Stage3Renderer.ResolveCameraWhite(n.Profile, n.Shared, new DngTemperature(kelvin, tint).GetXy());
        var patch = new SimpleImage(new DngRect(0, 0, 4, 4), 3, PixelType.Float32);
        var samples = patch.Buffer.AsTypedSpan<float>();
        for (int i = 0; i < samples.Length; i++) samples[i] = (float)(0.15 * camera[i / 16]); // one plane after the other

        var grey = Render(Negative(stage3: patch), Options(kelvin, tint), 8).Pixels;
        var cast = Render(Negative(stage3: patch), Options(null), 8).Pixels;

        Assert.InRange(grey.Max() - grey.Min(), 0, 1);
        Assert.InRange(grey[0], 50, 200);
        Assert.True(cast.Max() - cast.Min() > 20, "premise: the patch is not neutral as shot");
    }

    public static TheoryData<double, double> RangeEnds
    {
        get
        {
            var data = new TheoryData<double, double>();
            foreach (double kelvin in new double[] { 2000, 5500, 25000, 50000 })
            foreach (double tint in new double[] { -150, 0, 150 })
                data.Add(kelvin, tint);
            return data;
        }
    }

    // dngSharp ignores an invalid white without a word, which would be a setting silently not applied.
    [Theory]
    [MemberData(nameof(RangeEnds))]
    public void Range_ends_reach_the_render(double kelvin, double tint)
    {
        foreach (bool forward in new[] { false, true })
        {
            var n = Negative(profile: Dual(forward));

            var plan = Plan(n, Options(kelvin, tint));

            Assert.True(plan.Settings.WhiteXy is { IsValid: true }, $"white {plan.Settings.WhiteXy}");
            var linear = DngRenderer.RenderLinear(plan.Negative, plan.Settings).Buffer.AsTypedSpan<float>().ToArray();
            Assert.All(linear, value => Assert.True(float.IsFinite(value)));
            Assert.True(linear.Max() > 0.1);
            Assert.NotEqual(DngRenderer.RenderLinear(n, Plan(n, Options(null)).Settings).Buffer.AsTypedSpan<float>().ToArray(), linear);
        }
    }

    [Fact]
    public void Every_preset_value_the_tuning_allows_is_a_valid_white()
    {
        foreach (string preset in WhiteBalanceResolver.Presets)
        {
            var kelvin = DevelopTuning.Known.Single(p => p.Name == $"WhiteBalance.{preset}Kelvin");
            var tint = DevelopTuning.Known.Single(p => p.Name == $"WhiteBalance.{preset}Tint");
            foreach (double k in new[] { kelvin.Min, kelvin.Default, kelvin.Max })
            foreach (double t in new[] { tint.Min, tint.Default, tint.Max })
            {
                var options = new DngDecodeOptions(LookDirectories: [], Overrides: new Dictionary<string, string> { ["WhiteBalance"] = preset },
                    Tuning: DevelopTuning.Defaults.With(kelvin.Name, k).With(tint.Name, t));
                var white = Plan(Negative(), options).Settings.WhiteXy;
                Assert.True(white is { IsValid: true }, $"{preset} {k} K, tint {t}: {white}");
                Assert.Equal(new DngTemperature(k, t).GetXy(), white);
            }
        }
    }

    [Fact]
    public void The_as_shot_temperature_needs_a_colour_matrix() =>
        Assert.Throws<ArgumentException>(() => WhiteBalanceResolver.AsShotTemperature(new DngCameraProfile(), new DngShared()));
}
