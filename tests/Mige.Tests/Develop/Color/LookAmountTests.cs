using System.Text;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Develop.Color;

public sealed class LookAmountTests(ITestOutputHelper output)
{
    private static readonly (double, double)[] Curve = [(0, 0), (0.25, 0.18), (0.75, 0.82), (1, 1)];

    private static readonly (float Hue, float Sat, float Val) Entry = (10, 1.4f, 0.8f);

    // A look whose 90 by 16 table holds the same entry everywhere.
    private static CreativeLook L((float Hue, float Sat, float Val)? entry, (double, double)[]? curve)
    {
        HueSatMap? table = null;
        if (entry is { } e)
        {
            var data = new float[90 * 16 * 3];
            for (int i = 0; i < data.Length; i += 3) (data[i], data[i + 1], data[i + 2]) = e;
            table = new HueSatMap(90, 16, 1, data);
        }

        return new CreativeLook("T", table, curve);
    }

    private static float[] Data(HueSatMap map)
    {
        var data = new float[map.EntryCount * 3];
        map.CopyTo(data);
        return data;
    }

    private static void AssertEntry(CreativeLook look, (float Hue, float Sat, float Val) expected)
    {
        var data = Data(look.Table!);
        Assert.Equal(90 * 16 * 3, data.Length);
        for (int i = 0; i < data.Length; i += 3)
        {
            Assert.Equal(expected.Hue, data[i], 5);
            Assert.Equal(expected.Sat, data[i + 1], 5);
            Assert.Equal(expected.Val, data[i + 2], 5);
        }
    }

    [Fact]
    public void Amount_one_is_the_same_look()
    {
        var l = L(Entry, Curve);
        Assert.Same(l, LookAmount.Apply(l, 1));
    }

    [Fact]
    public void Half_amount_halves_the_deltas() => AssertEntry(LookAmount.Apply(L(Entry, null), 0.5), (5, 1.2f, 0.9f));

    [Fact]
    public void Amount_two_extrapolates() => AssertEntry(LookAmount.Apply(L(Entry, null), 2), (20, 1.8f, 0.6f));

    [Fact]
    public void Scales_never_go_negative() => AssertEntry(LookAmount.Apply(L((0, 0.3f, 0.3f), null), 2), (0, 0f, 0f));

    [Fact]
    public void Curve_is_blended_clamped_and_monotone()
    {
        Assert.Equal(0.6, LookAmount.Apply(L(null, [(0, 0), (0.5, 0.7), (1, 1)]), 0.5).ToneCurve![1].Output, 9);
        var c = LookAmount.Apply(L(null, [(0, 0), (0.3, 0.5), (0.6, 0.55), (0.9, 1.0), (1, 1)]), 2).ToneCurve!;
        Assert.Equal([0, 0.7, 0.7, 1.0, 1.0], c.Select(p => Math.Round(p.Output, 9)));
        Assert.Equal([0, 0.3, 0.6, 0.9, 1], c.Select(p => p.Input));
    }

    [Fact]
    public void Encoding_and_dimensions_are_kept()
    {
        var data = new float[36 * 8 * 3 * 3];
        for (int i = 0; i < data.Length; i += 3) (data[i], data[i + 1], data[i + 2]) = (i / 3, 1.2f, 1);
        var table = new HueSatMap(36, 8, 3, data) { ValueEncoding = ProfileTableEncoding.Srgb };

        var result = LookAmount.Apply(new CreativeLook("T", table, null), 0.5).Table!;

        Assert.Equal((36, 8, 3), (result.HueDivisions, result.SatDivisions, result.ValDivisions));
        Assert.Equal(ProfileTableEncoding.Srgb, result.ValueEncoding);
        var scaled = Data(result);
        for (int i = 0; i < scaled.Length; i += 3)
        {
            Assert.Equal(i / 3 * 0.5f, scaled[i], 5); // the storage order is kept
            Assert.Equal(1.1f, scaled[i + 1], 5);
        }
    }

    [Fact]
    public void A_look_with_no_table_or_curve_is_returned_as_is()
    {
        var l = new CreativeLook("T", null, null, Amount: 0.5);
        Assert.Same(l, LookAmount.Apply(l, 0.5));
    }

    private static PreparedNegative Prepare(string sample)
    {
        using var stream = File.OpenRead(GoldenData.SamplePath(sample));
        return DngDevelop.Prepare(stream);
    }

    [GoldenFact]
    public void Amount_zero_renders_as_no_look()
    {
        var n = Prepare("21_orientation_6");
        byte[] plain = DngRenderer.RenderRgb8(n, new RenderSettings());
        byte[] full = DngRenderer.RenderRgb8(n, new RenderSettings { Look = L(Entry, Curve) });
        byte[] zero = DngRenderer.RenderRgb8(n, new RenderSettings { Look = LookAmount.Apply(L(Entry, Curve), 0) });

        Assert.NotEqual(plain, full); // premise: the look does something
        Assert.Equal(plain.Length, zero.Length);
        Assert.True(plain.Zip(zero).Max(p => Math.Abs(p.First - p.Second)) <= 1);
    }

    private static DevelopPlan PlanWithAmount(string amount)
    {
        var settings = DevelopSettings.Parse(Encoding.UTF8.GetBytes($"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/">
            <crs:Look><rdf:Description crs:Name="Vivid" crs:Amount="{amount}"><crs:Parameters><rdf:Description>
            <crs:ToneCurvePV2012><rdf:Seq><rdf:li>0, 0</rdf:li><rdf:li>128, 160</rdf:li><rdf:li>255, 255</rdf:li></rdf:Seq></crs:ToneCurvePV2012>
            </rdf:Description></crs:Parameters></rdf:Description></crs:Look>
            </rdf:Description></rdf:RDF></x:xmpmeta>
            """));
        return DevelopRenderer.Plan(Prepare("21_orientation_1"), settings, new(ApplyXmpDevelop: true, LookDirectories: []));
    }

    private static double Middle(DevelopPlan plan) => plan.Settings.Look!.ToneCurve![1].Output;

    [GoldenFact]
    public void Plan_applies_the_look_amount()
    {
        var plan = PlanWithAmount("0.5");

        Assert.Equal((128 + 16) / 255.0, Middle(plan), 9);
        Assert.Empty(plan.Notes);
        Assert.Empty(plan.Unapplied);
    }

    [GoldenTheory]
    [InlineData("3", "look 'Vivid': amount 3 clamped to 2", (128 + 64) / 255.0)]
    [InlineData("-1", "look 'Vivid': amount -1 clamped to 0", 128 / 255.0)]
    [InlineData("2.5", "look 'Vivid': amount 2.5 clamped to 2", (128 + 64) / 255.0)]
    public void Out_of_range_amount_is_clamped_and_noted(string amount, string note, double middle)
    {
        var plan = PlanWithAmount(amount);

        Assert.Equal(note, Assert.Single(plan.Notes));
        Assert.Equal(middle, Middle(plan), 9);
    }

    [GoldenFact]
    public void An_amount_that_is_not_a_number_is_the_full_look()
    {
        var plan = PlanWithAmount("NaN");

        Assert.Empty(plan.Notes);
        Assert.Equal(160 / 255.0, Middle(plan), 9);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void NaN_amount_reaches_the_guard(double amount)
    {
        // Whatever the XMP parser makes of "NaN", the plan's guard reads a non-finite amount as the full look.
        var notes = new List<string>();

        Assert.Equal(1, DevelopRenderer.Amount(new CreativeLook("T", null, null, Amount: amount), notes));
        Assert.Empty(notes);
    }

    [GpuTheory]
    [InlineData("21_orientation_6")]
    public void Gpu_matches_cpu_for_a_partial_look(string sample)
    {
        var n = Prepare(sample);
        var settings = new RenderSettings { Look = LookAmount.Apply(L(Entry, Curve), 0.5) };
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");
        Assert.True(gpu.CanRender(n, settings), "GPU backend declines the look");

        int w = (int)n.Stage3.Bounds.W, h = (int)n.Stage3.Bounds.H;
        var stats = ImageDiff.Compare(
            new DecodedImage(w, h, gpu.RenderRgb8(n, settings)),
            new DecodedImage(w, h, DngRenderer.RenderRgb8(n, settings)));

        output.WriteLine($"{sample}: max {stats.Max}, mean {stats.Mean:0.00000}, p99 {stats.P99}");
        Assert.True(stats.Max <= 2, $"{sample}: GPU vs CPU max {stats.Max}, mean {stats.Mean:0.000}");
    }

    [ReferenceSetFact]
    public void Reference_set_look_amounts_are_counted_and_in_range()
    {
        string[] files = Directory.GetFiles(ReferenceSet.Root!, "*.dng");
        Assert.NotEmpty(files);
        var amounts = files
            .Select(path => XmpLook.Read(ReferenceSet.EmbeddedXmp(path).Settings.Packet.Span)?.Amount)
            .OfType<double>()
            .ToList();

        var other = amounts.Where(a => a != 1).ToList();
        output.WriteLine($"{files.Length} files, {amounts.Count} with a look, {other.Count} with an Amount other than 1");
        output.WriteLine("distinct amounts: " + string.Join(", ", amounts.GroupBy(a => a).OrderBy(g => g.Key)
            .Select(g => FormattableString.Invariant($"{g.Key} ({g.Count()} files)"))));
        Assert.All(amounts, a => Assert.True(double.IsFinite(a) && a is >= 0 and <= 2, $"amount {a}"));
    }
}
