using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Core;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Develop.Color;

public class LookTableBuilderTests(ITestOutputHelper output)
{
    private static HueSatMap.HsbModify Identity(double h, double s, double v) => new(0, 1, 1);

    private static float[] Data(HueSatMap map)
    {
        var data = new float[map.EntryCount * 3];
        map.CopyTo(data);
        return data;
    }

    // A table in storage order, from (value, hue, sat) indexes.
    private static HueSatMap Table(int hues, int sats, int vals, Func<int, int, int, HueSatMap.HsbModify> entry,
        ProfileTableEncoding encoding = ProfileTableEncoding.Linear)
    {
        var data = new float[hues * sats * vals * 3];
        int at = 0;
        for (int k = 0; k < vals; k++)
            for (int i = 0; i < hues; i++)
                for (int j = 0; j < sats; j++)
                {
                    var e = entry(k, i, j);
                    data[at++] = e.HueShift;
                    data[at++] = e.SatScale;
                    data[at++] = e.ValScale;
                }
        return new HueSatMap(hues, sats, vals, data) { ValueEncoding = encoding };
    }

    [Fact]
    public void No_existing_table_builds_a_90_by_16_grid_of_the_edit()
    {
        var m = LookTableBuilder.Compose(null, (h, s, v) => new((float)(h / 100), (float)(1 + s), (float)v));

        Assert.Equal((90, 16, 1), (m.HueDivisions, m.SatDivisions, m.ValDivisions));
        Assert.Equal(ProfileTableEncoding.Linear, m.ValueEncoding);
        var d = Data(m);
        int e = (45 * 16 + 15) * 3; // hue 180 degrees, sat 1; one value division, so val 1
        Assert.Equal(1.8f, d[e], 5);
        Assert.Equal(2f, d[e + 1], 5);
        Assert.Equal(1f, d[e + 2], 5);
    }

    [Fact]
    public void Identity_edit_on_a_90_by_16_table_copies_it()
    {
        var random = new Random(3);
        var existing = Table(90, 16, 1, (_, _, _) =>
            new(random.NextSingle() * 60 - 30, random.NextSingle() * 2, random.NextSingle() * 2));

        var m = LookTableBuilder.Compose(existing, Identity);

        Assert.NotSame(existing, m);
        Assert.Equal(Data(existing), Data(m));
    }

    [Fact]
    public void A_coarse_3d_table_is_resampled_and_keeps_its_value_axis()
    {
        var existing = Table(36, 8, 3, (k, i, j) => new(
                (float)(5 * Math.Sin(2 * Math.PI * i / 36)), (float)(1 + 0.2 * j / 7), (float)(1 - 0.1 * k / 2)),
            ProfileTableEncoding.Srgb);
        var before = Data(existing);
        var values = new HashSet<double>();

        var m = LookTableBuilder.Compose(existing, (h, s, v) =>
        {
            values.Add(v);
            return Identity(h, s, v);
        });

        Assert.Equal((108, 22, 3), (m.HueDivisions, m.SatDivisions, m.ValDivisions));
        var after = Data(m);
        for (int k = 0; k < 3; k++)
            for (int i = 0; i < 36; i++)
                for (int j = 0; j < 8; j++)
                    for (int c = 0; c < 3; c++) // HueShift, SatScale and ValScale at every old node
                        Assert.Equal(before[((k * 36 + i) * 8 + j) * 3 + c], after[((k * 108 + 3 * i) * 22 + 3 * j) * 3 + c]);
        Assert.Equal(ProfileTableEncoding.Srgb, m.ValueEncoding);
        Assert.Equal([0, 0.5, 1], values.Order());
        Assert.Equal(before, Data(existing));

        var random = new Random(5);
        double worst = 0;
        for (int n = 0; n < 500; n++)
        {
            double r = random.NextDouble(), g = random.NextDouble(), b = random.NextDouble();
            double r0 = r, g0 = g, b0 = b, r1 = r, g1 = g, b1 = b;
            existing.Apply(ref r0, ref g0, ref b0);
            m.Apply(ref r1, ref g1, ref b1);
            worst = Math.Max(worst, Math.Max(Math.Abs(r0 - r1), Math.Max(Math.Abs(g0 - g1), Math.Abs(b0 - b1))));
        }
        output.WriteLine($"worst difference {worst:0.00000}");
        Assert.True(worst <= 0.02, $"worst difference {worst}");
    }

    [Fact]
    public void One_saturation_division_table_keeps_its_values()
    {
        // S0 = 1: the table does not vary with saturation, so every new saturation takes the one old entry.
        var random = new Random(7);
        var existing = Table(90, 1, 1, (_, _, _) =>
            new(random.NextSingle() * 60 - 30, random.NextSingle() * 2, random.NextSingle() * 2));
        var before = Data(existing);

        var m = LookTableBuilder.Compose(existing, Identity);

        Assert.Equal((90, 16, 1), (m.HueDivisions, m.SatDivisions, m.ValDivisions));
        var after = Data(m);
        for (int i = 0; i < 90; i++)
            for (int j = 0; j < 16; j++)
                for (int c = 0; c < 3; c++)
                    Assert.Equal(before[i * 3 + c], after[(i * 16 + j) * 3 + c]);
    }

    [Fact]
    public void Hue_wraps_between_the_last_and_first_division()
    {
        var existing = Table(9, 2, 1, (_, i, _) => new(i == 8 ? 40 : 0, 1, 1));

        var d = Data(LookTableBuilder.Compose(existing, Identity));

        // Cell 85 of 90 is at old hue index 8.5: halfway from the last division back to the first.
        for (int j = 0; j < 16; j++) Assert.Equal(20f, d[(85 * 16 + j) * 3], 4);
    }

    [Fact]
    public void Edits_compose_with_the_existing_entries()
    {
        var existing = Table(90, 16, 1, (_, _, _) => new(5, 1.2f, 0.9f));

        var d = Data(LookTableBuilder.Compose(existing, (_, _, _) => new(3, 0.5f, 2)));

        for (int e = 0; e < d.Length; e += 3)
        {
            Assert.Equal(8f, d[e], 5);
            Assert.Equal(0.6f, d[e + 1], 5);
            Assert.Equal(1.8f, d[e + 2], 5);
        }
    }

    private static PreparedNegative Prepare(string sample)
    {
        using var stream = File.OpenRead(GoldenData.SamplePath(sample));
        return DngDevelop.Prepare(stream);
    }

    [GoldenFact]
    public void WithEdit_copies_the_profile_and_leaves_the_source_unchanged()
    {
        var n = Prepare("01_jxl_linear_raw_integer");
        var table = n.Profile!.LookTable;
        var before = table is null ? null : Data(table);

        var copy = LookTableBuilder.WithEdit(n, new RenderSettings(), (_, _, _) => new(0, 0.5f, 1));

        Assert.NotSame(n.Profile, copy);
        Assert.Same(table, n.Profile.LookTable);
        if (table is not null) Assert.Equal(before, Data(table));
        Assert.NotNull(copy.LookTable);
        Assert.NotSame(table, copy.LookTable);
        Assert.Equal(n.Profile.LookTableEncoding, copy.LookTableEncoding);

        var replacement = n.Profile.CopyForEdit();
        replacement.ToneCurve = [(0, 0), (1, 0.5)];
        replacement.LookTableEncoding = ProfileTableEncoding.Srgb;
        replacement.LookTable = null;

        var fromOverride = LookTableBuilder.WithEdit(n, new RenderSettings(ProfileOverride: replacement), Identity);

        Assert.NotSame(replacement, fromOverride);
        Assert.Same(replacement.ToneCurve, fromOverride.ToneCurve);
        Assert.Equal(ProfileTableEncoding.Srgb, fromOverride.LookTableEncoding);
        Assert.Null(replacement.LookTable);
    }

    [GoldenFact]
    public void WithEdit_applies_the_edit_to_the_look_table_of_the_override_profile()
    {
        var n = Prepare("21_orientation_1");
        var replacement = n.Profile!.CopyForEdit();
        replacement.LookTable = Table(90, 16, 1, (_, _, _) => new(5, 1.2f, 0.9f));
        Func<double, double, double, HueSatMap.HsbModify> halve = (_, _, _) => new(0, 0.5f, 1);

        var fromOverride = LookTableBuilder.WithEdit(n, new RenderSettings(ProfileOverride: replacement), halve);

        var d = Data(fromOverride.LookTable!);
        Assert.Equal(90 * 16 * 3, d.Length);
        for (int e = 0; e < d.Length; e += 3)
        {
            Assert.Equal(5f, d[e], 5);
            Assert.Equal(0.6f, d[e + 1], 5);
            Assert.Equal(0.9f, d[e + 2], 5);
        }

        // Without an override it is the negative's own table (none for this sample) that is edited.
        Assert.Null(n.Profile.LookTable);
        var fromNegative = Data(LookTableBuilder.WithEdit(n, new RenderSettings(), halve).LookTable!);
        for (int e = 0; e < fromNegative.Length; e += 3) Assert.Equal(0.5f, fromNegative[e + 1]);
    }

    [GoldenFact]
    public void WithEdit_without_a_profile_is_rejected()
    {
        var n = Tone.ProfileToneCurveTests.Relabel(Prepare("21_orientation_1"), profile: null, outputReferred: false);
        Assert.Throws<InvalidOperationException>(() => LookTableBuilder.WithEdit(n, new RenderSettings(), Identity));
    }

    [GoldenTheory]
    [InlineData("01_jxl_linear_raw_integer")] // own 36x8x16 look table
    [InlineData("21_orientation_6")] // no look table
    [InlineData("03_jxl_bayer_raw_integer")] // own 36x8x16 look table
    public void Identity_edit_renders_as_the_plain_render(string sample)
    {
        var n = Prepare(sample);
        var edited = new RenderSettings { ProfileOverride = LookTableBuilder.WithEdit(n, new RenderSettings(), Identity) };

        var stats = ImageDiff.Compare(Render(n, new RenderSettings()), Render(n, edited));

        output.WriteLine($"{sample}: max {stats.Max}, mean {stats.Mean:0.00000}");
        Assert.True(stats.Max <= 1, $"{sample}: max {stats.Max}, mean {stats.Mean:0.000}");
    }

    private static DecodedImage Render(PreparedNegative n, RenderSettings settings) =>
        new((int)n.Stage3.Bounds.W, (int)n.Stage3.Bounds.H, DngRenderer.RenderRgb8(n, settings));
}
