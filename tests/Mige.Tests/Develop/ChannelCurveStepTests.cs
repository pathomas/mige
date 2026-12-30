using System.Text;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Tone;
using Mige.Core;
using Mige.Tests.Develop.Tone;
using Mige.Tests.Support;

namespace Mige.Tests.Develop;

public sealed class ChannelCurveStepTests
{
    private const string Red = "ToneCurvePV2012Red";
    private const string Green = "ToneCurvePV2012Green";
    private const string Blue = "ToneCurvePV2012Blue";
    private static readonly string[] Lifted = ["0, 0", "64, 100", "192, 210", "255, 255"];
    private static readonly string[] Inverted = ["0, 255", "255, 0"];
    private static readonly string[] Straight = ["0, 0", "255, 255"];
    private static readonly DngDecodeOptions Develop = new(ApplyXmpDevelop: true, LookDirectories: []);

    internal static DevelopSettings Xmp(string attributes, params (string Name, string[] Points)[] curves)
    {
        string elements = string.Concat(curves.Select(c =>
            $"<crs:{c.Name}><rdf:Seq>{string.Concat(c.Points.Select(p => $"<rdf:li>{p}</rdf:li>"))}</rdf:Seq></crs:{c.Name}>"));
        return DevelopSettings.Parse(Encoding.UTF8.GetBytes($"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {attributes}>
            {elements}
            </rdf:Description></rdf:RDF></x:xmpmeta>
            """));
    }

    private static ChannelCurveStep Step(params (string Name, string[] Points)[] curves) =>
        ChannelCurveStep.TryCreate(Xmp("", curves), note => Assert.Fail(note))!;

    // 16x16 with a different ramp in each channel.
    private static DecodedImage Image()
    {
        var pixels = new byte[16 * 16 * 3];
        for (int n = 0; n < 256; n++)
        {
            pixels[3 * n] = (byte)n;
            pixels[3 * n + 1] = (byte)(255 - n);
            pixels[3 * n + 2] = (byte)(n * 7);
        }

        return new DecodedImage(16, 16, pixels);
    }

    private static byte[] Channel(DecodedImage image, int channel) =>
        image.Pixels.Where((_, i) => i % 3 == channel).ToArray();

    [Fact]
    public void Red_curve_changes_only_red()
    {
        var image = Image();

        var result = Step((Red, Lifted)).Apply(image, note => Assert.Fail(note));

        Assert.Equal((16, 16), (result.Width, result.Height));
        Assert.NotEqual(Channel(image, 0), Channel(result, 0));
        Assert.Equal(Channel(image, 1), Channel(result, 1));
        Assert.Equal(Channel(image, 2), Channel(result, 2));
    }

    [Theory]
    [InlineData(Red, 0)]
    [InlineData(Green, 1)]
    [InlineData(Blue, 2)]
    public void Lut_matches_the_spline_exactly(string name, int channel)
    {
        var curve = ToneCurvePanel.Point(Xmp("", (name, Lifted)), name, out _)!;
        var ramp = new byte[256 * 3];
        for (int i = 0; i < ramp.Length; i++) ramp[i] = (byte)(i / 3);

        var result = Step((name, Lifted)).Apply(new DecodedImage(256, 1, ramp), note => Assert.Fail(note));

        var expected = Enumerable.Range(0, 256)
            .Select(i => (byte)Math.Round(255 * curve(i / 255.0), MidpointRounding.AwayFromZero));
        Assert.Equal(expected, Channel(result, channel));
    }

    [Fact]
    public void Inverted_blue_curve_inverts_blue()
    {
        var image = Image();

        var result = Step((Blue, Inverted)).Apply(image, note => Assert.Fail(note));

        Assert.Equal(Channel(image, 2).Select(v => (byte)(255 - v)), Channel(result, 2));
        Assert.Equal(Channel(image, 0), Channel(result, 0));
        Assert.Equal(Channel(image, 1), Channel(result, 1));
    }

    [Fact]
    public void Input_is_not_mutated()
    {
        var image = Image();

        var result = Step((Red, Inverted), (Green, Inverted), (Blue, Inverted)).Apply(image, note => Assert.Fail(note));

        Assert.NotSame(image.Pixels, result.Pixels);
        Assert.Equal(Image().Pixels, image.Pixels);
    }

    [Fact]
    public void Identity_luts_return_the_input()
    {
        var image = Image();

        // Not the identity curve, but it rounds to the identity table.
        var step = Step((Red, ["0, 0", "128, 128.1", "255, 255"]));

        Assert.Same(image, step.Apply(image, note => Assert.Fail(note)));
    }

    [Fact]
    public void No_active_channel_curve_gives_no_step()
    {
        Assert.Null(ChannelCurveStep.TryCreate(DevelopSettings.Empty, note => Assert.Fail(note)));
        Assert.Null(ChannelCurveStep.TryCreate(
            Xmp("", (Red, Straight), (Green, Straight), (Blue, Straight), ("ToneCurvePV2012", Lifted)),
            note => Assert.Fail(note)));
    }

    [Fact]
    public void Invalid_channel_curve_is_passed_on_and_left_as_the_identity()
    {
        var problems = new List<string>();
        var image = Image();

        var step = ChannelCurveStep.TryCreate(Xmp("", (Red, Inverted), (Green, ["128, 128"])), problems.Add)!;
        var result = step.Apply(image, note => Assert.Fail(note));

        Assert.Equal("tone curve ToneCurvePV2012Green ignored: invalid points", Assert.Single(problems));
        Assert.Equal([Red], step.CurveNames);
        Assert.Equal(Channel(image, 1), Channel(result, 1));
    }

    private static PreparedNegative Prepare()
    {
        using var stream = File.OpenRead(GoldenData.SamplePath("21_orientation_1"));
        return DngDevelop.Prepare(stream);
    }

    [GoldenFact]
    public void Step_runs_after_crop()
    {
        var plan = DevelopRenderer.Plan(Prepare(), Xmp("""
            crs:HasCrop="True" crs:CropTop="0.1" crs:CropLeft="0.1" crs:CropBottom="0.9" crs:CropRight="0.9"
            """, (Red, Lifted), (Green, Lifted), (Blue, Lifted)), Develop);

        Assert.Equal([typeof(CropStep), typeof(ChannelCurveStep)], plan.PostSteps.Select(s => s.GetType()));
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }

    [GoldenFact]
    public void Invalid_channel_curve_is_reported_with_its_note()
    {
        var plan = DevelopRenderer.Plan(Prepare(), Xmp("", (Red, Lifted), (Blue, ["128, 128"])), Develop);

        Assert.IsType<ChannelCurveStep>(Assert.Single(plan.PostSteps));
        Assert.Equal([Blue], plan.Unapplied);
        Assert.Equal("tone curve ToneCurvePV2012Blue ignored: invalid points", Assert.Single(plan.Notes));
    }

    [GoldenFact]
    public void A_scalar_set_curve_is_reported_with_its_note()
    {
        var overrides = new Dictionary<string, string> { [Green] = "abc" };

        var plan = DevelopRenderer.Plan(Prepare(), DevelopSettings.Empty.With(overrides), new(Overrides: overrides));

        Assert.Empty(plan.PostSteps);
        Assert.Equal([Green], plan.Unapplied);
        Assert.Equal("tone curve ToneCurvePV2012Green ignored: invalid points", Assert.Single(plan.Notes));
    }

    [GoldenFact]
    public void Channel_curves_apply_on_hdr_output()
    {
        var golden = Prepare();
        var hdr = golden.Profile!.CopyForEdit();
        hdr.DynamicRange = ProfileDynamicRange.HighDynamicRange;
        var n = ProfileToneCurveTests.Relabel(golden, hdr, outputReferred: false);

        var plan = DevelopRenderer.Plan(n, Xmp("", (Red, Lifted)), Develop);

        Assert.IsType<ChannelCurveStep>(Assert.Single(plan.PostSteps));
        Assert.Empty(plan.Unapplied);
        Assert.Empty(plan.Notes);
    }
}
