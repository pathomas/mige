using System.Globalization;
using System.Text;

namespace Mige.DevelopFit;

/// <summary>One file compared by both runs of <c>--compare</c>: its MeanDeltaE in each, and the groups it is in.</summary>
internal sealed record CompareRow(string Name, double Before, double After, bool ToneSliders, bool HdrEdit);

/// <summary>
/// One group's row of <c>compare.md</c>. A change is After minus Before, so below 0 is better. Worse and Better
/// count the files that changed by more than 0.5, Unchanged those by less than 0.0001, and OutsideChanged the
/// files <b>not</b> in the group that changed by 0.0001 or more. An empty group has NaN means and no names.
/// </summary>
internal sealed record CompareGroup(
    string Name, int Files, double MeanBefore, double MeanAfter, double MeanChange, double MedianChange,
    int Worse, int Better, int Unchanged, string? WorstName, double WorstChange, string? BestName, double BestChange,
    int OutsideChanged, bool Pass)
{
    /// <summary>The files counted in <see cref="OutsideChanged"/>, in the rows' order.</summary>
    public IReadOnlyList<string> OutsideNames { get; init; } = [];
}

/// <summary><c>--compare</c>: the per-file changes against an earlier run, and the acceptance rule over them.</summary>
internal static class CompareReport
{
    private const double MinimumGain = 0.02;
    private const double Notable = 0.5;
    private const double Changed = 0.0001;
    private const int NamesListed = 20;

    /// <summary>The MeanDeltaE of each "Compared" row of <paramref name="folder"/>'s <c>results.csv</c>, by name.</summary>
    /// <exception cref="UsageException">The file lacks a column the comparison reads.</exception>
    public static Dictionary<string, double> ReadResults(string folder)
    {
        string path = Path.Combine(folder, "results.csv");
        string[] lines = File.ReadAllLines(path);
        var header = lines.Length > 0 ? Cells(lines[0]) : [];
        int Column(string column) => header.IndexOf(column) is var at and >= 0
            ? at
            : throw new UsageException($"--compare: no {column} column in {path}");
        int name = Column("Name"), status = Column("Status"), deltaE = Column("MeanDeltaE");

        var results = new Dictionary<string, double>(StringComparer.Ordinal);
        foreach (string line in lines.Skip(1))
        {
            var cells = Cells(line);
            // A row cut short by a crash, or without a figure, was not compared.
            if (cells.Count == header.Count && cells[status] == "Compared"
                && double.TryParse(cells[deltaE], NumberStyles.Float, CultureInfo.InvariantCulture, out double value)
                && double.IsFinite(value))
            {
                results[cells[name]] = value;
            }
        }

        return results;
    }

    // The fields of one line as Reports writes them: quoted when they hold a comma or a quote, quotes doubled.
    private static List<string> Cells(string line)
    {
        var cells = new List<string>();
        var cell = new StringBuilder();
        bool quoted = false;
        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];
            if (quoted)
            {
                if (c != '"') cell.Append(c);
                else if (i + 1 < line.Length && line[i + 1] == '"') cell.Append(line[++i]);
                else quoted = false;
            }
            else if (c == '"') quoted = true;
            else if (c == ',')
            {
                cells.Add(cell.ToString());
                cell.Clear();
            }
            else cell.Append(c);
        }

        cells.Add(cell.ToString());
        return cells;
    }

    /// <summary>Every group, in the order of <c>compare.md</c>, an empty one included.</summary>
    public static IReadOnlyList<CompareGroup> Build(IReadOnlyList<CompareRow> rows) =>
    [
        Group("all", rows, _ => true),
        Group("tone sliders", rows, r => r.ToneSliders),
        Group("no tone sliders", rows, r => !r.ToneSliders),
        Group("HDREditMode", rows, r => r.HdrEdit),
        Group("no HDREditMode", rows, r => !r.HdrEdit),
    ];

    // Rounded, so that two four-decimal scores that differ by exactly a threshold are on the right side of it.
    private static double Change(CompareRow row) => Math.Round(row.After - row.Before, 9);

    private static CompareGroup Group(string name, IReadOnlyList<CompareRow> rows, Func<CompareRow, bool> member)
    {
        var members = rows.Where(member).ToList();
        var outsideNames = rows.Where(r => !member(r) && Math.Abs(Change(r)) >= Changed).Select(r => r.Name).ToList();
        int outside = outsideNames.Count;
        if (members.Count == 0)
        {
            return new(name, 0, double.NaN, double.NaN, double.NaN, double.NaN, 0, 0, 0, null, double.NaN, null, double.NaN, outside, false) { OutsideNames = outsideNames };
        }

        double[] changes = members.Select(Change).Order().ToArray();
        double mean = changes.Average();
        double median = (changes[(changes.Length - 1) / 2] + changes[changes.Length / 2]) / 2;
        int worse = changes.Count(c => c > Notable), better = changes.Count(c => c < -Notable);
        var worst = members.MaxBy(Change)!;
        var best = members.MinBy(Change)!;
        // The spread guard. The mean falls by the mean of the changes; rounded as a change is.
        bool pass = Math.Round(mean, 9) <= -MinimumGain && median <= 0 && worse <= better && outside == 0;
        return new(name, members.Count, members.Average(r => r.Before), members.Average(r => r.After), mean, median,
            worse, better, changes.Count(c => Math.Abs(c) < Changed), worst.Name, Change(worst), best.Name, Change(best), outside, pass)
        {
            OutsideNames = outsideNames,
        };
    }

    /// <summary>
    /// <c>compare.md</c>: a row per group that has files, then the names behind each row's OutsideChanged.
    /// <paramref name="dropped"/> are the files the base compared and this run did not.
    /// </summary>
    public static void Write(string path, IReadOnlyList<string> args, string baseFolder, string runFolder,
        IReadOnlyList<CompareRow> rows, IReadOnlyList<string> dropped)
    {
        var text = new StringBuilder();
        text.AppendLine("# DevelopFit comparison").AppendLine();
        text.AppendLine($"Command: `DevelopFit {Reports.CommandLine(args)}`");
        text.AppendLine($"Commit: {Reports.Commit()}");
        text.AppendLine($"Base: {Path.GetFullPath(baseFolder)}");
        text.AppendLine($"Run: {Path.GetFullPath(runFolder)}");
        text.AppendLine($"Compared in both runs: {rows.Count} files (aggregated in this run)");
        text.AppendLine($"Compared in the base but not in this run: {dropped.Count} files");
        if (dropped.Count > 0) text.AppendLine();
        foreach (string name in dropped) text.AppendLine($"- {name}");
        text.AppendLine().AppendLine("| Group | Files | MeanBefore | MeanAfter | MeanChange | MedianChange | Worse | Better | Unchanged "
            + "| WorstName | WorstChange | BestName | BestChange | OutsideChanged | Pass |");
        text.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---|---:|---:|---|");
        var groups = Build(rows).Where(g => g.Files > 0).ToList();
        foreach (var g in groups)
        {
            text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"| {g.Name} | {g.Files} | {Reports.Number(g.MeanBefore)} | {Reports.Number(g.MeanAfter)} | {Reports.Number(g.MeanChange)} "
                + $"| {Reports.Number(g.MedianChange)} | {g.Worse} | {g.Better} | {g.Unchanged} | {g.WorstName} | {Reports.Number(g.WorstChange)} "
                + $"| {g.BestName} | {Reports.Number(g.BestChange)} | {g.OutsideChanged} | {(g.Pass ? "pass" : "fail")} |"));
        }

        var outside = groups.Where(g => g.OutsideChanged > 0).ToList();
        if (outside.Count > 0) text.AppendLine().AppendLine("## Changed outside the group").AppendLine();
        foreach (var g in outside)
        {
            string more = g.OutsideChanged > NamesListed ? $" and {g.OutsideChanged - NamesListed} more" : "";
            text.AppendLine($"- {g.Name}: {string.Join(", ", g.OutsideNames.Take(NamesListed))}{more}");
        }

        File.WriteAllText(path, text.ToString(), Reports.Utf8);
    }
}
