using DngSharp.Dng.Sdk.Color;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Metadata;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop.Balance;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Develop.Balance;

public sealed class WhiteBalanceGainsTests(ITestOutputHelper output)
{
    private const string Sample = "21_orientation_6";

    private static readonly Lazy<PreparedNegative> s_negative = new(() =>
    {
        using var stream = File.OpenRead(GoldenData.SamplePath(Sample));
        return DngDevelop.Prepare(stream);
    });

    private static DngCameraProfile P
    {
        get
        {
            var n = s_negative.Value;
            Assert.NotNull(Stage3Renderer.ResolveWhiteXy(n.Profile, n.Shared));
            return n.Profile!;
        }
    }

    private static DngShared S => s_negative.Value.Shared;

    [GoldenFact]
    public void As_shot_temperature_gives_unit_gains()
    {
        var t = WhiteBalanceGains.AsShot(P, S);
        var (r, b) = WhiteBalanceGains.For(P, S, t);
        output.WriteLine($"as shot {t.Kelvin:F1} K tint {t.Tint:F3}: |r-1| = {Math.Abs(r - 1):E3}, |b-1| = {Math.Abs(b - 1):E3}");
        Assert.InRange(r, 1 - 1e-3, 1 + 1e-3);
        Assert.InRange(b, 1 - 1e-3, 1 + 1e-3);
    }

    [GoldenFact]
    public void Higher_kelvin_raises_red_and_lowers_blue()
    {
        var lo = WhiteBalanceGains.For(P, S, new(4000, 0));
        var hi = WhiteBalanceGains.For(P, S, new(8000, 0));
        Assert.True(hi.Red > lo.Red);
        Assert.True(hi.Blue < lo.Blue);
    }

    [GoldenFact]
    public void Positive_tint_raises_red_and_blue_against_green()
    {
        var z = WhiteBalanceGains.For(P, S, new(5500, 0));
        var m = WhiteBalanceGains.For(P, S, new(5500, 60));
        Assert.True(m.Red > z.Red && m.Blue > z.Blue);
    }

    [GoldenTheory]
    [InlineData(2000, -150)]
    [InlineData(2000, 150)]
    [InlineData(50000, -150)]
    [InlineData(50000, 150)]
    public void Range_ends_give_finite_positive_gains(double k, double tint)
    {
        var (r, b) = WhiteBalanceGains.For(P, S, new(k, tint));
        output.WriteLine($"{k} K tint {tint}: red {r}, blue {b}");
        Assert.True(double.IsFinite(r) && r > 0 && double.IsFinite(b) && b > 0);
    }

    [GoldenFact]
    public void Degenerate_target_white_has_a_bounded_blue_gain()
    {
        var (r, b) = WhiteBalanceGains.For(P, S, new(2000, 150));
        output.WriteLine($"2000 K tint 150: red {r}, blue {b}");
        Assert.True(double.IsFinite(b) && b > 0);
        Assert.True(b <= 1000, $"blue gain {b}");
    }

    // A fresh profile with no illuminants: CopyForEdit is a shallow copy, so removing the matrices from a
    // copy would remove them from the sample's profile too.
    private static DngCameraProfile ProfileWithoutMatrices() => new();

    [GoldenFact]
    public void No_colour_matrix_throws()
    {
        Assert.Throws<ArgumentException>(() => WhiteBalanceGains.For(ProfileWithoutMatrices(), S, new(5500, 0)));
        Assert.Throws<ArgumentException>(() => WhiteBalanceGains.AsShot(ProfileWithoutMatrices(), S));
    }
}
