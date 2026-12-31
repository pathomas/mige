using System.Globalization;
using Mige.Codecs.Dng.Develop;

namespace Mige.DevelopFit;

/// <summary>The command line is wrong or cannot be carried out: exit code 2.</summary>
internal sealed class UsageException(string message) : Exception(message);

internal enum GpuMode { Auto, On, Off }

/// <summary>What a fit minimises: see <see cref="Runner.DetailObjective"/> for <see cref="Detail"/>.</summary>
internal enum FitObjective { DeltaE, Detail }

/// <summary><c>--sweep Name=from:to:step</c>, expanded to its values.</summary>
internal sealed record Sweep(string Name, IReadOnlyList<double> Values);

/// <summary>The parsed command line. Every name and value in it has been checked.</summary>
internal sealed class RunnerOptions
{
    public const string Usage = """
        usage: DevelopFit <set-folder> --out <folder> [--files <glob>] [--limit N] [--group <name>]
                   [--group-contains <name>] [--exclude-name <text>]... [--sdr-only]
                   [--exclude-setting <crs name>]... [--where Name=value]... [--set Name=value]...
                   [--gpu auto|on|off] [--tune Name=value]... [--look-dir <dir>]...
                   [--sweep Name=from:to:step] [--fit Name[,Name...] [--iterations N] [--objective deltae|detail]]
                   [--proxy F] [--keep-duplicates] [--resume <folder>] [--save-renders] [--strict] [--tone-report]
                   [--linear-negative-exposure] [--recover-highlights] [--compare <folder>] [--memory-budget <GB>]
               DevelopFit export-kit <base.dng>... --out <folder>
               DevelopFit shape <export-kit folder> [--only <text>] [--tune Name=value]...
                   [--sweep Name=value,value,...]
        """;

    private const int DefaultProxy = 4;
    private const int DefaultIterations = 2;
    private const int MaxSweepValues = 1000;

    public string SetFolder { get; private set; } = "";
    public string OutFolder { get; private set; } = "";
    public string? Files { get; private set; }
    public int? Limit { get; private set; }
    public string? Group { get; private set; }
    public string? GroupContains { get; private set; }
    public bool SdrOnly { get; private set; }
    /// <summary><c>--exclude-name</c>: a case whose name contains one of these, in any case, is left out.</summary>
    public List<string> ExcludeNames { get; } = [];
    public List<string> ExcludeSettings { get; } = [];
    /// <summary><c>--where</c>: the values a case's effective settings must all have.</summary>
    public List<(string Name, string Value)> Where { get; } = [];
    /// <summary><c>--set</c>: the settings that win over every file's, by name.</summary>
    public Dictionary<string, string> Overrides { get; } = new(StringComparer.Ordinal);
    public GpuMode Gpu { get; private set; } = GpuMode.Auto;
    public DevelopTuning Tuning { get; private set; } = DevelopTuning.Defaults;
    public List<string> LookDirectories { get; } = [];
    public Sweep? Sweep { get; private set; }
    public IReadOnlyList<string> Fit { get; private set; } = [];
    public int Iterations { get; private set; } = DefaultIterations;
    public int Proxy { get; private set; } = DefaultProxy;
    public FitObjective Objective { get; private set; } = FitObjective.DeltaE;
    public bool SaveRenders { get; private set; }
    /// <summary><c>--keep-duplicates</c>: a sweep or fit scores cases that equal an earlier one at the start values.</summary>
    public bool KeepDuplicates { get; private set; }
    /// <summary><c>--resume</c>: the folder whose <c>scores.csv</c> a fit starts from.</summary>
    public string? Resume { get; private set; }
    public bool Strict { get; private set; }
    /// <summary><c>--tone-report</c>: <c>results.csv</c> gains the <see cref="ToneMetrics"/> columns, and <c>tone.md</c> is written.</summary>
    public bool ToneReport { get; private set; }
    /// <summary><c>--linear-negative-exposure</c>: every case renders with dngSharp's mode of that name.</summary>
    public bool LinearNegativeExposure { get; private set; }
    /// <summary><c>--recover-highlights</c>: every case renders with dngSharp's mode of that name.</summary>
    public bool RecoverHighlights { get; private set; }
    /// <summary><c>--compare</c>: the folder of an earlier run whose <c>results.csv</c> a plain run is compared with.</summary>
    public string? Compare { get; private set; }
    /// <summary><c>--memory-budget</c> in GB (2^30 bytes); null leaves <see cref="RunnerSettings.MemoryBudgetBytes"/>.</summary>
    public double? MemoryBudgetGb { get; private set; }

    /// <exception cref="UsageException">The arguments are not valid.</exception>
    public static RunnerOptions Parse(string[] args)
    {
        var options = new RunnerOptions();
        bool proxy = false, iterations = false, objective = false;
        for (int i = 0; i < args.Length; i++)
        {
            string arg = args[i];
            string Value() => i + 1 < args.Length ? args[++i] : throw new UsageException($"{arg} requires a value");
            switch (arg)
            {
                case "--out": options.OutFolder = Value(); break;
                case "--files": options.Files = Value(); break;
                case "--limit": options.Limit = Positive(arg, Value()); break;
                case "--group": options.Group = Value(); break;
                case "--group-contains": options.GroupContains = Value(); break;
                case "--exclude-name": options.ExcludeNames.Add(Value()); break;
                case "--sdr-only": options.SdrOnly = true; break;
                case "--exclude-setting": options.ExcludeSettings.Add(Value()); break;
                case "--where": options.Where.Add(Assignment(arg, Value())); break;
                case "--set":
                {
                    if (!CameraRawSet.TryParse(Value(), out string name, out string value, out string? problem))
                    {
                        throw new UsageException(problem!);
                    }

                    options.Overrides[name] = value;
                    break;
                }
                case "--gpu":
                    options.Gpu = Value().ToLowerInvariant() switch
                    {
                        "auto" => GpuMode.Auto,
                        "on" => GpuMode.On,
                        "off" => GpuMode.Off,
                        var mode => throw new UsageException($"unknown --gpu mode '{mode}' (expected auto, on or off)"),
                    };
                    break;
                case "--tune":
                {
                    var (name, text) = Assignment(arg, Value());
                    var parameter = Known(name);
                    options.Tuning = options.Tuning.With(name, InRange(parameter, Number(arg, text)));
                    break;
                }
                case "--look-dir":
                {
                    string dir = Value();
                    if (!Directory.Exists(dir)) throw new UsageException($"look directory not found: {dir}");
                    options.LookDirectories.Add(dir);
                    break;
                }
                case "--sweep":
                    if (options.Sweep is not null) throw new UsageException("only one --sweep is allowed");
                    options.Sweep = ParseSweep(Value());
                    break;
                case "--fit":
                    options.Fit = Value().Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                        .Select(n => Known(n).Name).Distinct().ToList();
                    if (options.Fit.Count == 0) throw new UsageException("--fit requires at least one name");
                    break;
                case "--iterations": options.Iterations = Positive(arg, Value()); iterations = true; break;
                case "--proxy": options.Proxy = Positive(arg, Value()); proxy = true; break;
                case "--objective":
                    options.Objective = Value().ToLowerInvariant() switch
                    {
                        "deltae" => FitObjective.DeltaE,
                        "detail" => FitObjective.Detail,
                        var name => throw new UsageException($"unknown --objective '{name}' (expected one of: deltae, detail)"),
                    };
                    objective = true;
                    break;
                case "--save-renders": options.SaveRenders = true; break;
                case "--keep-duplicates": options.KeepDuplicates = true; break;
                case "--resume": options.Resume = Value(); break;
                case "--strict": options.Strict = true; break;
                case "--tone-report": options.ToneReport = true; break;
                case "--linear-negative-exposure": options.LinearNegativeExposure = true; break;
                case "--recover-highlights": options.RecoverHighlights = true; break;
                case "--compare": options.Compare = Value(); break;
                case "--memory-budget":
                {
                    double gigabytes = Number(arg, Value());
                    options.MemoryBudgetGb = gigabytes > 0
                        ? gigabytes
                        : throw new UsageException($"{arg} expects a positive number, got '{args[i]}'");
                    break;
                }
                default:
                    if (arg.StartsWith('-')) throw new UsageException($"unknown option '{arg}'");
                    if (options.SetFolder.Length > 0) throw new UsageException($"unexpected argument '{arg}'");
                    options.SetFolder = arg;
                    break;
            }
        }

        if (options.SetFolder.Length == 0) throw new UsageException("a set folder is required");
        if (options.OutFolder.Length == 0) throw new UsageException("--out <folder> is required");
        if (options.Sweep is not null && options.Fit.Count > 0) throw new UsageException("--sweep and --fit cannot be combined");
        if (proxy && options.Sweep is null && options.Fit.Count == 0) throw new UsageException("--proxy needs --sweep or --fit");
        if (iterations && options.Fit.Count == 0) throw new UsageException("--iterations needs --fit");
        if (objective && options.Fit.Count == 0) throw new UsageException("--objective needs --fit");
        if (options.KeepDuplicates && options.Sweep is null && options.Fit.Count == 0)
        {
            throw new UsageException("--keep-duplicates needs --sweep or --fit");
        }

        if (options.Resume is not null && options.Fit.Count == 0) throw new UsageException("--resume needs --fit");
        // A fit's renders are proxies of changing candidates, so their tone figures would mislead.
        if (options.ToneReport && options.Fit.Count > 0) throw new UsageException("--tone-report: only a plain run or a sweep can report tone");
        if (options.SaveRenders && options.Sweep is not null) throw new UsageException("--save-renders cannot be used with --sweep");
        if (options.Compare is { } compare)
        {
            if (options.Sweep is not null || options.Fit.Count > 0) throw new UsageException("--compare: only a plain run can be compared");
            if (!File.Exists(Path.Combine(compare, "results.csv"))) throw new UsageException($"--compare: no results.csv in {compare}");
        }

        return options;
    }

    private static TuningParameter Known(string name) =>
        DevelopTuning.Known.FirstOrDefault(p => p.Name == name)
        ?? throw new UsageException($"unknown tuning name '{name}'; known names: {string.Join(", ", DevelopTuning.Known.Select(p => p.Name))}");

    private static double InRange(TuningParameter p, double value) =>
        value >= p.Min && value <= p.Max
            ? value
            : throw new UsageException(string.Create(CultureInfo.InvariantCulture, $"{p.Name} must be between {p.Min} and {p.Max}, got {value}"));

    private static (string Name, string Value) Assignment(string option, string text)
    {
        int eq = text.IndexOf('=');
        return eq > 0 ? (text[..eq], text[(eq + 1)..]) : throw new UsageException($"{option} expects Name=..., got '{text}'");
    }

    private static double Number(string option, string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value)
            ? value
            : throw new UsageException($"{option} expects a number, got '{text}'");

    private static int Positive(string option, string text) =>
        int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int value) && value > 0
            ? value
            : throw new UsageException($"{option} expects a positive whole number, got '{text}'");

    private static Sweep ParseSweep(string text)
    {
        var (name, range) = Assignment("--sweep", text);
        var parameter = Known(name);
        string[] parts = range.Split(':');
        if (parts.Length != 3) throw new UsageException($"--sweep expects Name=from:to:step, got '{text}'");

        double from = InRange(parameter, Number("--sweep", parts[0]));
        double to = InRange(parameter, Number("--sweep", parts[1]));
        double step = Number("--sweep", parts[2]);
        if (step <= 0 || to < from) throw new UsageException($"--sweep needs from <= to and a step above 0, got '{text}'");

        double count = Math.Floor((to - from) / step + 1e-9) + 1;
        if (count > MaxSweepValues) throw new UsageException($"--sweep has more than {MaxSweepValues} values");

        // Rounded so that -1 + 3 * 0.1 reads -0.7; clamped because rounding must not leave the range.
        var values = Enumerable.Range(0, (int)count)
            .Select(i => Math.Clamp(Math.Round(from + i * step, 10), parameter.Min, parameter.Max))
            .ToList();
        return new Sweep(name, values);
    }
}
