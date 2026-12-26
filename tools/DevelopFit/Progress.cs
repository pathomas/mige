using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using Mige.Codecs.Dng.Develop;

namespace Mige.DevelopFit;

/// <summary>What a fit knows of a candidate it scored: the row of <c>scores.csv</c> without its key.</summary>
/// <param name="Complete">False when a case failed to render, which makes <paramref name="Objective"/> +∞.</param>
internal sealed record ScoreEntry(double Objective, double MeanDeltaE, bool Complete, double Seconds);

/// <summary>
/// <c>scores.csv</c>: the score cache of a fit, kept on disk so that <c>--resume</c> can skip what an
/// interrupted fit already rendered. The first line is <c># identity &lt;hex&gt;</c>, then one
/// <c># part &lt;part&gt;</c> line for each part the hash is over, then the column names, then one row per
/// candidate keyed by the candidate's tuning, as the fit describes it.
/// </summary>
internal static class ScoresFile
{
    public const string FileName = "scores.csv";
    public const string Columns = "key,objective,meanDeltaE,complete,seconds";
    private const string IdentityPrefix = "# identity ";
    private const string PartPrefix = "# part ";

    // The groups a refused resume names, in this order, by the first word of a part (see Runner's IdentityParts).
    private static readonly string[] Groups = ["cases", "options", "render", "tuning", "assemblies", "backend", "look dirs"];

    /// <summary>A SHA-256 over the parts, one per line, as lower-case hex.</summary>
    public static string Identity(IEnumerable<string> parts) =>
        Convert.ToHexStringLower(SHA256.HashData(Reports.Utf8.GetBytes(string.Join('\n', parts))));

    /// <summary>The scores in <paramref name="folder"/>; a later row of the same key wins.</summary>
    /// <param name="parts">The parts of <paramref name="identity"/>, to name the groups that differ when it does.</param>
    /// <exception cref="UsageException">There is no file, it does not parse, or it has another identity.</exception>
    public static Dictionary<string, ScoreEntry> Load(string folder, string identity, IReadOnlyList<string> parts)
    {
        string path = Path.Combine(folder, FileName);
        if (!File.Exists(path)) throw new UsageException($"--resume: no {FileName} in {folder}");

        string[] lines = File.ReadAllLines(path, Reports.Utf8);
        int columns = 1;
        while (columns < lines.Length && lines[columns].StartsWith(PartPrefix, StringComparison.Ordinal)) columns++;
        if (columns >= lines.Length || !lines[0].StartsWith(IdentityPrefix, StringComparison.Ordinal) || lines[columns] != Columns)
        {
            throw new UsageException($"--resume: {path} is not a DevelopFit {FileName}");
        }

        if (lines[0][IdentityPrefix.Length..] != identity)
        {
            var stored = lines[1..columns].Select(line => line[PartPrefix.Length..]).ToList();
            throw new UsageException($"--resume: {folder} was scored with different {Differences(stored, parts)}");
        }

        var scores = new Dictionary<string, ScoreEntry>(StringComparer.Ordinal);
        for (int i = columns + 1; i < lines.Length; i++)
        {
            if (lines[i].Length == 0) continue;
            if (!TryReadRow(lines[i], out string key, out var entry))
            {
                // A row cut short by a crash is the last one; any other is damage.
                if (i == lines.Length - 1) break;
                throw new UsageException($"--resume: {path} line {i + 1} is not a score row");
            }

            scores[key] = entry;
        }

        return scores;
    }

    // A row as WriteRow writes it, with values a fit can give. Two rows run together, or a number that turned into
    // NaN, also parse, and would be carried along or be compared with as a score.
    private static bool TryReadRow(string line, out string key, out ScoreEntry entry)
    {
        (key, entry) = ("", new ScoreEntry(0, 0, false, 0));
        string[] fields = line.Split(',');
        if (fields.Length != 5 || !IsKey(fields[0])
            || !TryNumber(fields[1], out double objective) || !TryNumber(fields[2], out double deltaE)
            || !bool.TryParse(fields[3], out bool complete) || !TryNumber(fields[4], out double seconds)
            || !(seconds >= 0 && double.IsFinite(seconds)))
        {
            return false;
        }

        // A complete candidate may have the objective +infinity (the detail guard refused it); an incomplete one always
        // has it, and no MeanDeltaE when no case rendered.
        bool possible = complete
            ? objective >= 0 && deltaE >= 0 && double.IsFinite(deltaE)
            : double.IsPositiveInfinity(objective) && !(deltaE < 0);
        if (!possible) return false;

        (key, entry) = (fields[0], new ScoreEntry(objective, deltaE, complete, seconds));
        return true;
    }

    // Name=value;... with known names, as the fit describes a candidate. No name or number holds a comma.
    private static bool IsKey(string text) => text.Split(';').All(pair =>
        pair.Split('=') is [var name, var value]
        && DevelopTuning.Known.Any(p => p.Name == name)
        && TryNumber(value, out double number) && double.IsFinite(number));

    /// <summary>
    /// The groups whose parts differ, such as <c>cases, options</c>; <c>cases or options</c> when the file lists no
    /// parts or none differs.
    /// </summary>
    internal static string Differences(IReadOnlyList<string> stored, IReadOnlyList<string> current)
    {
        var differ = stored.Count == 0 ? [] : Groups
            .Where(group => !stored.Where(p => Group(p) == group).SequenceEqual(current.Where(p => Group(p) == group), StringComparer.Ordinal))
            .ToList();
        return differ.Count > 0 ? string.Join(", ", differ) : "cases or options";
    }

    private static string Group(string part)
    {
        int space = part.IndexOf(' ');
        return (space < 0 ? part : part[..space]) switch
        {
            "set" or "case" => "cases",
            "known" => "tuning",
            "assembly" or "commit" => "assemblies",
            "backend" => "backend",
            "look-dir" => "look dirs",
            "render" => "render",
            _ => "options",
        };
    }

    /// <summary>True when <paramref name="path"/> exists and has a score row after its header lines.</summary>
    public static bool HasScores(string path) =>
        File.Exists(path) && File.ReadLines(path, Reports.Utf8).SkipWhile(line => line.StartsWith('#')).Skip(1).Any(line => line.Length > 0);

    /// <summary>
    /// A new <c>scores.csv</c> with its identity, its parts, the columns and the carried scores written, open for
    /// appending. The header and the carried rows go to a temporary file that is then moved over
    /// <paramref name="path"/>, so a crash meanwhile leaves the old file whole, which may be the one they were
    /// loaded from.
    /// </summary>
    public static StreamWriter Create(
        string path, string identity, IReadOnlyList<string> parts, IReadOnlyDictionary<string, ScoreEntry> carried)
    {
        string temporary = path + ".tmp";
        using (var writer = new StreamWriter(temporary, append: false, Reports.Utf8))
        {
            writer.WriteLine(IdentityPrefix + identity);
            foreach (string part in parts) writer.WriteLine(PartPrefix + part);
            writer.WriteLine(Columns);
            foreach (var (key, entry) in carried) WriteRow(writer, key, entry);
        }

        File.Move(temporary, path, overwrite: true);
        return new StreamWriter(path, append: true, Reports.Utf8);
    }

    /// <summary>Writes one row and flushes it, so an interrupted fit keeps it.</summary>
    public static void Append(StreamWriter writer, string key, ScoreEntry entry)
    {
        WriteRow(writer, key, entry);
        writer.Flush();
    }

    private static void WriteRow(StreamWriter writer, string key, ScoreEntry e) =>
        writer.WriteLine(string.Join(',', key, Exact(e.Objective), Exact(e.MeanDeltaE), e.Complete.ToString(), Exact(e.Seconds)));

    // Round-trip text, so that a resumed fit compares the very values the first one had.
    private static string Exact(double value) => value.ToString("R", CultureInfo.InvariantCulture);

    private static bool TryNumber(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value);
}

/// <summary>
/// The progress of a run, for watching a long fit: <c>progress.log</c>, one line per event flushed at once,
/// and <c>dashboard.html</c>, rewritten whole after each event.
/// </summary>
internal sealed class Progress : IDisposable
{
    public const string LogName = "progress.log";
    public const string DashboardName = "dashboard.html";

    private readonly string _dashboard;
    private readonly string _mode;
    private readonly string _commandLine;
    private readonly TextWriter _error;
    private readonly StreamWriter _log;
    private readonly DateTimeOffset _started = DateTimeOffset.Now;
    private readonly List<CaseLine> _cases = [];
    private readonly Dictionary<string, CaseLine> _byName = new(StringComparer.Ordinal);
    private readonly List<Candidate> _scored = [];
    private Candidate? _best;
    private string _phase = "starting";
    private string _outcome = "running";
    private string? _failure;
    private bool _dashboardFailed;

    public Progress(string folder, string mode, string commandLine, TextWriter error)
    {
        _dashboard = Path.Combine(folder, DashboardName);
        _mode = mode;
        _commandLine = commandLine;
        _error = error;
        _log = new StreamWriter(Path.Combine(folder, LogName), append: false, Reports.Utf8);
        Log($"started {mode}: DevelopFit {commandLine}");
    }

    /// <summary>The phase shown on the dashboard, such as <c>pass 2 of 3</c>. Writes no log line.</summary>
    public void Phase(string phase)
    {
        _phase = phase;
        WriteDashboard();
    }

    /// <summary>A case was prepared (<paramref name="kind"/> <c>prepared</c>) or rendered at full size (<c>rendered</c>).</summary>
    /// <param name="line">The console line, <c>[i/n] &lt;name&gt;: &lt;status&gt; MeanDeltaE &lt;x&gt;</c>.</param>
    public void Case(string kind, int index, int count, ResultRow row, string line)
    {
        double? deltaE = row.Metrics?.MeanDeltaE;
        if (_byName.TryGetValue(row.Case.Name, out var known))
        {
            // The final run of a fit: the start is kept, the full-size result added.
            known.Final = deltaE;
            known.Status = row.Status;
            if (row.Problem is { } problem) known.Note = problem;
        }
        else
        {
            var added = new CaseLine(row.Case.Name, row.Case.Group)
            {
                Status = row.Status, Proxy = row.Proxy, Start = deltaE, Note = row.Problem ?? row.Case.ExcludeReason,
            };
            _cases.Add(added);
            _byName[added.Name] = added;
        }

        _phase = $"{(kind == "prepared" ? "preparing" : "rendering")} {index}/{count}";
        Log($"{kind} {line}");
    }

    public void Duplicate(string name, string of)
    {
        if (_byName.TryGetValue(name, out var line)) line.Note = $"duplicate of {of}";
        Log($"duplicate {name}: duplicate of {of}");
    }

    /// <param name="pass">The pass, <c>pass 1</c>, or <c>sweep</c>.</param>
    /// <param name="values">The candidate's fitted values, <c>Name=value,...</c>.</param>
    public void Scored(string pass, string values, double objective, double meanDeltaE, double seconds, bool cached)
    {
        var candidate = new Candidate(_scored.Count + 1, pass, values, objective, meanDeltaE);
        _scored.Add(candidate);
        if (objective < (_best?.Objective ?? double.PositiveInfinity)) _best = candidate;
        Log(string.Create(CultureInfo.InvariantCulture,
            $"scored {pass} {values}: objective {Reports.Number(objective)}, MeanDeltaE {Reports.Number(meanDeltaE)}, "
            + $"{seconds:0.#} s, {(cached ? "cached" : "computed")}"));
    }

    /// <param name="pass">"start" or "pass p".</param>
    public void PassEnded(string pass, string values, double objective, double meanDeltaE) =>
        Log($"{pass} ended {values}: objective {Reports.Number(objective)}, MeanDeltaE {Reports.Number(meanDeltaE)}");

    public void Finished(string summary)
    {
        _outcome = "finished";
        _phase = "finished";
        Log($"finished: {summary}");
    }

    public void Failed(string message)
    {
        _outcome = "failed";
        _failure = message;
        Log($"failed: {message}");
    }

    public void Dispose() => _log.Dispose();

    private void Log(string line)
    {
        _log.WriteLine($"{DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)} {OneLine(line)}");
        _log.Flush();
        WriteDashboard();
    }

    // A dashboard that cannot be replaced (a viewer holding it open) is skipped: the next event writes it again.
    private void WriteDashboard()
    {
        if (Dashboard.Replace(_dashboard, Html(), out string? problem) || _dashboardFailed) return;
        _dashboardFailed = true;
        _error.WriteLine($"{DashboardName} not updated: {problem}");
    }

    internal string Html() => Dashboard.Html(new Dashboard.State(
        _mode, _commandLine, _started, DateTimeOffset.Now, _phase, Environment.WorkingSet, _outcome, _failure,
        _cases, _scored, _best));

    private static string OneLine(string text) => text.ReplaceLineEndings(" ");

    internal sealed class CaseLine(string name, string group)
    {
        public string Name { get; } = name;
        public string Group { get; } = group;
        public string Status { get; set; } = "";
        public string Proxy { get; set; } = "";
        public double? Start { get; set; }
        public double? Final { get; set; }
        public string? Note { get; set; }
    }

    internal sealed record Candidate(int Number, string Pass, string Values, double Objective, double MeanDeltaE);
}

/// <summary>
/// <c>dashboard.html</c>: self-contained (no scripts, styles or fonts from elsewhere), legible in light and
/// dark mode, reloading itself every 10 s.
/// </summary>
internal static class Dashboard
{
    internal sealed record State(
        string Mode, string CommandLine, DateTimeOffset Started, DateTimeOffset Updated, string Phase, long WorkingSet,
        string Outcome, string? Failure, IReadOnlyList<Progress.CaseLine> Cases, IReadOnlyList<Progress.Candidate> Scored,
        Progress.Candidate? Best);

    private const string Style = """
        :root { color-scheme: light; --surface: #ffffff; --text: #191919; --muted: #666666; --grid: #e4e4e4;
          --series: #257de0; --bad: #c62828; --rule: #d0d0d0; }
        @media (prefers-color-scheme: dark) {
          :root { color-scheme: dark; --surface: #191919; --text: #efefef; --muted: #9c9c9c; --grid: #333333;
            --series: #338ced; --bad: #ff8a80; --rule: #444444; }
        }
        body { margin: 1.5rem; background: var(--surface); color: var(--text);
          font: 14px/1.45 system-ui, -apple-system, "Segoe UI", sans-serif; }
        h1 { font-size: 1.3rem; margin: 0 0 .5rem; } h2 { font-size: 1.05rem; margin: 1.5rem 0 .5rem; }
        dl { display: grid; grid-template-columns: max-content 1fr; gap: .2rem 1rem; margin: 0; }
        dt { color: var(--muted); } dd { margin: 0; } code { font-size: .92em; word-break: break-all; }
        .failed { color: var(--bad); font-weight: 600; } .finished { font-weight: 600; }
        table { border-collapse: collapse; font-variant-numeric: tabular-nums; }
        th, td { padding: .2rem .7rem; border-bottom: 1px solid var(--rule); text-align: left; }
        td.n { text-align: right; } th { color: var(--muted); font-weight: 600; }
        svg { width: 100%; max-width: 760px; height: auto; display: block; }
        svg text { fill: var(--muted); font-size: 11px; } svg .grid { stroke: var(--grid); stroke-width: 1; }
        svg .line { fill: none; stroke: var(--series); stroke-width: 2; } svg .dot { fill: var(--series); }
        svg .best { fill: none; stroke: var(--text); stroke-width: 2; } svg .label { fill: var(--text); font-weight: 600; }
        """;

    public static string Html(State s)
    {
        var html = new StringBuilder(4096 + 160 * s.Scored.Count + 200 * s.Cases.Count);
        html.Append("<!DOCTYPE html>\n<html lang=\"en\"><head><meta charset=\"utf-8\">")
            .Append("<meta http-equiv=\"refresh\" content=\"10\">")
            .Append("<title>DevelopFit ").Append(E(s.Mode)).Append(" - ").Append(E(s.Outcome)).Append("</title>")
            .Append("<style>").Append(Style).Append("</style></head><body>\n");

        html.Append("<h1>DevelopFit ").Append(E(s.Mode)).Append(": <span class=\"").Append(E(s.Outcome)).Append("\">")
            .Append(E(s.Outcome)).Append("</span></h1>\n");
        if (s.Failure is { } failure) html.Append("<p class=\"failed\">").Append(E(failure)).Append("</p>\n");

        html.Append("<dl>");
        Item(html, "Command", $"<code>DevelopFit {E(s.CommandLine)}</code>");
        Item(html, "Started", E(Time(s.Started)));
        Item(html, "Last update", E(Time(s.Updated)));
        Item(html, "Elapsed", E(Elapsed(s.Updated - s.Started)));
        Item(html, "Phase", E(s.Phase));
        Item(html, "Candidates scored", s.Scored.Count.ToString(CultureInfo.InvariantCulture));
        Item(html, "Working set", E(string.Create(CultureInfo.InvariantCulture, $"{s.WorkingSet / (double)(1L << 30):0.00} GB")));
        Item(html, "Best objective", s.Best is { } best
            ? $"{E(Reports.Number(best.Objective))} (MeanDeltaE {E(Reports.Number(best.MeanDeltaE))}), "
              + $"candidate {best.Number}: <code>{E(best.Values)}</code>"
            : "none yet");
        html.Append("</dl>\n");

        if (s.Scored.Count > 0)
        {
            html.Append("<h2>Objective of each scored candidate</h2>\n");
            Chart(html, s.Scored, s.Best);
        }

        html.Append("<h2>Cases</h2>\n");
        if (s.Cases.Count == 0) html.Append("<p>None prepared yet.</p>\n");
        else
        {
            bool final = s.Cases.Any(c => c.Final is not null);
            html.Append("<table><thead><tr><th>#</th><th>Case</th><th>Group</th><th>Status</th><th>Proxy</th>")
                .Append(final ? "<th>Start MeanDeltaE</th><th>Full-size MeanDeltaE</th>" : "<th>MeanDeltaE</th>")
                .Append("<th>Note</th></tr></thead><tbody>\n");
            for (int i = 0; i < s.Cases.Count; i++)
            {
                var c = s.Cases[i];
                html.Append("<tr><td class=\"n\">").Append(i + 1).Append("</td><td>").Append(E(c.Name)).Append("</td><td>")
                    .Append(E(c.Group)).Append("</td><td>").Append(E(c.Status)).Append("</td><td>").Append(E(c.Proxy))
                    .Append("</td><td class=\"n\">").Append(E(Reports.Number(c.Start))).Append("</td>");
                if (final) html.Append("<td class=\"n\">").Append(E(Reports.Number(c.Final))).Append("</td>");
                html.Append("<td>").Append(E(c.Note ?? "")).Append("</td></tr>\n");
            }

            html.Append("</tbody></table>\n");
        }

        return html.Append("</body></html>\n").ToString();
    }

    /// <summary>
    /// Writes <paramref name="html"/> to a temporary file next to <paramref name="path"/> and moves it over
    /// <paramref name="path"/>, so a reader sees the old file or the new one, never part of one.
    /// </summary>
    /// <returns>False, with the reason, when the file could not be replaced; no temporary file is left.</returns>
    public static bool Replace(string path, string html, out string? problem)
    {
        string temporary = path + ".tmp";
        try
        {
            File.WriteAllText(temporary, html, Reports.Utf8);
            File.Move(temporary, path, overwrite: true);
            problem = null;
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try
            {
                File.Delete(temporary);
            }
            catch (Exception again) when (again is IOException or UnauthorizedAccessException)
            {
                // Left for the next write, which overwrites it.
            }

            problem = ex.Message;
            return false;
        }
    }

    // One series of points in scoring order, joined by a line; the best ringed and labelled. Each point has
    // a tooltip. Candidates refused with +∞ are not drawn, only counted.
    private static void Chart(StringBuilder html, IReadOnlyList<Progress.Candidate> scored, Progress.Candidate? best)
    {
        const double Width = 760, Height = 260, Left = 64, Right = 16, Top = 16, Bottom = 44;
        var finite = scored.Where(c => double.IsFinite(c.Objective)).ToList();
        int refused = scored.Count - finite.Count;
        if (finite.Count == 0)
        {
            html.Append("<p>No finite objective yet (").Append(refused).Append(" refused).</p>\n");
            return;
        }

        double low = finite.Min(c => c.Objective), high = finite.Max(c => c.Objective);
        if (high - low < 1e-12)
        {
            // A flat line: a small band around it, so that it is drawn in the middle.
            double pad = Math.Max(Math.Abs(low) * 1e-3, 1e-6);
            (low, high) = (low - pad, high + pad);
        }

        int n = scored.Count;
        double X(int number) => n == 1 ? Left + (Width - Left - Right) / 2 : Left + (number - 1) * (Width - Left - Right) / (n - 1);
        double Y(double v) => Top + (high - v) * (Height - Top - Bottom) / (high - low);
        static string F(double v) => v.ToString("0.#", CultureInfo.InvariantCulture);

        html.Append("<svg viewBox=\"0 0 ").Append(F(Width)).Append(' ').Append(F(Height))
            .Append("\" role=\"img\" aria-label=\"Objective of each scored candidate, in scoring order\">\n");
        for (int t = 0; t <= 4; t++)
        {
            double v = high - t * (high - low) / 4, y = Y(v);
            html.Append("<line class=\"grid\" x1=\"").Append(F(Left)).Append("\" x2=\"").Append(F(Width - Right))
                .Append("\" y1=\"").Append(F(y)).Append("\" y2=\"").Append(F(y)).Append("\"/>")
                .Append("<text x=\"").Append(F(Left - 6)).Append("\" y=\"").Append(F(y + 4)).Append("\" text-anchor=\"end\">")
                .Append(E(v.ToString("G5", CultureInfo.InvariantCulture))).Append("</text>\n");
        }

        html.Append("<text x=\"").Append(F(Left)).Append("\" y=\"").Append(F(Height - Bottom + 16)).Append("\">1</text>")
            .Append("<text x=\"").Append(F(Width - Right)).Append("\" y=\"").Append(F(Height - Bottom + 16))
            .Append("\" text-anchor=\"end\">").Append(n).Append("</text>")
            .Append("<text x=\"").Append(F((Left + Width - Right) / 2)).Append("\" y=\"").Append(F(Height - 8))
            .Append("\" text-anchor=\"middle\">candidate, in scoring order").Append(refused > 0 ? $" ({refused} refused, not drawn)" : "")
            .Append("</text>")
            .Append("<text transform=\"translate(14 ").Append(F((Top + Height - Bottom) / 2))
            .Append(") rotate(-90)\" text-anchor=\"middle\">objective</text>\n");

        html.Append("<polyline class=\"line\" points=\"");
        foreach (var c in finite) html.Append(F(X(c.Number))).Append(',').Append(F(Y(c.Objective))).Append(' ');
        html.Append("\"/>\n");
        foreach (var c in finite)
        {
            html.Append("<circle class=\"dot\" r=\"4\" cx=\"").Append(F(X(c.Number))).Append("\" cy=\"").Append(F(Y(c.Objective)))
                .Append("\"><title>").Append(c.Number).Append(", ").Append(E(c.Pass)).Append(": ").Append(E(c.Values))
                .Append(" - objective ").Append(E(Reports.Number(c.Objective))).Append("</title></circle>\n");
        }

        if (best is not null && double.IsFinite(best.Objective))
        {
            double x = X(best.Number), y = Y(best.Objective);
            bool right = x < (Left + Width - Right) / 2;
            html.Append("<circle class=\"best\" r=\"8\" cx=\"").Append(F(x)).Append("\" cy=\"").Append(F(y)).Append("\"/>")
                .Append("<text class=\"label\" x=\"").Append(F(right ? x + 12 : x - 12)).Append("\" y=\"").Append(F(Math.Max(y - 10, Top + 10)))
                .Append("\" text-anchor=\"").Append(right ? "start" : "end").Append("\">best ")
                .Append(E(Reports.Number(best.Objective))).Append("</text>\n");
        }

        html.Append("</svg>\n");
    }

    private static void Item(StringBuilder html, string name, string valueHtml) =>
        html.Append("<dt>").Append(E(name)).Append("</dt><dd>").Append(valueHtml).Append("</dd>");

    private static string E(string text) => WebUtility.HtmlEncode(text);

    private static string Time(DateTimeOffset time) => time.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture);

    private static string Elapsed(TimeSpan span) =>
        string.Create(CultureInfo.InvariantCulture, $"{(int)span.TotalHours}:{span.Minutes:00}:{span.Seconds:00}");
}
