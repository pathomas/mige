using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace Mige.DevelopFit;

/// <summary>One line of <c>results.csv</c>.</summary>
/// <param name="Status">
/// "Compared", "Skipped", "Failed", "NoReference" or, in a sweep, "Excluded" (not rendered). A plain run
/// and the full-size run that ends a fit render excluded cases too; only their reason says so.
/// </param>
internal sealed record ResultRow(ReferenceCase Case, string Status)
{
    /// <summary>The comparison, when the status is "Compared".</summary>
    public ImageComparison? Metrics { get; init; }

    /// <summary>The tone comparison, when the status is "Compared" and the run has <c>--tone-report</c>.</summary>
    public ToneComparison? Tone { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public bool? Hdr { get; init; }
    public string? RefColorSpace { get; init; }

    /// <summary>Empty in a plain run; else "exact", or "full:" and why the case has no proxy.</summary>
    public string Proxy { get; init; } = "";

    /// <summary>Why the case was skipped or failed, else null.</summary>
    public string? Problem { get; init; }

    /// <summary>Active Camera Raw settings that the develop plan did not apply.</summary>
    public IReadOnlyList<string> Unapplied { get; init; } = [];

    /// <summary>Camera Raw settings that the develop plan did not recognise.</summary>
    public IReadOnlyList<string> Unrecognised { get; init; } = [];

    public bool Aggregated => Status == "Compared" && Case.ExcludeReason is null;

    public string Reason => string.Join("; ", new[]
    {
        Problem,
        Case.ExcludeReason is { } excluded ? $"excluded: {excluded}" : null,
        Case.SidecarNote,
        Unapplied.Count > 0 ? $"not applied: {string.Join(", ", Unapplied)}" : null,
        Unrecognised.Count > 0 ? $"unrecognised: {string.Join(", ", Unrecognised)}" : null,
    }.Where(r => r is not null));
}

/// <summary>The means over the compared, non-excluded cases. NaN where there is nothing to average.</summary>
internal sealed record Aggregate(int Files, double MeanDeltaE, double P99DeltaE, double MeanAbs, double DetailRatio)
{
    public static Aggregate Of(IReadOnlyCollection<ImageComparison> comparisons) => new(
        comparisons.Count,
        Mean(comparisons.Select(c => c.MeanDeltaE)),
        Mean(comparisons.Select(c => c.P99DeltaE)),
        Mean(comparisons.Select(c => c.MeanAbs)),
        Mean(comparisons.Select(c => c.DetailRatio)));

    // A flat reference has no detail ratio.
    private static double Mean(IEnumerable<double> values) =>
        values.Where(double.IsFinite).DefaultIfEmpty(double.NaN).Average();
}

/// <summary>
/// One compared case of <c>tone.md</c>, with the groups it belongs to: whether a tone slider or
/// <c>LensProfileEnable</c> is active in its effective settings, whether it renders as HDR, and whether it is
/// an HDR edit (<c>HDREditMode</c> is active).
/// </summary>
internal sealed record ToneRow(string Name, ImageComparison Metrics, ToneComparison Tone, bool ToneSliders, bool LensProfile, bool Hdr, bool HdrEdit);

/// <summary>The files the tool writes: UTF-8 (no BOM), invariant culture.</summary>
internal static class Reports
{
    public const string ResultsHeader =
        "Name,Group,Status,MeanDeltaE,P99DeltaE,MeanAbs,DetailRatio,Width,Height,Hdr,RefColorSpace,Proxy,Tuning,Overrides,Reason";

    /// <summary>The columns <c>--tone-report</c> adds to <see cref="ResultsHeader"/>.</summary>
    public const string ToneHeader = "CoarseDeltaE,BlockFactor,LumaShift,ContrastRatio,Q10,Q20,Q30,Q40,Q50,Q60,Q70,Q80,Q90";

    private const int ToneColumns = 13;

    public const string SweepHeader = "Value,Files,MeanDeltaE,P99DeltaE,MeanAbs,DetailRatio";

    public static readonly Encoding Utf8 = new UTF8Encoding(false);

    /// <summary>A CSV file with its header written. Flush after each row, so an interrupted run keeps them.</summary>
    public static StreamWriter CreateCsv(string path, string header)
    {
        var writer = new StreamWriter(path, append: false, Utf8);
        writer.WriteLine(header);
        writer.Flush();
        return writer;
    }

    /// <summary>With <paramref name="tone"/>, the row ends in the <see cref="ToneHeader"/> cells, empty unless compared.</summary>
    public static void WriteRow(StreamWriter csv, ResultRow row, string tuning, string overrides, bool tone = false)
    {
        var m = row.Metrics;
        IEnumerable<string> cells = new[]
        {
            row.Case.Name,
            row.Case.Group,
            row.Status,
            Number(m?.MeanDeltaE),
            Number(m?.P99DeltaE),
            Number(m?.MeanAbs),
            Number(m?.DetailRatio),
            row.Width?.ToString(CultureInfo.InvariantCulture) ?? "",
            row.Height?.ToString(CultureInfo.InvariantCulture) ?? "",
            row.Hdr?.ToString() ?? "",
            row.RefColorSpace ?? "",
            row.Proxy,
            tuning,
            overrides,
            row.Reason,
        };
        if (tone) cells = cells.Concat(ToneCells(row.Tone));
        csv.WriteLine(string.Join(',', cells.Select(Escape)));
        csv.Flush();
    }

    private static IEnumerable<string> ToneCells(ToneComparison? t)
    {
        if (t is null) return Enumerable.Repeat("", ToneColumns);
        return new[] { Number(t.CoarseDeltaE), t.BlockFactor.ToString(CultureInfo.InvariantCulture), Number(t.LumaShift), Number(t.ContrastRatio) }
            .Concat(t.QuantileShift.Select(q => Number(q)));
    }

    /// <summary>
    /// <c>tone.md</c>: the means of the tone metrics per group, a group only when it has cases. <paramref name="scope"/>
    /// says what the figures are of. NaN values (a flat reference's ContrastRatio) are left out of the means.
    /// </summary>
    public static void WriteToneReport(string path, IReadOnlyList<string> args, string scope, IReadOnlyList<ToneRow> rows)
    {
        var text = new StringBuilder();
        text.AppendLine("# DevelopFit tone report").AppendLine();
        text.AppendLine($"Command: `DevelopFit {CommandLine(args)}`");
        text.AppendLine($"Commit: {Commit()}");
        text.AppendLine(scope);
        text.AppendLine().AppendLine("| Group | Files | MeanDeltaE | CoarseDeltaE | LumaShift | ContrastRatio | Q10 | Q20 | Q30 | Q40 | Q50 | Q60 "
            + "| Q70 | Q80 | Q90 |");
        text.AppendLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|");
        (string Name, Func<ToneRow, bool> Member)[] groups =
        [
            ("all", _ => true),
            ("tone sliders", r => r.ToneSliders),
            ("no tone sliders", r => !r.ToneSliders),
            ("LensProfileEnable", r => r.LensProfile),
            ("no LensProfileEnable", r => !r.LensProfile),
            ("Hdr", r => r.Hdr),
            ("not Hdr", r => !r.Hdr),
            ("HDREditMode", r => r.HdrEdit),
            ("no HDREditMode", r => !r.HdrEdit),
        ];
        foreach (var (name, member) in groups)
        {
            var members = rows.Where(member).ToList();
            if (members.Count == 0) continue;

            var cells = new List<string>
            {
                name,
                members.Count.ToString(CultureInfo.InvariantCulture),
                Number(Mean(members.Select(r => r.Metrics.MeanDeltaE))),
                Number(Mean(members.Select(r => r.Tone.CoarseDeltaE))),
                Number(Mean(members.Select(r => r.Tone.LumaShift))),
                Number(Mean(members.Select(r => r.Tone.ContrastRatio))),
            };
            for (int i = 0; i < 9; i++) cells.Add(Number(Mean(members.Select(r => r.Tone.QuantileShift[i]))));
            text.AppendLine($"| {string.Join(" | ", cells)} |");
        }

        File.WriteAllText(path, text.ToString(), Utf8);

        static double Mean(IEnumerable<double> values) => values.Where(double.IsFinite).DefaultIfEmpty(double.NaN).Average();
    }

    public static void WriteSweepRow(StreamWriter csv, double value, Aggregate a)
    {
        csv.WriteLine(string.Join(',',
            value.ToString(CultureInfo.InvariantCulture), a.Files.ToString(CultureInfo.InvariantCulture),
            Number(a.MeanDeltaE), Number(a.P99DeltaE), Number(a.MeanAbs), Number(a.DetailRatio)));
        csv.Flush();
    }

    public static void WriteSummary(
        string path, IReadOnlyList<string> args, IReadOnlyList<ResultRow> rows, IReadOnlyList<string> orphans, int? proxy)
    {
        var text = new StringBuilder();
        text.AppendLine("# DevelopFit summary").AppendLine();
        text.AppendLine($"Command: `DevelopFit {CommandLine(args)}`");
        text.AppendLine($"Commit: {Commit()}");
        text.AppendLine($"Date: {DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm zzz", CultureInfo.InvariantCulture)}");
        if (proxy is { } factor)
        {
            text.AppendLine($"Metrics at the starting values, on proxies at 1/{factor} size (full size for the proxy fallbacks).");
        }

        text.AppendLine().AppendLine("| Group | Files | MeanDeltaE | P99DeltaE | MeanAbs | DetailRatio |");
        text.AppendLine("|---|---:|---:|---:|---:|---:|");
        var aggregated = rows.Where(r => r.Aggregated).ToList();
        foreach (var group in aggregated.GroupBy(r => r.Case.Group).OrderBy(g => g.Key, StringComparer.Ordinal))
        {
            TableRow(group.Key, group);
        }

        TableRow("all", aggregated);

        List("Skipped", rows.Where(r => r.Status == "Skipped").Select(r => $"{r.Case.Name}: {r.Problem}"));
        List("Failed", rows.Where(r => r.Status == "Failed").Select(r => $"{r.Case.Name}: {r.Problem}"));
        List("Excluded", rows.Where(r => r.Case.ExcludeReason is not null).Select(r => $"{r.Case.Name}: {r.Case.ExcludeReason}"));
        List("Not compared (no reference / orphan JPEG)",
            rows.Where(r => r.Case.JpegPath is null).Select(r => $"no reference: {r.Case.Name}")
                .Concat(orphans.Select(o => $"orphan JPEG: {Path.GetFileName(o)}")));
        List("Proxy fallbacks", rows.Where(r => r.Proxy.StartsWith("full:", StringComparison.Ordinal))
            .Select(r => $"{r.Case.Name}: {r.Proxy["full:".Length..]}"));
        List("Not applied", rows.SelectMany(r => r.Unapplied)
            .GroupBy(name => name, StringComparer.Ordinal)
            .OrderByDescending(g => g.Count()).ThenBy(g => g.Key, StringComparer.Ordinal)
            .Select(g => $"{g.Key}: {g.Count()} {(g.Count() == 1 ? "file" : "files")}"));
        List("Sidecar notes", rows.Where(r => r.Case.SidecarNote is not null).Select(r => $"{r.Case.Name}: {r.Case.SidecarNote}"));

        File.WriteAllText(path, text.ToString(), Utf8);

        void TableRow(string name, IEnumerable<ResultRow> members)
        {
            var a = Aggregate.Of(members.Select(r => r.Metrics!).ToList());
            text.AppendLine($"| {name} | {a.Files} | {Number(a.MeanDeltaE)} | {Number(a.P99DeltaE)} | {Number(a.MeanAbs)} "
                + $"| {Number(a.DetailRatio)} |");
        }

        void List(string title, IEnumerable<string> items)
        {
            text.AppendLine().AppendLine($"## {title}").AppendLine();
            var lines = items.Select(i => $"- {OneLine(i)}").ToList();
            if (lines.Count == 0) text.AppendLine("None.");
            foreach (string line in lines) text.AppendLine(line);
        }
    }

    /// <summary>Four decimals; empty for a missing or non-finite value.</summary>
    public static string Number(double? value) =>
        value is { } v && double.IsFinite(v) ? v.ToString("0.####", CultureInfo.InvariantCulture) : "";

    private static string OneLine(string text) => text.ReplaceLineEndings(" ");

    private static string Escape(string field)
    {
        field = OneLine(field);
        return field.AsSpan().IndexOfAny(',', '"') < 0 ? field : $"\"{field.Replace("\"", "\"\"")}\"";
    }

    internal static string CommandLine(IReadOnlyList<string> args) =>
        string.Join(' ', args.Select(a => a.Length == 0 || a.Any(char.IsWhiteSpace) ? $"\"{a}\"" : a));

    // The commit of the code that is running, marked "-dirty" with uncommitted changes unless dirty is false: git
    // is asked from the tool's own folder, never from the current one, which could be the reference set's checkout.
    internal static string Commit(bool dirty = true)
    {
        try
        {
            string[] arguments = dirty ? ["describe", "--always", "--dirty", "--exclude=*"] : ["describe", "--always", "--exclude=*"];
            var start = new ProcessStartInfo("git", arguments)
            {
                WorkingDirectory = AppContext.BaseDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            };
            using var git = Process.Start(start);
            if (git is null) return "unknown";
            var errors = git.StandardError.ReadToEndAsync();
            string commit = git.StandardOutput.ReadToEnd().Trim();
            git.WaitForExit();
            errors.Wait();
            return git.ExitCode == 0 && commit.Length > 0 ? commit : "unknown";
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        {
            return "unknown";
        }
    }
}
