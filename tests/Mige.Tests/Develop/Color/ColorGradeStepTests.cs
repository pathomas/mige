using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Core;
using Mige.Tests.Develop.Post;

namespace Mige.Tests.Develop.Color;

public sealed class ColorGradeStepTests
{
    // A 256 pixel ramp: the pixel at x is grey x.
    private static readonly DecodedImage Ramp = TestImages.Ramp(256);

    private static ColorGradeStep? Create(string attributes, List<string>? notes = null) =>
        ColorGradeStep.TryCreate(TestImages.Settings(attributes), DevelopTuning.Defaults, notes ?? []);

    private static DecodedImage Grade(string attributes)
    {
        var step = Create(attributes);
        Assert.NotNull(step);
        return step.Apply(Ramp, _ => { });
    }

    private static (int R, int G, int B) At(DecodedImage image, int x) =>
        (image.Pixels[3 * x], image.Pixels[3 * x + 1], image.Pixels[3 * x + 2]);

    // The largest change of a channel of grey x.
    private static int Change(DecodedImage image, int x)
    {
        var (r, g, b) = At(image, x);
        return Math.Max(Math.Abs(r - x), Math.Max(Math.Abs(g - x), Math.Abs(b - x)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("""crs:SplitToningShadowHue="240" crs:SplitToningHighlightHue="40" """)]
    [InlineData("""crs:ColorGradeMidtoneHue="120" crs:ColorGradeGlobalHue="30" crs:ColorGradeShadowHue="200" """)]
    [InlineData("""crs:ColorGradeBlending="80" crs:SplitToningBalance="+50" crs:ColorGradeGlobalSat="0" crs:ColorGradeGlobalLum="0" """)]
    public void Hue_without_saturation_is_inactive(string attributes)
    {
        var notes = new List<string>();

        Assert.Null(Create(attributes, notes));
        Assert.Empty(notes);
    }

    [Fact]
    public void Shadow_tint_tints_darks_and_leaves_white()
    {
        var graded = Grade("""crs:SplitToningShadowHue="240" crs:SplitToningShadowSaturation="100" """);

        var (r, _, b) = At(graded, 38);
        Assert.True(b > r, $"R {r}, B {b}");
        Assert.Equal((255, 255, 255), At(graded, 255));
        Assert.Equal((200, 200, 200), At(graded, 200));
    }

    [Fact]
    public void Highlight_tint_leaves_black()
    {
        var graded = Grade("""crs:SplitToningHighlightHue="40" crs:SplitToningHighlightSaturation="100" """);

        Assert.Equal((0, 0, 0), At(graded, 0));
        var (r, _, b) = At(graded, 217);
        Assert.True(r > b, $"R {r}, B {b}");
    }

    [Fact]
    public void Midtone_lum_raises_mid_greys_most()
    {
        var graded = Grade("""crs:ColorGradeMidtoneLum="+100" """);

        Assert.True(Change(graded, 128) > Change(graded, 20));
        Assert.True(Change(graded, 128) > Change(graded, 235));
        Assert.True(At(graded, 128).R > 128);
    }

    [Fact]
    public void Positive_balance_widens_highlights()
    {
        const string tint = """crs:SplitToningHighlightHue="240" crs:SplitToningHighlightSaturation="100" """;

        int neutral = Change(Grade(tint), 102), wide = Change(Grade(tint + """ crs:SplitToningBalance="+100" """), 102);

        Assert.True(wide > neutral, $"{neutral} -> {wide}");
    }

    [Fact]
    public void Low_blending_narrows_the_midtones()
    {
        const string lift = """crs:ColorGradeMidtoneLum="+100" """;

        int narrow = Change(Grade(lift + """ crs:ColorGradeBlending="0" """), 51);
        int wide = Change(Grade(lift + """ crs:ColorGradeBlending="100" """), 51);

        Assert.True(narrow < wide, $"{narrow} vs {wide}");
    }

    [Fact]
    public void Global_lum_moves_everything_but_clamps()
    {
        var graded = Grade("""crs:ColorGradeGlobalLum="+100" """);

        // 0.15 of the range, everywhere.
        for (int x = 0; x < 256; x++)
        {
            Assert.InRange(At(graded, x).G, Math.Min(255, x + 38), Math.Min(255, x + 39));
        }
    }

    // The unit chroma of blue is (-0.0773, -0.0773, 0.9940), and 0.15 of the range is 38.25 codes.
    [Theory]
    [InlineData(100, 125, 166)]
    [InlineData(50, 127, 147)]
    public void Tint_amplitude_is_the_strength_times_the_saturation_along_the_chroma(int saturation, int rg, int b)
    {
        var graded = Grade($"""crs:ColorGradeGlobalHue="240" crs:ColorGradeGlobalSat="{saturation}" """);

        Assert.Equal((rg, rg, b), At(graded, 128));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(60)]
    [InlineData(120)]
    [InlineData(180)]
    [InlineData(240)]
    [InlineData(300)]
    public void Tint_does_not_change_luma(int hue)
    {
        var (r, g, b) = At(Grade($"""crs:ColorGradeGlobalHue="{hue}" crs:ColorGradeGlobalSat="100" """), 128);

        // Each channel is rounded on its own.
        Assert.InRange(0.2126 * r + 0.7152 * g + 0.0722 * b, 127.5, 128.5);
        Assert.NotEqual((128, 128, 128), (r, g, b));
    }

    [Fact]
    public void Midtone_hue_tints_mid_greys_and_leaves_black_and_white()
    {
        var graded = Grade("""crs:ColorGradeMidtoneHue="120" crs:ColorGradeMidtoneSat="100" """);

        var (r, g, b) = At(graded, 128);
        Assert.True(g > r && g > b, $"R {r}, G {g}, B {b}");
        Assert.Equal((0, 0, 0), At(graded, 0));
        Assert.Equal((255, 255, 255), At(graded, 255));
    }

    [Fact]
    public void Global_hue_tints_every_zone()
    {
        var graded = Grade("""crs:ColorGradeGlobalHue="0" crs:ColorGradeGlobalSat="60" """);

        foreach (int x in new[] { 40, 128, 220 })
        {
            var (r, g, b) = At(graded, x);
            Assert.True(r > x && g < x && b < x, $"at {x}: R {r}, G {g}, B {b}");
        }
    }

    [Fact]
    public void Aliases_win_over_split_toning_names()
    {
        const string alias = """
            crs:ColorGradeShadowHue="240" crs:ColorGradeShadowSat="50" crs:ColorGradeHighlightHue="120"
            crs:ColorGradeHighlightSat="30" crs:ColorGradeBalance="+40"
            """;
        const string split = """
             crs:SplitToningShadowHue="0" crs:SplitToningShadowSaturation="100" crs:SplitToningHighlightHue="40"
            crs:SplitToningHighlightSaturation="90" crs:SplitToningBalance="-60"
            """;

        Assert.Equal(Grade(alias).Pixels, Grade(alias + " " + split).Pixels);
        Assert.NotEqual(Grade(alias).Pixels, Grade(split).Pixels);
    }

    [Fact]
    public void Values_outside_the_range_are_clamped_with_a_note()
    {
        var notes = new List<string>();

        Assert.NotNull(Create("""crs:ColorGradeGlobalSat="500" crs:ColorGradeGlobalHue="400" """, notes));

        Assert.Equal(["ColorGradeGlobalSat 500 clamped to 100", "ColorGradeGlobalHue 400 clamped to 360"], notes);
    }
}
