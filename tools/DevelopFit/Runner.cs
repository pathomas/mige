using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using System.Text;
using DngSharp.Dng.Sdk.Gpu;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.Pixels;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Common;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;

namespace Mige.DevelopFit;

/// <summary>Limits of a run that have no command-line option; tests lower them.</summary>
public sealed record RunnerSettings
{
    /// <summary>
    /// The largest mean ΔE2000 between a proxy's render and the downscaled full render (both with no
    /// tuning) for which a sweep or fit uses the proxy. Ordinary files measure up to about 0.65 at a
    /// factor of 8; a proxy that goes wrong (hard-edged masks) measures several units. Outside a detail run
    /// (<see cref="Runner.ProxiesSharpen"/>) the proxy renders without sharpening and the full render with it:
    /// the box average all but cancels sharpening, which a sharpened proxy would keep.
    /// </summary>
    public const double DefaultProxyErrorLimit = 1.0;

    public double ProxyErrorLimit { get; init; } = DefaultProxyErrorLimit;

    /// <summary>
    /// The most prepared data a sweep or fit holds in memory: for each case kept, the bytes of its negative's
    /// Stage 3 image and masks and of its decoded reference (<see cref="Runner.HeldBytes"/>), or for a streamed
    /// case its JPEG's bytes (<see cref="StreamFullSize"/>).
    /// </summary>
    public long MemoryBudgetBytes { get; init; } = 8L << 30;

    /// <summary>
    /// True to hold a case kept at full size (a proxy fallback, or every case at <c>--proxy 1</c>) as its JPEG's
    /// bytes alone, and to prepare and decode it again for each render; its budget is those bytes. False holds it
    /// whole, as a proxy is held. A test seam: the scores are the same either way.
    /// </summary>
    internal bool StreamFullSize { get; init; } = true;

    /// <summary>
    /// True to hold a proxy's Stage 3 image as <see cref="Half"/> samples, expanded into one reused Float32 image
    /// before each render; a proxy with a sample that Half cannot hold keeps Float32. False holds every proxy's
    /// Stage 3 as Float32. A test seam: the scores move by tiny amounts.
    /// </summary>
    internal bool HalfProxyStage3 { get; init; } = true;

    /// <summary>
    /// Called with a case's name before a sweep or a fit renders it to score a value or a candidate. A test throws
    /// from it to make a case that was prepared fail to render, which no input file can do.
    /// </summary>
    internal Action<string>? BeforeEvaluate { get; init; }

    /// <summary>
    /// The tuning registry as the identity of <c>scores.csv</c> records it. A test changes it to stand in for code
    /// whose defaults or ranges changed between a fit and its <c>--resume</c>; the render always uses
    /// <see cref="DevelopTuning.Known"/>.
    /// </summary>
    internal IReadOnlyList<TuningParameter> IdentityTuning { get; init; } = DevelopTuning.Known;
}

/// <summary>The DevelopFit command: a plain run, a sweep or a fit over a reference folder.</summary>
public static class Runner
{
    /// <returns>0 when done (failures are listed), 1 for a failed case with <c>--strict</c>, 2 for a usage error.</returns>
    public static int Run(string[] args, TextWriter output, TextWriter error, RunnerSettings? settings = null)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        try
        {
            var options = RunnerOptions.Parse(args);
            // Read before anything is written: the folder may be --out itself.
            var baseline = options.Compare is { } folder ? CompareReport.ReadResults(folder) : null;
            var cases = Select(options, output);
            using var gpu = OpenGpu(options.Gpu, error);
            var session = new Session(args, options, Limits(options, settings ?? new RunnerSettings()), cases, baseline, gpu, output, error);
            return session.Run();
        }
        catch (UsageException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            error.WriteLine(RunnerOptions.Usage);
            return 2;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The set or the output folder; a problem with one case is a row, not this.
            error.WriteLine($"error: {ex.Message}");
            return 2;
        }
    }

    // The settings of the run, with the limits the command line gives.
    internal static RunnerSettings Limits(RunnerOptions options, RunnerSettings settings) =>
        options.MemoryBudgetGb is { } gigabytes
            ? settings with { MemoryBudgetBytes = (long)(gigabytes * (1L << 30)) }
            : settings;

    /// <summary>The most mean ΔE2000 a detail fit may give up against its starting values.</summary>
    private const double DetailDeltaEAllowance = 0.05;

    /// <summary>
    /// The objective of <c>--objective detail</c>: the mean of <c>|ln DetailRatio|</c> over the rows with a
    /// finite, positive ratio. +∞ when the rows' mean ΔE2000 exceeds <paramref name="startMeanDeltaE"/> by
    /// more than 0.05, so that detail is not bought with colour or tone, and when no row has a ratio.
    /// </summary>
    public static double DetailObjective(IReadOnlyList<ImageComparison> rows, double startMeanDeltaE)
    {
        ArgumentNullException.ThrowIfNull(rows);
        if (Aggregate.Of(rows).MeanDeltaE > startMeanDeltaE + DetailDeltaEAllowance) return double.PositiveInfinity;

        return rows.Select(r => r.DetailRatio)
            .Where(r => double.IsFinite(r) && r > 0)
            .Select(r => Math.Abs(Math.Log(r)))
            .DefaultIfEmpty(double.PositiveInfinity)
            .Average();
    }

    private static GpuDngRenderBackend? OpenGpu(GpuMode mode, TextWriter error)
    {
        if (mode == GpuMode.Off) return null;
        var gpu = new GpuDngRenderBackend(GpuBackend.Auto, error.WriteLine);
        if (mode == GpuMode.On && !gpu.IsAvailable)
        {
            gpu.Dispose();
            throw new UsageException("--gpu on: no usable GPU device");
        }

        return gpu;
    }

    private static IReadOnlyList<ReferenceCase> Select(RunnerOptions options, TextWriter output)
    {
        if (!Directory.Exists(options.SetFolder)) throw new UsageException($"set folder not found: {options.SetFolder}");
        if (IsInside(options.OutFolder, options.SetFolder))
        {
            throw new UsageException("--out must not be inside the set folder");
        }

        var cases = ReferenceSet.Scan(options.SetFolder, options.Files);
        if (cases.Count == 0) throw new UsageException("no DNG files to run");

        if (options.Group is { } group)
        {
            var groups = cases.Select(c => c.Group).Distinct().Order(StringComparer.Ordinal).ToList();
            cases = cases.Where(c => c.Group == group).ToList();
            if (cases.Count == 0) throw new UsageException($"no case in group '{group}'; groups here: {string.Join(", ", groups)}");
        }

        if (options.GroupContains is { } part)
        {
            var groups = cases.Select(c => c.Group).Distinct().Order(StringComparer.Ordinal).ToList();
            cases = cases.Where(c => c.Group.Split('+').Contains(part)).ToList();
            if (cases.Count == 0) throw new UsageException($"no case in a group with '{part}'; groups here: {string.Join(", ", groups)}");
        }

        if (options.ExcludeNames.Count > 0)
        {
            int before = cases.Count;
            cases = cases.Where(c => !options.ExcludeNames.Any(text => c.Name.Contains(text, StringComparison.OrdinalIgnoreCase))).ToList();
            output.WriteLine($"--exclude-name left out {before - cases.Count} of {before} cases");
            if (cases.Count == 0) throw new UsageException("--exclude-name left no case");
        }

        if (options.ExcludeSettings.Count > 0)
        {
            int before = cases.Count;
            cases = cases.Where(c =>
            {
                var settings = ReferenceSet.Settings(c.DngPath, _ => { });
                return !options.ExcludeSettings.Any(name => CameraRawDefaults.IsActive(settings, name));
            }).ToList();
            output.WriteLine($"--exclude-setting left out {before - cases.Count} of {before} cases");
            if (cases.Count == 0) throw new UsageException("--exclude-setting left no case");
        }

        if (options.Where.Count > 0)
        {
            int before = cases.Count;
            cases = cases.Where(c => Matches(c, options)).ToList();
            output.WriteLine($"--where left out {before - cases.Count} of {before} cases");
            if (cases.Count == 0) throw new UsageException("--where left no case");
        }

        // The last filter: it prepares every file the others kept.
        if (options.SdrOnly)
        {
            int before = cases.Count;
            var render = RenderOptions(options, options.Tuning);
            cases = cases.Where(c => !IsHdr(c, render)).ToList();
            output.WriteLine($"--sdr-only left out {before - cases.Count} of {before} cases");
            if (cases.Count == 0) throw new UsageException("--sdr-only left no case");
        }

        return options.Limit is { } limit ? Spread(cases, limit) : cases;
    }

    // Matched as white-balance names are: trimmed, in any case.
    private static bool Matches(ReferenceCase item, RunnerOptions options)
    {
        var settings = ReferenceSet.Settings(item.DngPath, _ => { }).With(options.Overrides);
        return options.Where.All(w =>
            string.Equals(settings.GetString(w.Name)?.Trim(), w.Value.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    // A file that cannot be prepared or planned is not known to be HDR: it stays, and fails as a row.
    private static bool IsHdr(ReferenceCase item, DngDecodeOptions render)
    {
        try
        {
            var (negative, settings) = Load(item, render);
            var plan = DevelopRenderer.Plan(negative, settings, render);
            return DngRenderer.IsHdrOutput(plan.Negative, plan.Settings);
        }
        catch (Exception ex) when (IsCaseFailure(ex))
        {
            return false;
        }
    }

    internal static DngDecodeOptions RenderOptions(RunnerOptions options, DevelopTuning tuning)
    {
        IReadOnlyList<string> looks = options.LookDirectories.Count > 0
            ? [.. options.LookDirectories, .. XmpLook.DefaultSearchDirectories]
            : [];
        return new(ApplyXmpDevelop: true, Overrides: options.Overrides.Count > 0 ? options.Overrides : null,
            LookDirectories: looks.Count > 0 ? looks : null, Tuning: tuning,
            LinearNegativeExposure: options.LinearNegativeExposure, RecoverHighlights: options.RecoverHighlights);
    }

    // The negative and the settings the decoder would use for the case, the --set overrides on top.
    private static (PreparedNegative, DevelopSettings) Load(ReferenceCase item, DngDecodeOptions render)
    {
        var negative = PrepareNegative(item.DngPath);
        // The sidecar notes are already on the case.
        var settings = XmpSidecar.ReadSettings(item.DngPath, negative.Xmp, _ => { });
        return (negative, render.Overrides is { } overrides ? settings.With(overrides) : settings);
    }

    private static PreparedNegative PrepareNegative(string path)
    {
        using var stream = File.OpenRead(path);
        return DngDevelop.Prepare(stream);
    }

    /// <summary>
    /// True when the proxies of a run keep sharpening: a run that sweeps or fits a <c>Detail.*</c> coefficient, or
    /// fits for the detail objective. Other runs render their proxies with <c>Sharpness</c> 0, since a proxy is a box
    /// average of the full image and the average all but cancels sharpening.
    /// </summary>
    internal static bool ProxiesSharpen(RunnerOptions options) =>
        options.Objective == FitObjective.Detail
        || options.Fit.Any(IsDetail)
        || (options.Sweep is { } sweep && IsDetail(sweep.Name));

    private static bool IsDetail(string name) => name.StartsWith("Detail.", StringComparison.Ordinal);

    internal static long ImageBytes(SimpleImage image) =>
        (long)image.Bounds.W * image.Bounds.H * image.Planes * image.Buffer.PixelSize;

    // What a case held for a sweep or fit keeps in memory.
    /// <summary>
    /// The held bytes of a case that counts the negative's own Stage 3. A Half proxy's negative holds only a 1x1
    /// placeholder, so its caller must use the overload that takes the Half samples.
    /// </summary>
    internal static long HeldBytes(PreparedNegative negative, DecodedImage reference) => HeldBytes(negative, reference, null);

    // As above, with the Stage 3 held as stage3Half (2 bytes a sample) in place of the negative's placeholder.
    internal static long HeldBytes(PreparedNegative negative, DecodedImage reference, Half[]? stage3Half)
    {
        long stage3 = stage3Half is null ? ImageBytes(negative.Stage3) : (long)stage3Half.Length * 2;
        long bytes = stage3 + reference.Pixels.Length;
        if (negative.Mask is { } mask) bytes += ImageBytes(mask);
        foreach (var semantic in negative.SemanticMasks) bytes += ImageBytes(semantic.Image);
        return bytes;
    }

    // Returns the memory of dropped negatives and renders to the system; the large object heap holds most of it.
    internal static void Compact()
    {
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(2, GCCollectionMode.Aggressive, blocking: true, compacting: true);
    }

    // Anything a file can cause. Running out of memory and cancellation are not the file's fault.
    private static bool IsCaseFailure(Exception ex) => ex is not (OperationCanceledException or OutOfMemoryException);

    // Up to `limit` cases of each group, evenly spaced over the group's ordinal list.
    private static List<ReferenceCase> Spread(IReadOnlyList<ReferenceCase> cases, int limit) =>
        cases.GroupBy(c => c.Group)
            .SelectMany(group =>
            {
                var members = group.ToList();
                return members.Count <= limit
                    ? members
                    : Enumerable.Range(0, limit).Select(i => members[(int)((long)i * members.Count / limit)]);
            })
            .OrderBy(c => c.Name, StringComparer.Ordinal)
            .ToList();

    private static bool SameFolder(string a, string b)
    {
        static string Normal(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p));
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return string.Equals(Normal(a), Normal(b), comparison);
    }

    private static bool IsInside(string path, string folder)
    {
        static string Normal(string p) => Path.TrimEndingDirectorySeparator(Path.GetFullPath(p)) + Path.DirectorySeparatorChar;
        var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        return Normal(path).StartsWith(Normal(folder), comparison);
    }

    // The search assumes one minimum in [Min, Max] and narrows to 1% of the range.
    internal static (double Value, double Objective) GoldenSection(TuningParameter parameter, Func<double, double> objective)
    {
        double ratio = (Math.Sqrt(5) - 1) / 2;
        double low = parameter.Min, high = parameter.Max, tolerance = 0.01 * (high - low);
        (double Value, double Objective) best = (double.NaN, double.PositiveInfinity);

        // Six significant digits, so that the printed value is the value used.
        double Try(double x)
        {
            double value = double.Parse(x.ToString("G6", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
            value = Math.Clamp(value, parameter.Min, parameter.Max);
            double result = objective(value);
            if (result < best.Objective) best = (value, result);
            return result;
        }

        double a = high - ratio * (high - low), b = low + ratio * (high - low);
        double atA = Try(a), atB = Try(b);
        while (high - low > tolerance)
        {
            if (atA <= atB)
            {
                (high, b, atB) = (b, a, atA);
                a = high - ratio * (high - low);
                atA = Try(a);
            }
            else
            {
                (low, a, atA) = (a, b, atB);
                b = low + ratio * (high - low);
                atB = Try(b);
            }
        }

        return best;
    }

    /// <summary>
    /// Coordinate descent from <paramref name="start"/>: each pass runs <see cref="GoldenSection"/> on one
    /// parameter after the other, and a value moves only on a strict gain. <paramref name="onPass"/> gets
    /// the start as pass 0, then each pass, with the values and the objective reached.
    /// </summary>
    internal static (double[] Values, double Objective) Descend(
        IReadOnlyList<TuningParameter> parameters, IReadOnlyList<double> start, int passes,
        Func<double[], double> objective, Action<int, double[], double> onPass)
    {
        double[] values = [.. start];
        double best = objective(values);
        onPass(0, values, best);
        for (int pass = 1; pass <= passes; pass++)
        {
            for (int i = 0; i < parameters.Count; i++)
            {
                var (value, result) = GoldenSection(parameters[i], v =>
                {
                    double[] candidate = [.. values];
                    candidate[i] = v;
                    return objective(candidate);
                });
                // Only a strict gain moves a value, so a coefficient without effect keeps what it had.
                if (result < best)
                {
                    best = result;
                    values[i] = value;
                }
            }

            onPass(pass, values, best);
        }

        return (values, best);
    }

    /// <summary>
    /// A case held for a sweep or fit: its proxy (or full negative) and the reference of the same size. A streamed
    /// case (<see cref="RunnerSettings.StreamFullSize"/>) has neither, only <see cref="ReferenceJpeg"/>.
    /// </summary>
    /// <param name="Settings">For a proxy: without the crop (see <paramref name="Crop"/>) and, when <see cref="Unsharpened"/>, with <c>Sharpness</c> 0.</param>
    /// <param name="Crop">What to keep of the render, in its pixels, or null for all of it.</param>
    private sealed record Prepared(
        ReferenceCase Case, PreparedNegative? Negative, DevelopSettings Settings, DecodedImage? Reference, PixelArea? Crop)
    {
        /// <summary>True when the crop was taken out of <see cref="Settings"/>, to be cut from the render.</summary>
        public bool Uncropped { get; init; }

        /// <summary>True when <see cref="Settings"/> have <c>Sharpness</c> 0: a proxy outside a detail run.</summary>
        public bool Unsharpened { get; init; }

        /// <summary>The bytes of a streamed case's reference JPEG; null for a case held whole.</summary>
        public byte[]? ReferenceJpeg { get; init; }

        /// <summary>
        /// A proxy's Stage 3 samples as Half (<see cref="RunnerSettings.HalfProxyStage3"/>), or null. When set,
        /// <see cref="Negative"/>'s Stage 3 is a 1x1 placeholder with the same planes, never rendered, and the
        /// image has <see cref="Stage3Bounds"/>.
        /// </summary>
        public Half[]? Stage3Half { get; init; }

        /// <summary>The bounds of the Stage 3 image that <see cref="Stage3Half"/> holds.</summary>
        public DngRect Stage3Bounds { get; init; }
    }

    private readonly record struct PixelArea(int Left, int Top, int Right, int Bottom);

    private sealed class Session(
        string[] args, RunnerOptions options, RunnerSettings limits, IReadOnlyList<ReferenceCase> cases,
        Dictionary<string, double>? baseline, GpuDngRenderBackend? gpu, TextWriter output, TextWriter error)
    {
        private readonly HashSet<string> _renderNotes = new(StringComparer.Ordinal);
        private Progress _progress = null!;

        // The Float32 image a Half Stage 3 is expanded into before a render: the most recent size, reused while the
        // cases rendered one after another have that size.
        private SimpleImage? _expanded;

        private string Out(string file) => Path.Combine(options.OutFolder, file);

        public int Run()
        {
            // A fit's refusals (--resume, scores already in --out) come before any file is written, so that a refused
            // run leaves progress.log and dashboard.html of an earlier one as they were.
            var scores = options.Fit.Count > 0 ? OpenScores() : null;
            Directory.CreateDirectory(options.OutFolder);
            string mode = options.Sweep is { } swept ? $"sweep {swept.Name}"
                : options.Fit.Count > 0 ? $"fit {string.Join(", ", options.Fit)} ({options.Objective.ToString().ToLowerInvariant()})"
                : "run";
            using var progress = _progress = new Progress(options.OutFolder, mode, Reports.CommandLine(args), error);
            try
            {
                var orphans = ReferenceSet.Orphans(options.SetFolder);

                if (options.Sweep is { } sweep) return RunSweep(sweep, orphans);
                if (scores is not null) return RunFit(scores, orphans);

                var rows = RunFullSize(options.Tuning, proxies: null);
                if (options.ToneReport)
                {
                    WriteToneReport("Tone metrics of the full-size renders.",
                        rows.Where(r => r.Aggregated && r.Tone is not null).Select(r => ToneRowOf(r.Case, r.Metrics!, r.Tone!, r.Hdr == true)));
                }

                if (baseline is not null) WriteComparison(baseline, rows);

                return Finish(rows, orphans, proxy: null);
            }
            catch (Exception ex)
            {
                // Recording the failure can itself fail (out of memory, I/O): the caller must still get this exception.
                try
                {
                    progress.Failed(ex.Message);
                }
                catch (Exception)
                {
                    // The original is rethrown below.
                }

                throw;
            }
        }

        private int Finish(IReadOnlyList<ResultRow> rows, IReadOnlyList<string> orphans, int? proxy)
        {
            Reports.WriteSummary(Out("summary.md"), args, rows, orphans, proxy);

            var all = Aggregate.Of(rows.Where(r => r.Aggregated).Select(r => r.Metrics!).ToList());
            int failed = rows.Count(r => r.Status == "Failed");
            output.WriteLine(
                $"cases {rows.Count}, compared {rows.Count(r => r.Status == "Compared")}, skipped {rows.Count(r => r.Status == "Skipped")}, "
                + $"failed {failed}, excluded {rows.Count(r => r.Case.ExcludeReason is not null)}");
            output.WriteLine(
                $"all ({all.Files} files): MeanDeltaE {Reports.Number(all.MeanDeltaE)}, P99DeltaE {Reports.Number(all.P99DeltaE)}, "
                + $"MeanAbs {Reports.Number(all.MeanAbs)}, DetailRatio {Reports.Number(all.DetailRatio)}");
            output.WriteLine($"reports in {Path.GetFullPath(options.OutFolder)}");
            _progress.Finished($"cases {rows.Count}, failed {failed}, all ({all.Files} files) MeanDeltaE {Reports.Number(all.MeanDeltaE)}");
            return options.Strict && failed > 0 ? 1 : 0;
        }

        // Every selected case at full size, one row each in results.csv.
        // duplicates: the cases a fit left out, by name, with the case each duplicates; rendered, but excluded from the means.
        private List<ResultRow> RunFullSize(
            DevelopTuning tuning, IReadOnlyDictionary<string, string>? proxies, IReadOnlyDictionary<string, string>? duplicates = null)
        {
            var render = Options(tuning);
            if (options.SaveRenders) Directory.CreateDirectory(Out("renders"));

            var rows = new List<ResultRow>();
            using var csv = Reports.CreateCsv(Out("results.csv"), ResultsHeader);
            foreach (var listed in cases)
            {
                var item = duplicates?.GetValueOrDefault(listed.Name) is { } of ? listed with { ExcludeReason = $"duplicate of {of}" } : listed;
                ResultRow row;
                try
                {
                    var (negative, settings) = Load(item, render);
                    var image = Render(item, negative, settings, render);
                    if (options.SaveRenders)
                    {
                        File.WriteAllBytes(Out(Path.Combine("renders", item.Name + ".png")),
                            new PngImageEncoder().Encode(image, new EncodeOptions()));
                    }

                    row = Planned(new ResultRow(item, "NoReference") { Width = image.Width, Height = image.Height }, negative, settings, render);
                    if (item.JpegPath is { } jpeg)
                    {
                        var reference = ColorMetrics.LoadJpeg(jpeg, out string colorSpace);
                        var metrics = ColorMetrics.Compare(image, reference);
                        row = Compared(row, metrics) with { RefColorSpace = colorSpace };
                        if (options.ToneReport && metrics.Status == "Compared") row = row with { Tone = ToneMetrics.Compare(image, reference) };
                    }
                }
                catch (Exception ex) when (IsCaseFailure(ex))
                {
                    row = Failed(item, ex);
                }

                row = row with { Proxy = proxies?.GetValueOrDefault(item.Name) ?? "" };
                Add(rows, csv, row, tuning, "rendered");
            }

            return rows;
        }

        // Prepares what a sweep or fit renders over and over, and measures each case at the starting
        // values. With csv, writes one row per case.
        private (List<Prepared> Prepared, List<ResultRow> Rows) PrepareProxies(StreamWriter? csv)
        {
            var baseline = Options(DevelopTuning.Defaults);
            var start = Options(options.Tuning);
            var prepared = new List<Prepared>();
            var rows = new List<ResultRow>();
            long bytes = 0;

            foreach (var item in cases)
            {
                ResultRow row;
                if (item.ExcludeReason is not null) row = new ResultRow(item, "Excluded");
                else if (item.JpegPath is null) row = new ResultRow(item, "NoReference");
                else
                {
                    try
                    {
                        (row, var held, long size) = PrepareCase(item, item.JpegPath, baseline, start);
                        if (held is not null)
                        {
                            bytes += size;
                            if (bytes > limits.MemoryBudgetBytes)
                            {
                                throw new UsageException(string.Create(CultureInfo.InvariantCulture,
                                    $"the prepared cases need more than {limits.MemoryBudgetBytes / (double)(1L << 30):0.#} GB " +
                                    $"(reached at case {rows.Count + 1} of {cases.Count}); " +
                                    $"use --limit, a larger --proxy or --memory-budget"));
                            }

                            prepared.Add(held);
                        }
                    }
                    catch (Exception ex) when (IsCaseFailure(ex) && ex is not UsageException)
                    {
                        row = Failed(item, ex);
                    }
                }

                Add(rows, csv, row, options.Tuning, "prepared");
            }

            Compact(); // preparing leaves the full-size negatives and renders behind
            return (prepared, rows);
        }

        // One case of PrepareProxies: its row, what to hold (null when it is not compared) and the bytes that holds.
        // A method of its own, so that nothing roots the full negative, reference and render once it returns.
        private (ResultRow Row, Prepared? Held, long Bytes) PrepareCase(
            ReferenceCase item, string jpegPath, DngDecodeOptions baseline, DngDecodeOptions start)
        {
            var (negative, settings) = Load(item, baseline);
            byte[] jpeg = File.ReadAllBytes(jpegPath);
            var reference = ColorMetrics.DecodeJpeg(jpeg, Path.GetFileName(jpegPath), out string colorSpace);
            var full = Render(item, negative, settings, baseline);
            var row = Planned(new ResultRow(item, "Skipped") { RefColorSpace = colorSpace }, negative, settings, start);

            var atFullSize = ColorMetrics.Compare(full, reference);
            if (atFullSize.Status != "Compared") return (Compared(row with { Width = full.Width, Height = full.Height }, atFullSize), null, 0);

            var (held, decision) = ChooseProxy(item, negative, settings, reference, full, baseline);
            var (image, heldReference) = RenderHeld(held, start);
            var metrics = ColorMetrics.Compare(image, heldReference);
            row = Compared(row, metrics) with { Proxy = decision };
            if (metrics.Status != "Compared") return (row, null, 0);

            if (options.ToneReport) row = row with { Tone = ToneMetrics.Compare(image, heldReference) };
            // A full-size case is prepared again for each render; Prepare is deterministic, so it scores the same.
            return ReferenceEquals(held.Negative, negative) && limits.StreamFullSize
                ? (row, new Prepared(item, null, settings, null, null) { ReferenceJpeg = jpeg }, jpeg.Length)
                : (row, held, HeldBytes(held.Negative!, held.Reference!, held.Stage3Half));
        }

        // What to hold for a case: its proxy, when that renders close enough to the downscaled full
        // render; else the full negative.
        private (Prepared Held, string Decision) ChooseProxy(
            ReferenceCase item, PreparedNegative negative, DevelopSettings settings,
            DecodedImage reference, DecodedImage full, DngDecodeOptions baseline)
        {
            var fullSize = new Prepared(item, negative, settings, reference, Crop: null);
            int factor = options.Proxy;
            if (factor == 1) return (fullSize, "exact");
            if (ProxyNegative.Unsupported(negative, factor) is { } reason) return (fullSize, $"full:{reason}");

            try
            {
                // A crop rounded at proxy size would start up to half a proxy pixel away from the full
                // one. So the proxy is rendered uncropped, and keeps the proxy pixels that lie wholly
                // inside the full-size crop; the references are averaged over the same pixels.
                int width = (int)negative.Stage3.Bounds.W, height = (int)negative.Stage3.Bounds.H;
                if (negative.Orientation is >= 5 and <= 8) (width, height) = (height, width); // turned upright
                var (x0, y0, x1, y1) = (0, 0, width, height);
                // Outside a detail run a proxy renders without sharpening (see ProxiesSharpen); the check below
                // still compares it with the downscaled sharpened full render.
                bool unsharpened = !ProxiesSharpen(options);
                var uncropped = unsharpened ? settings.With(new Dictionary<string, string> { ["Sharpness"] = "0" }) : settings;
                var crop = DevelopRenderer.Plan(negative, settings, baseline).PostSteps.OfType<CropStep>().SingleOrDefault();
                // Cutting the proxy straight would drop the angle.
                if (crop is { AngleDegrees: not 0 }) return (fullSize, "full:angled crop");
                if (crop is not null)
                {
                    var rect = crop.PixelRect(width, height);
                    // A crop smaller than a pixel is ignored, as CropStep ignores it.
                    if (rect.X1 > rect.X0 && rect.Y1 > rect.Y0) (x0, y0, x1, y1) = rect;
                    uncropped = uncropped.With(new Dictionary<string, string> { ["HasCrop"] = "False" });
                }

                var area = new PixelArea((x0 + factor - 1) / factor, (y0 + factor - 1) / factor, x1 / factor, y1 / factor);
                if (area.Right <= area.Left || area.Bottom <= area.Top) return (fullSize, "full:the crop is smaller than a proxy pixel");

                int offsetX = area.Left * factor - x0, offsetY = area.Top * factor - y0;
                var proxy = new Prepared(item, ProxyNegative.Downscale(negative, factor), uncropped,
                    ProxyNegative.DownscaleReference(reference, factor, offsetX, offsetY), area)
                {
                    Uncropped = crop is not null,
                    Unsharpened = unsharpened,
                };
                // Before the check, so that it renders what is held.
                if (limits.HalfProxyStage3) proxy = WithHalfStage3(proxy);
                var check = ColorMetrics.Compare(RenderHeld(proxy, baseline).Image, ProxyNegative.DownscaleReference(full, factor, offsetX, offsetY));
                if (check.Status != "Compared") return (fullSize, $"full:proxy {check.Reason}");

                // Written so that NaN (nothing left to compare) fails too.
                return check.MeanDeltaE <= limits.ProxyErrorLimit
                    ? (proxy, "exact")
                    : (fullSize, string.Create(CultureInfo.InvariantCulture,
                        $"full:proxy mean dE {check.MeanDeltaE:0.###} > {limits.ProxyErrorLimit:0.###}"));
            }
            catch (Exception ex) when (IsCaseFailure(ex))
            {
                return (fullSize, $"full:proxy render failed: {ex.Message}");
            }
        }

        // The proxy holding its Stage 3 as Half, or the proxy itself when a sample is beyond Half's range or NaN.
        private static Prepared WithHalfStage3(Prepared proxy)
        {
            SimpleImage stage3 = proxy.Negative!.Stage3;
            if (ProxyNegative.ToHalf(stage3) is not { } samples) return proxy;

            var placeholder = new SimpleImage(new DngRect(0, 0, 1, 1), stage3.Planes, PixelType.Float32);
            return proxy with { Negative = proxy.Negative.WithStage3(placeholder), Stage3Half = samples, Stage3Bounds = stage3.Bounds };
        }

        // The negative to render for a held case: with a Half Stage 3, a copy with it expanded into _expanded.
        private PreparedNegative Expanded(Prepared held)
        {
            if (held.Stage3Half is not { } samples) return held.Negative!;

            uint planes = held.Negative!.Stage3.Planes;
            if (_expanded is null || _expanded.Bounds != held.Stage3Bounds || _expanded.Planes != planes)
            {
                _expanded = null; // the old image can go before the new one is allocated
                _expanded = new SimpleImage(held.Stage3Bounds, planes, PixelType.Float32);
            }

            ProxyNegative.Expand(samples, _expanded);
            return held.Negative.WithStage3(_expanded);
        }

        // The render of a held case and the reference to compare it with. A streamed case is prepared and decoded
        // from its files again, so one that cannot be read now fails here, as a case.
        private (DecodedImage Image, DecodedImage Reference) RenderHeld(Prepared held, DngDecodeOptions render)
        {
            // The render applies the overrides again, so a crop or a Sharpness given with --set has to be taken out of
            // them too.
            if ((held.Uncropped || held.Unsharpened) && render.Overrides is { } overrides)
            {
                var taken = new Dictionary<string, string>(overrides, StringComparer.Ordinal);
                if (held.Uncropped) taken["HasCrop"] = "False";
                if (held.Unsharpened) taken["Sharpness"] = "0";
                render = render with { Overrides = taken };
            }

            if (held.ReferenceJpeg is { } jpeg)
            {
                var reference = ColorMetrics.DecodeJpeg(jpeg, Path.GetFileName(held.Case.JpegPath!), out _);
                return (Render(held.Case, PrepareNegative(held.Case.DngPath), held.Settings, render), reference);
            }

            var image = Render(held.Case, Expanded(held), held.Settings, render);
            return (held.Crop is { } area ? Cut(image, area) : image, held.Reference!);
        }

        private static DecodedImage Cut(DecodedImage image, PixelArea area)
        {
            int width = Math.Min(area.Right, image.Width) - area.Left, height = Math.Min(area.Bottom, image.Height) - area.Top;
            if (width == image.Width && height == image.Height) return image;

            var pixels = new byte[width * height * 3];
            for (int y = 0; y < height; y++)
            {
                Buffer.BlockCopy(image.Pixels, ((area.Top + y) * image.Width + area.Left) * 3, pixels, y * width * 3, width * 3);
            }

            return new DecodedImage(width, height, pixels);
        }

        private int RunSweep(Sweep sweep, IReadOnlyList<string> orphans)
        {
            List<Prepared> prepared;
            List<ResultRow> rows;
            using (var results = Reports.CreateCsv(Out("results.csv"), ResultsHeader))
            {
                (prepared, rows) = PrepareProxies(results);
            }

            (prepared, var duplicates) = DropDuplicates(prepared, rows);
            // results.csv was written before the duplicates were known; the summary's means leave them out.
            rows = AsExcluded(rows, duplicates);
            using var csv = Reports.CreateCsv(Out($"sweep-{sweep.Name}.csv"), Reports.SweepHeader);
            // tone.md is of the last value swept; only it is measured for tone.
            var tones = options.ToneReport ? new List<ToneRow>() : null;
            var hdr = rows.ToDictionary(r => r.Case.Name, r => r.Hdr == true, StringComparer.Ordinal);
            for (int k = 0; k < sweep.Values.Count; k++)
            {
                double value = sweep.Values[k];
                _progress.Phase($"value {k + 1} of {sweep.Values.Count}");
                var clock = Stopwatch.StartNew();
                Action<Prepared, ImageComparison, ToneComparison>? onTone = tones is not null && k == sweep.Values.Count - 1
                    ? (held, metrics, tone) => tones.Add(ToneRowOf(held.Case, metrics, tone, hdr[held.Case.Name]))
                    : null;
                var aggregate = Aggregate.Of(Evaluate(prepared, options.Tuning.With(sweep.Name, value), onTone).Comparisons);
                _progress.Scored("sweep", $"{sweep.Name}={Text(value)}", aggregate.MeanDeltaE, aggregate.MeanDeltaE,
                    clock.Elapsed.TotalSeconds, cached: false);
                Reports.WriteSweepRow(csv, value, aggregate);
                output.WriteLine($"{sweep.Name}={Text(value)}: MeanDeltaE {Reports.Number(aggregate.MeanDeltaE)} over {aggregate.Files} files");
            }

            if (tones is not null)
            {
                WriteToneReport($"Tone metrics at {sweep.Name}={Text(sweep.Values[^1])}, the last value swept, on proxies at 1/{options.Proxy} "
                    + "size (full size for the proxy fallbacks).", tones);
            }

            return Finish(rows, orphans, options.Proxy);
        }

        private string ResultsHeader => options.ToneReport ? $"{Reports.ResultsHeader},{Reports.ToneHeader}" : Reports.ResultsHeader;

        // The tone sliders, active as a case's group names are: in its effective settings, the --set overrides on top.
        private static readonly string[] ToneSliders =
            ["Exposure2012", "Contrast2012", "Highlights2012", "Shadows2012", "Whites2012", "Blacks2012"];

        private ToneRow ToneRowOf(ReferenceCase item, ImageComparison metrics, ToneComparison tone, bool hdr)
        {
            var settings = EffectiveSettings(item);
            return new ToneRow(item.Name, metrics, tone, HasToneSliders(settings),
                CameraRawDefaults.IsActive(settings, "LensProfileEnable"), hdr, IsHdrEdit(settings));
        }

        private DevelopSettings EffectiveSettings(ReferenceCase item) =>
            ReferenceSet.Settings(item.DngPath, _ => { }).With(options.Overrides);

        private static bool HasToneSliders(DevelopSettings settings) => ToneSliders.Any(n => CameraRawDefaults.IsActive(settings, n));

        private static bool IsHdrEdit(DevelopSettings settings) => CameraRawDefaults.IsActive(settings, "HDREditMode");

        // The files this run aggregates that the base compared too, grouped by this run's settings; and, so that
        // none goes unseen, the files the base compared that this run did not.
        private void WriteComparison(Dictionary<string, double> before, IReadOnlyList<ResultRow> rows)
        {
            var both = new List<CompareRow>();
            var dropped = new HashSet<string>(before.Keys, StringComparer.Ordinal);
            foreach (var row in rows)
            {
                if (row.Status != "Compared" || !double.IsFinite(row.Metrics!.MeanDeltaE)) continue;

                dropped.Remove(row.Case.Name);
                if (!row.Aggregated || !before.TryGetValue(row.Case.Name, out double was)) continue;

                var settings = EffectiveSettings(row.Case);
                // The score as results.csv holds it, so that a file that renders as before has not changed.
                double now = double.Parse(Reports.Number(row.Metrics.MeanDeltaE), CultureInfo.InvariantCulture);
                both.Add(new CompareRow(row.Case.Name, was, now, HasToneSliders(settings), IsHdrEdit(settings)));
            }

            CompareReport.Write(Out("compare.md"), args, options.Compare!, options.OutFolder, both,
                dropped.Order(StringComparer.Ordinal).ToList());
        }

        private void WriteToneReport(string scope, IEnumerable<ToneRow> rows) =>
            Reports.WriteToneReport(Out("tone.md"), args, scope, rows.ToList());

        /// <summary>The identity of a fit's scores and what <c>--resume</c> loaded, for <see cref="RunFit"/>.</summary>
        private sealed record FitScores(string Identity, IReadOnlyList<string> Parts, Dictionary<string, ScoreEntry> Cache);

        // Checked before the cases are prepared, which can take many minutes, and before anything is written.
        private FitScores OpenScores()
        {
            var parts = IdentityParts().ToList();
            string identity = ScoresFile.Identity(parts);
            var cache = options.Resume is { } folder
                ? ScoresFile.Load(folder, identity, parts)
                : new Dictionary<string, ScoreEntry>(StringComparer.Ordinal);
            // Scores in --out are kept unless they are the ones loaded.
            string existing = Out(ScoresFile.FileName);
            if (!(options.Resume is { } resume && SameFolder(resume, options.OutFolder)) && ScoresFile.HasScores(existing))
            {
                throw new UsageException(options.Resume is null
                    ? $"{existing} already holds scores: add --resume {options.OutFolder} to go on from them, or use another --out"
                    : $"{existing} already holds scores, which --resume {options.Resume} would replace: use another --out, "
                      + $"or --resume {options.OutFolder}");
            }

            return new FitScores(identity, parts, cache);
        }

        private int RunFit(FitScores loaded, IReadOnlyList<string> orphans)
        {
            var cache = loaded.Cache;
            using var scores = ScoresFile.Create(Out(ScoresFile.FileName), loaded.Identity, loaded.Parts, cache);

            var (prepared, baseRows) = PrepareProxies(csv: null);
            if (prepared.Count == 0)
            {
                foreach (var row in baseRows.Where(r => r.Problem is not null)) error.WriteLine($"{row.Case.Name}: {row.Problem}");
                throw new UsageException("nothing to fit: no selected case could be compared");
            }

            (prepared, var duplicates) = DropDuplicates(prepared, baseRows);

            bool detail = options.Objective == FitObjective.Detail;
            // The detail objective's guard is relative to the mean ΔE at the starting values.
            double startDeltaE = double.NaN;
            // Keyed by Describe(candidate). What came from --resume is shown once as cached, never rendered.
            var seen = new Dictionary<string, ScoreEntry>(cache, StringComparer.Ordinal);
            var shown = new HashSet<string>(StringComparer.Ordinal);
            string pass = "pass 0";
            ScoreEntry Score(DevelopTuning candidate)
            {
                string key = Describe(candidate);
                if (seen.TryGetValue(key, out var score))
                {
                    if (shown.Add(key)) _progress.Scored(pass, Csv(candidate), score.Objective, score.MeanDeltaE, 0, cached: true);
                    return score;
                }

                var clock = Stopwatch.StartNew();
                var (comparisons, complete) = Evaluate(prepared, candidate);
                double deltaE = Aggregate.Of(comparisons).MeanDeltaE;
                double value = detail ? DetailObjective(comparisons, startDeltaE) : deltaE;
                // A case that will not render must not make a candidate look better.
                score = new ScoreEntry(complete ? value : double.PositiveInfinity, deltaE, complete, clock.Elapsed.TotalSeconds);
                Record(key, candidate, score);
                return score;
            }

            void Record(string key, DevelopTuning candidate, ScoreEntry score)
            {
                seen[key] = score;
                shown.Add(key);
                ScoresFile.Append(scores, key, score);
                _progress.Scored(pass, Csv(candidate), score.Objective, score.MeanDeltaE, score.Seconds, cached: false);
            }

            var parameters = options.Fit.Select(n => DevelopTuning.Known.First(p => p.Name == n)).ToList();
            var start = options.Fit.Select(n => options.Tuning[n]).ToArray();
            // Every fitted name is set, even at its default, so the reports name it.
            DevelopTuning Tuned(double[] values) =>
                options.Fit.Select((name, i) => (name, i)).Aggregate(options.Tuning, (t, p) => t.With(p.name, values[p.i]));

            _progress.Phase("start values");
            if (detail)
            {
                var first = Tuned(start);
                string key = Describe(first);
                if (seen.TryGetValue(key, out var known) && known.Complete)
                {
                    startDeltaE = known.MeanDeltaE;
                    if (shown.Add(key)) _progress.Scored(pass, Csv(first), known.Objective, known.MeanDeltaE, 0, cached: true);
                }
                else
                {
                    var clock = Stopwatch.StartNew();
                    var (comparisons, complete) = Evaluate(prepared, first);
                    if (!complete)
                    {
                        throw new UsageException(
                            "cannot fit: a case failed at the starting values, so there is no starting MeanDeltaE for the detail guard");
                    }

                    startDeltaE = Aggregate.Of(comparisons).MeanDeltaE;
                    Record(key, first, new ScoreEntry(DetailObjective(comparisons, startDeltaE), startDeltaE, true, clock.Elapsed.TotalSeconds));
                }
            }

            var report = new StringBuilder();
            report.AppendLine("# DevelopFit fit").AppendLine();
            report.AppendLine($"Fitted: {string.Join(", ", options.Fit)}. Cases: {prepared.Count}. Proxy factor: {options.Proxy}.");
            report.AppendLine(detail
                ? string.Create(CultureInfo.InvariantCulture,
                    $"Objective: detail, the mean |ln DetailRatio| over the cases; " +
                    $"refused when the mean MeanDeltaE exceeds the start's by more than {DetailDeltaEAllowance}.")
                : "Objective: deltae, the mean MeanDeltaE over the cases.").AppendLine();
            if (duplicates.Count > 0)
            {
                report.AppendLine("Left out as duplicates (equal to an earlier case at the starting values):").AppendLine();
                foreach (var (name, of) in duplicates) report.AppendLine($"- {name}: duplicate of {of}");
                report.AppendLine();
            }

            var (fitted, _) = Descend(parameters, start, options.Iterations,
                values => Score(Tuned(values)).Objective,
                (ended, values, best) =>
                {
                    var reached = Tuned(values);
                    double deltaE = Score(reached).MeanDeltaE;
                    string line = $"{(ended == 0 ? "Start" : $"Pass {ended}")}: {Values(reached)}; "
                        + $"objective {Reports.Number(best)}; MeanDeltaE {Reports.Number(deltaE)}";
                    report.AppendLine(line);
                    _progress.PassEnded(ended == 0 ? "start" : $"pass {ended}", Csv(reached), best, deltaE);
                    if (ended < options.Iterations)
                    {
                        pass = $"pass {ended + 1}";
                        _progress.Phase($"pass {ended + 1} of {options.Iterations}");
                    }

                    if (ended == 0) return;

                    output.WriteLine(line);
                    File.WriteAllText(Out("fit.md"), report.ToString(), Reports.Utf8);
                });
            var tuning = Tuned(fitted);

            string reproduce = string.Join(' ', tuning.Overrides.OrderBy(p => p.Key, StringComparer.Ordinal)
                .Select(p => $"--tune {p.Key}={Text(p.Value)}"));
            report.AppendLine().AppendLine("Reproduce with:").AppendLine().AppendLine($"    {reproduce}");
            File.WriteAllText(Out("fit.md"), report.ToString(), Reports.Utf8);
            output.WriteLine(reproduce);

            var proxies = baseRows.ToDictionary(r => r.Case.Name, r => r.Proxy, StringComparer.Ordinal);
            prepared.Clear(); // the full-size run does not need them
            Compact();
            var left = duplicates.ToDictionary(d => d.Name, d => d.Of, StringComparer.Ordinal);
            return Finish(RunFullSize(tuning, proxies, left), orphans, proxy: null);

            string Values(DevelopTuning t) => string.Join(", ", options.Fit.Select(n => $"{n}={Text(t[n])}"));
            string Csv(DevelopTuning t) => string.Join(',', options.Fit.Select(n => $"{n}={Text(t[n])}"));
        }

        private static List<ResultRow> AsExcluded(List<ResultRow> rows, List<(string Name, string Of)> duplicates)
        {
            var of = duplicates.ToDictionary(d => d.Name, d => d.Of, StringComparer.Ordinal);
            return rows.Select(r => of.TryGetValue(r.Case.Name, out string? first)
                ? r with { Case = r.Case with { ExcludeReason = $"duplicate of {first}" } }
                : r).ToList();
        }

        // What a fit's scores depend on: a resumed fit must match all of it. The code is named by the commit and by
        // the builds of the assemblies that render (MVIDs; deterministic builds change them only with the code), and
        // the registry's defaults and ranges, which a candidate's key does not hold, are listed too. The commit leaves
        // out "-dirty": editing a tracked file (a doc) during a long fit must not refuse its resume, and the MVIDs and
        // the registry already change with the code. The first word of each part names its group for ScoresFile.
        private IEnumerable<string> IdentityParts()
        {
            yield return $"set {Path.TrimEndingDirectorySeparator(Path.GetFullPath(options.SetFolder))}";
            foreach (var item in cases) yield return $"case {item.Name}";
            yield return $"proxy {options.Proxy}";
            yield return $"proxy-sharpening {(ProxiesSharpen(options) ? "on" : "off")}";
            yield return $"proxy-stage3 {(limits.HalfProxyStage3 ? "half" : "float")}";
            yield return $"objective {options.Objective}";
            yield return $"fit {string.Join(',', options.Fit)}";
            foreach (var (name, value) in options.Tuning.Overrides.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                yield return $"tune {name}={Text(value)}";
            }

            foreach (var (name, value) in options.Overrides.OrderBy(p => p.Key, StringComparer.Ordinal)) yield return $"set-value {name}={value}";
            foreach (var (name, value) in options.Where) yield return $"where {name}={value}";
            foreach (string text in options.ExcludeNames) yield return $"exclude-name {text}";
            foreach (string name in options.ExcludeSettings) yield return $"exclude-setting {name}";
            // Only when on, so that the identities of runs without them do not change.
            if (options.LinearNegativeExposure) yield return "render linear-negative-exposure";
            if (options.RecoverHighlights) yield return "render recover-highlights";
            yield return $"keep-duplicates {options.KeepDuplicates}";
            foreach (string dir in options.LookDirectories) yield return $"look-dir {Path.GetFullPath(dir)}";
            foreach (var p in limits.IdentityTuning)
            {
                yield return $"known {p.Name} default {Text(p.Default)} min {Text(p.Min)} max {Text(p.Max)}";
            }

            yield return $"backend {(gpu is { IsAvailable: true } ? gpu.Name : "CPU")}";
            var assemblies = new[]
            {
                typeof(Runner).Assembly, typeof(DngDevelop).Assembly, typeof(GpuDngRenderBackend).Assembly,
                typeof(DngRenderer).Assembly, typeof(GpuBackend).Assembly,
            };
            foreach (var assembly in assemblies.Distinct().OrderBy(a => a.GetName().Name, StringComparer.Ordinal))
            {
                yield return $"assembly {assembly.GetName().Name} {assembly.ManifestModule.ModuleVersionId}";
            }

            yield return $"commit {Reports.Commit(dirty: false)}";
        }

        // The comparisons of the held cases; Complete is false when one failed to render or compare. With onTone, each
        // compared case is also measured for tone.
        private (List<ImageComparison> Comparisons, bool Complete) Evaluate(
            IReadOnlyList<Prepared> prepared, DevelopTuning tuning, Action<Prepared, ImageComparison, ToneComparison>? onTone = null)
        {
            var render = Options(tuning);
            var comparisons = new List<ImageComparison>(prepared.Count);
            foreach (var held in prepared)
            {
                try
                {
                    limits.BeforeEvaluate?.Invoke(held.Case.Name);
                    var (image, reference) = RenderHeld(held, render);
                    var metrics = ColorMetrics.Compare(image, reference);
                    if (metrics.Status == "Compared")
                    {
                        comparisons.Add(metrics);
                        onTone?.Invoke(held, metrics, ToneMetrics.Compare(image, reference));
                    }
                }
                catch (Exception ex) when (IsCaseFailure(ex))
                {
                    error.WriteLine($"{held.Case.Name} failed with {Describe(tuning)}: {ex.Message}");
                }
            }

            return (comparisons, comparisons.Count == prepared.Count);
        }

        private DngDecodeOptions Options(DevelopTuning tuning) => RenderOptions(options, tuning);

        private DecodedImage Render(ReferenceCase item, PreparedNegative negative, DevelopSettings settings, DngDecodeOptions render) =>
            DngDevelop.Render(negative, settings, render with { SourceName = Path.GetFileName(item.DngPath) }, gpu, note =>
            {
                // Of the render's notes only a GPU fallback matters here; each once.
                if (note.Contains(DngDevelop.GpuFallbackMarker, StringComparison.Ordinal) && _renderNotes.Add($"{item.Name}: {note}"))
                {
                    error.WriteLine($"{item.Name}: {note}");
                }
            });

        // What the plan says of the case: whether it renders as HDR, and which settings it leaves out.
        private static ResultRow Planned(ResultRow row, PreparedNegative negative, DevelopSettings settings, DngDecodeOptions render)
        {
            var plan = DevelopRenderer.Plan(negative, settings, render);
            return row with
            {
                Hdr = DngRenderer.IsHdrOutput(plan.Negative, plan.Settings),
                Unapplied = plan.Unapplied,
                Unrecognised = plan.Unrecognised,
            };
        }

        private static ResultRow Compared(ResultRow row, ImageComparison metrics) =>
            metrics.Status == "Compared"
                ? row with { Status = "Compared", Metrics = metrics, Width = metrics.Width, Height = metrics.Height }
                : row with { Status = "Skipped", Problem = metrics.Reason };

        private static ResultRow Failed(ReferenceCase item, Exception ex) => new(item, "Failed") { Problem = ex.Message };

        // kind is "prepared" for a sweep's or fit's held cases, "rendered" for a full-size run.
        private void Add(List<ResultRow> rows, StreamWriter? csv, ResultRow row, DevelopTuning tuning, string kind)
        {
            rows.Add(row);
            if (csv is not null) Reports.WriteRow(csv, row, Describe(tuning), Describe(options.Overrides), options.ToneReport);
            string line = $"[{rows.Count}/{cases.Count}] {row.Case.Name}: {row.Status}"
                + (row.Metrics is { } m ? $" MeanDeltaE {Reports.Number(m.MeanDeltaE)}" : "")
                + (row.Problem is { } problem ? $" ({problem})" : "");
            output.WriteLine(line);
            _progress.Case(kind, rows.Count, cases.Count, row, line);
        }

        /// <summary>
        /// The held cases without those that equal an earlier one at the starting values (same group, and the same
        /// MeanDeltaE, P99DeltaE, MeanAbs, DetailRatio, width and height), which would only be scored twice.
        /// None are dropped with <c>--keep-duplicates</c>.
        /// </summary>
        private (List<Prepared> Kept, List<(string Name, string Of)> Duplicates) DropDuplicates(
            List<Prepared> prepared, IReadOnlyList<ResultRow> rows)
        {
            if (options.KeepDuplicates) return (prepared, []);

            var metrics = rows.Where(r => r.Metrics is not null).ToDictionary(r => r.Case.Name, r => r.Metrics!, StringComparer.Ordinal);
            var first = new Dictionary<(string, double, double, double, double, int, int), string>();
            var kept = new List<Prepared>();
            var duplicates = new List<(string Name, string Of)>();
            foreach (var held in prepared)
            {
                var m = metrics[held.Case.Name];
                // double.Equals, through the tuple, takes NaN as equal to NaN: a flat reference has no detail ratio.
                var key = (held.Case.Group, m.MeanDeltaE, m.P99DeltaE, m.MeanAbs, m.DetailRatio, m.Width, m.Height);
                if (first.TryGetValue(key, out string? of))
                {
                    duplicates.Add((held.Case.Name, of));
                    _progress.Duplicate(held.Case.Name, of);
                    output.WriteLine($"{held.Case.Name}: duplicate of {of}, left out");
                }
                else
                {
                    first[key] = held.Case.Name;
                    kept.Add(held);
                }
            }

            return (kept, duplicates);
        }

        private static string Describe(DevelopTuning tuning) =>
            string.Join(';', tuning.Overrides.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={Text(p.Value)}"));

        private static string Describe(IReadOnlyDictionary<string, string> overrides) =>
            string.Join(';', overrides.OrderBy(p => p.Key, StringComparer.Ordinal).Select(p => $"{p.Key}={p.Value}"));

        private static string Text(double value) => value.ToString(CultureInfo.InvariantCulture);
    }
}
