using Mige.DevelopFit;

namespace Mige.Tests.DevelopFit;

public sealed class CompareReportTests
{
    private static CompareRow[] Rows =>
    [
        new("a", 5, 4, ToneSliders: true, HdrEdit: false),
        new("b", 5, 5.2, ToneSliders: true, HdrEdit: false),
        new("c", 6, 6.00001, ToneSliders: true, HdrEdit: false),
        new("d", 4, 5, ToneSliders: false, HdrEdit: true),
    ];

    private static CompareGroup Group(IReadOnlyList<CompareRow> rows, string name) =>
        CompareReport.Build(rows).Single(g => g.Name == name);

    [Fact]
    public void Statistics_follow_the_per_file_changes()
    {
        Assert.Equal(["all", "tone sliders", "no tone sliders", "HDREditMode", "no HDREditMode"],
            CompareReport.Build(Rows).Select(g => g.Name));

        var tone = Group(Rows, "tone sliders");

        Assert.Equal(3, tone.Files);
        Assert.Equal(16.0 / 3, tone.MeanBefore, 1e-4);
        Assert.Equal(15.20001 / 3, tone.MeanAfter, 1e-4);
        Assert.Equal(-0.26667, tone.MeanChange, 1e-4);
        Assert.Equal(0.00001, tone.MedianChange, 1e-6);
        Assert.Equal(0, tone.Worse);
        Assert.Equal(1, tone.Better);
        Assert.Equal(1, tone.Unchanged);
        Assert.Equal("b", tone.WorstName);
        Assert.Equal(0.2, tone.WorstChange, 1e-6);
        Assert.Equal("a", tone.BestName);
        Assert.Equal(-1, tone.BestChange, 1e-6);
        Assert.Equal(1, tone.OutsideChanged); // d
        Assert.False(tone.Pass);
    }

    [Fact]
    public void Median_of_an_even_count_is_the_mean_of_the_middle_two()
    {
        // Changes -1, 0.00001, 0.2, 1.
        Assert.Equal((0.00001 + 0.2) / 2, Group(Rows, "all").MedianChange, 1e-9);
    }

    [Fact]
    public void Pass_needs_every_condition()
    {
        CompareRow[] rows =
        [
            new("a", 5, 4.9, true, false),
            new("b", 6, 5.9, true, false),
            new("c", 4, 4, false, false),
        ];
        Assert.True(Group(rows, "tone sliders").Pass);

        Assert.False(Group([.. rows[..2], rows[2] with { After = 4.001 }], "tone sliders").Pass);
    }

    [Fact]
    public void Outside_changed_and_dropped_files_are_named()
    {
        CompareRow[] rows =
        [
            new("tone", 5, 4, true, false),
            .. Enumerable.Range(10, 25).Select(i => new CompareRow($"f{i}", 4, 4.001, false, false)),
            new("same", 4, 4, false, false),
        ];
        Assert.Equal(Enumerable.Range(10, 25).Select(i => $"f{i}"), Group(rows, "tone sliders").OutsideNames);

        string path = Path.GetTempFileName();
        try
        {
            CompareReport.Write(path, ["set"], "base", "run", rows, ["y", "z"]);
            string text = File.ReadAllText(path).ReplaceLineEndings("\n");

            Assert.Contains("Compared in both runs: 27 files (aggregated in this run)\n", text);
            Assert.Contains("Compared in the base but not in this run: 2 files\n\n- y\n- z\n", text);
            string twenty = string.Join(", ", Enumerable.Range(10, 20).Select(i => $"f{i}"));
            Assert.Contains($"- tone sliders: {twenty} and 5 more\n", text);
            Assert.Contains("- no tone sliders: tone\n", text);
            Assert.DoesNotContain("- all:", text); // nothing is outside "all"

            CompareReport.Write(path, ["set"], "base", "run", [rows[0]], []);
            text = File.ReadAllText(path);
            Assert.Contains("Compared in the base but not in this run: 0 files", text);
            Assert.DoesNotContain("## Changed outside the group", text);
        }
        finally
        {
            File.Delete(path);
        }
    }

    // A tone group whose changes are these, with nothing outside it.
    private static bool Passes(params double[] changes) =>
        Group([.. changes.Select((c, i) => new CompareRow($"f{i}", 4, 4 + c, true, false))], "tone sliders").Pass;

    [Fact]
    public void Pass_thresholds_are_exact_for_four_decimal_scores()
    {
        Assert.True(Passes(-0.02)); // the mean falls by exactly 0.02
        Assert.False(Passes(-0.0199));
        Assert.False(Passes(-1, 0.1, 0.1)); // the median rises
        Assert.False(Passes(-3, 0.6, 0.6, -0.4, -0.4, -0.4)); // two worse, one better
        Assert.True(Passes(-3, 0.5, 0.5, -0.4, -0.4, -0.4)); // 0.5 is not "more than 0.5"
    }

    [Fact]
    public void A_change_of_one_ten_thousandth_counts()
    {
        var group = Group([new("a", 4.1, 4.1001, false, false), new("b", 4, 3, true, false)], "tone sliders");

        Assert.Equal(1, group.OutsideChanged);
    }
}
