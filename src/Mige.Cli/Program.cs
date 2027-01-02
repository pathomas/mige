using System.Diagnostics;
using System.Reflection;
using Mige.Codecs.Avif;
using Mige.Codecs.Common;
using DngSharp.Dng.Sdk.Gpu;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Gpu;
using Mige.Codecs.Heif;
using Mige.Codecs.JpegXl;
using Mige.Codecs.Jpegli;
using Mige.Codecs.LibRaw;
using Mige.Core;

namespace Mige.Cli;

/// <summary>
/// mige — Multi-Image Converter. Usage:
/// <c>mige &lt;input&gt; &lt;output&gt; [--format &lt;fmt&gt;] [--bit-depth 8|16] [--color-space &lt;space&gt;] [--all-images]</c>
/// for a single file, or <c>mige &lt;input-glob&gt; [output-dir] --format &lt;fmt&gt; [--jobs &lt;n&gt;] [--bit-depth 8|16]
/// [--color-space &lt;space&gt;] [--all-images]</c> to batch-convert
/// every file matching a wildcard.
/// </summary>
internal static class Program
{
    private static readonly object ConsoleLock = new();
    private const int ProgressBarWidth = 30;

    /// <summary>True while a progress bar is drawn on the current console line.</summary>
    private static bool _progressLineActive;

    /// <summary>
    /// Format tokens exercised by <c>benchmark</c> mode and named in the
    /// <c>--bit-depth</c> error — the fixed set this CLI's
    /// <see cref="RegisterBuiltIns"/> actually wires up. Resolved
    /// through the registry rather than assumed present, so an unregistered
    /// format just disappears from the results instead of crashing.
    /// </summary>
    internal static readonly string[] BuiltInFormats =
        ["jpg", "png", "webp", "tiff", "jpegli", "avif", "jxl"];

    private static async Task<int> Main(string[] args)
    {
        if (args.Length > 0 && string.Equals(args[0], "serve", StringComparison.OrdinalIgnoreCase))
        {
            string[] serveArgs = args[1..];
            if (!JobsOption.TryExtract(ref serveArgs, out int? serveJobs, out string? serveJobsError))
            {
                Console.Error.WriteLine($"error: {serveJobsError}");
                PrintUsage();
                return 2;
            }
            if (!GpuOption.TryExtract(ref serveArgs, out GpuBackend? serveGpuBackend, out string? serveGpuError))
            {
                Console.Error.WriteLine($"error: {serveGpuError}");
                PrintUsage();
                return 2;
            }
            if (!RenderOptions.TryExtract(ref serveArgs, out DngDecodeOptions startupDngOptions, out string? serveRenderError))
            {
                Console.Error.WriteLine($"error: {serveRenderError}");
                PrintUsage();
                return 2;
            }
            if (serveArgs.Length > 0)
            {
                Console.Error.WriteLine($"error: unknown serve argument '{serveArgs[0]}'");
                PrintUsage();
                return 2;
            }

            using GpuDngRenderBackend? serveGpu = serveGpuBackend is { } serveBackend
                ? new GpuDngRenderBackend(serveBackend, WriteNote)
                : null;
            RegisterBuiltIns(DecoderRegistry.Default, EncoderRegistry.Default, serveGpu, startupDngOptions);
            var server = new ServeServer(
                DecoderRegistry.Default,
                EncoderRegistry.Default,
                serveGpu,
                startupDngOptions);
            return await server.RunAsync(serveJobs ?? 1);
        }

        if (!GpuOption.TryExtract(ref args, out GpuBackend? gpuBackend, out string? gpuError))
        {
            Console.Error.WriteLine($"error: {gpuError}");
            PrintUsage();
            return 2;
        }

        if (!RenderOptions.TryExtract(ref args, out DngDecodeOptions decodeOptions, out string? renderError))
        {
            Console.Error.WriteLine($"error: {renderError}");
            PrintUsage();
            return 2;
        }

        // Disposed on exit; opens the device lazily, on the first DNG rendered.
        using GpuDngRenderBackend? gpu = gpuBackend is { } b ? new GpuDngRenderBackend(b, WriteNote) : null;
        RegisterBuiltIns(DecoderRegistry.Default, EncoderRegistry.Default, gpu, decodeOptions);
        return await RunAsync(args, DecoderRegistry.Default, EncoderRegistry.Default);
    }

    /// <summary>
    /// Runs the command line without the options that set up the decoders, with the codecs in
    /// <paramref name="decoders"/> and <paramref name="encoders"/>. Returns the exit code.
    /// </summary>
    /// <param name="renderWarmUp">For <see cref="RenderBenchmark"/>; null for its own.</param>
    internal static async Task<int> RunAsync(
        string[] args, DecoderRegistry decoders, EncoderRegistry encoders, TimeSpan? renderWarmUp = null)
    {
        if (args.Length > 0 && string.Equals(args[0], "serve", StringComparison.OrdinalIgnoreCase))
        {
            string[] serveArgs = args[1..];
            if (!JobsOption.TryExtract(ref serveArgs, out int? serveJobs, out string? serveJobsError))
            {
                Console.Error.WriteLine($"error: {serveJobsError}");
                return 2;
            }
            if (serveArgs.Length > 0)
            {
                Console.Error.WriteLine($"error: unknown serve argument '{serveArgs[0]}'");
                return 2;
            }
            var server = new ServeServer(decoders, encoders);
            return await server.RunAsync(serveJobs ?? 1);
        }

        if (args is ["--version"])
        {
            string version = typeof(Program).Assembly
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion.Split('+')[0];
            Console.WriteLine($"mige {version}");
            return 0;
        }

        if (!JobsOption.TryExtract(ref args, out int? jobs, out string? jobsError))
        {
            Console.Error.WriteLine($"error: {jobsError}");
            PrintUsage();
            return 2;
        }

        if (!BitDepthOption.TryExtract(ref args, out int bitDepth, out string? bitDepthError))
        {
            Console.Error.WriteLine($"error: {bitDepthError}");
            PrintUsage();
            return 2;
        }

        if (!ColorSpaceOption.TryExtract(ref args, out RgbColorSpace? colorSpace, out string? colorSpaceError))
        {
            Console.Error.WriteLine($"error: {colorSpaceError}");
            PrintUsage();
            return 2;
        }

        bool allImages = args.Contains("--all-images");
        args = [.. args.Where(arg => arg != "--all-images")];

        if (args.Length > 0 && string.Equals(args[0], "benchmark", StringComparison.OrdinalIgnoreCase))
        {
            string? allImagesError = allImages ? "--all-images does not apply to benchmark" : null;
            if ((JobsOption.ModeError(jobs, args[0]) ?? allImagesError) is { } benchmarkError)
            {
                Console.Error.WriteLine($"error: {benchmarkError}");
                PrintUsage();
                return 2;
            }
            return RunBenchmark(args[1..], bitDepth, colorSpace, decoders, encoders, renderWarmUp);
        }

        if (!TryParseArgs(args, out string input, out string? output, out string? format, out string? error))
        {
            Console.Error.WriteLine($"error: {error}");
            PrintUsage();
            return 2;
        }

        if (JobsOption.ModeError(jobs, input) is { } modeError)
        {
            Console.Error.WriteLine($"error: {modeError}");
            PrintUsage();
            return 2;
        }

        // As the converter picks it. Without a format or an output, the modes below report that.
        string targetFormat = format ?? (IsWildcard(input) ? null : Path.GetExtension(output)?.TrimStart('.')) ?? string.Empty;
        if (!BitDepthOption.Check(bitDepth, targetFormat, encoders, out string? depthError, out string? depthNote))
        {
            Console.Error.WriteLine($"error: {depthError}");
            PrintUsage();
            return 2;
        }
        if (depthNote is not null) WriteNote(depthNote);
        if (ColorSpaceOption.BandingNote(colorSpace, bitDepth, encoders) is { } bandingNote) WriteNote(bandingNote);

        var options = new EncodeOptions(BitDepth: bitDepth, ColorSpace: colorSpace);
        return IsWildcard(input)
            ? await RunBatchAsync(input, output, format, options, jobs ?? JobsOption.Default, allImages, new BatchConverter(decoders, encoders))
            : RunSingle(input, output, format, options, allImages, new ImageConverter(decoders, encoders));
    }

    internal static bool IsWildcard(string input) => input.Contains('*') || input.Contains('?');

    private static int RunSingle(
        string input, string? output, string? format, EncodeOptions options, bool allImages, ImageConverter converter)
    {
        if (output is null)
        {
            Console.Error.WriteLine("error: an output path is required unless <input> is a wildcard");
            PrintUsage();
            return 2;
        }

        if (!File.Exists(input))
        {
            Console.Error.WriteLine($"error: input file not found: {input}");
            return 2;
        }

        try
        {
            IReadOnlyList<string> written = [output];
            if (allImages) written = converter.ConvertAll(input, output, format, options, WriteNote);
            else converter.Convert(input, output, format, options, WriteNote);
            foreach (string path in written) Console.WriteLine($"wrote {path}");
            return 0;
        }
        catch (MigeConversionException ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 1;
        }
        // What the user or the machine can cause. Anything else is a bug, and keeps its stack trace.
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OutOfMemoryException
            or AvifNotAvailableException or HeifNotAvailableException or JpegliNotAvailableException
            or JpegXlNotAvailableException or LibRawNotAvailableException)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 1;
        }
        // Memory that ran out inside a parallel loop, maybe with other things that went wrong there.
        catch (AggregateException ex) when (ex.Flatten().InnerExceptions.Any(inner => inner is OutOfMemoryException))
        {
            Console.Error.WriteLine($"error: {OutOfMemoryLine(ex)}");
            return 1;
        }
    }

    /// <summary>
    /// One line for a failure that holds an out-of-memory error: its message, then the other failures, each once, so
    /// that a bug is not hidden.
    /// </summary>
    private static string OutOfMemoryLine(AggregateException failure)
    {
        var all = failure.Flatten().InnerExceptions;
        string line = all.First(inner => inner is OutOfMemoryException).Message;
        string[] others = [.. all.Where(inner => inner is not OutOfMemoryException)
            .Select(inner => $"{inner.GetType().Name}: {inner.Message}").Distinct()];
        if (others.Length > 0) line += $" (also failed: {string.Join("; ", others)})";
        return line.ReplaceLineEndings(" ");
    }

    private static async Task<int> RunBatchAsync(
        string inputGlob, string? outputDirectory, string? format, EncodeOptions options, int jobs, bool allImages,
        BatchConverter batchConverter)
    {
        if (string.IsNullOrEmpty(format))
        {
            Console.Error.WriteLine("error: --format is required when <input> is a wildcard");
            PrintUsage();
            return 2;
        }

        if (outputDirectory is not null && !Directory.Exists(outputDirectory))
        {
            Console.Error.WriteLine($"error: output directory not found: {outputDirectory}");
            return 2;
        }

        string[] matches;
        try
        {
            matches = ExpandGlob(inputGlob);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 2;
        }

        if (matches.Length == 0)
        {
            Console.Error.WriteLine($"error: no files matched '{inputGlob}'");
            return 2;
        }

        var items = ComputeBatchOutputPaths(matches, outputDirectory, format);

        var stopwatch = Stopwatch.StartNew();
        WriteProgressLine(0, items.Count, stopwatch.Elapsed);

        // Synchronous (not System.Progress<T>): a console app has no
        // SynchronizationContext, so Progress<T> would post callbacks to the
        // thread pool, letting them run out of order and after the summary.
        int highestCompleted = 0;
        var progress = new SynchronousProgress<BatchProgressEvent>(e => ReportProgress(e, stopwatch, ref highestCompleted));
        BatchResult result = await batchConverter.ConvertBatchAsync(
            items, format, options, maxDegreeOfParallelism: jobs, progress, diagnostics: WriteNote, allImages: allImages);

        stopwatch.Stop();
        lock (ConsoleLock)
        {
            ClearProgressLine();
            Console.WriteLine(
                $"converted {result.Succeeded}/{result.Total} file(s) in {FormatElapsed(stopwatch.Elapsed)}" +
                (result.Failures.Count > 0 ? $", {result.Failures.Count} failed" : string.Empty));
        }

        return result.Failures.Count > 0 ? 1 : 0;
    }

    /// <summary>
    /// Expands a wildcard input pattern (containing <c>*</c> or <c>?</c>) into
    /// the sorted list of matching file paths, non-recursively, against the
    /// directory portion of <paramref name="pattern"/> (or the current
    /// directory if none is given).
    /// </summary>
    private static string[] ExpandGlob(string pattern)
    {
        string dir = Path.GetDirectoryName(pattern) is { Length: > 0 } d ? d : ".";
        string fileNamePattern = Path.GetFileName(pattern);
        string[] matches = Directory.GetFiles(dir, fileNamePattern);
        Array.Sort(matches, StringComparer.Ordinal);
        return matches;
    }

    private static int RunBenchmark(
        string[] args, int bitDepth, RgbColorSpace? colorSpace, DecoderRegistry decoders, EncoderRegistry encoders, TimeSpan? renderWarmUp)
    {
        if (!TryParseBenchmarkArgs(args, out List<string> patterns, out string? outputDirectory, out string? error))
        {
            Console.Error.WriteLine($"error: {error}");
            PrintUsage();
            return 2;
        }

        var inputFiles = new List<string>();
        foreach (string pattern in patterns)
        {
            try
            {
                if (IsWildcard(pattern))
                {
                    string[] matches = ExpandGlob(pattern);
                    if (matches.Length == 0)
                    {
                        Console.Error.WriteLine($"error: no files matched '{pattern}'");
                        return 2;
                    }
                    inputFiles.AddRange(matches);
                }
                else if (File.Exists(pattern))
                {
                    inputFiles.Add(pattern);
                }
                else
                {
                    Console.Error.WriteLine($"error: input file not found: {pattern}");
                    return 2;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"error: {ex.Message}");
                return 2;
            }
        }

        if (inputFiles.Count == 0)
        {
            Console.Error.WriteLine("error: benchmark requires at least one input file or wildcard pattern");
            PrintUsage();
            return 2;
        }

        var formats = BuiltInFormats.Where(token => encoders.Resolve(token) is not null).ToList();

        if (formats.Count == 0)
        {
            Console.Error.WriteLine("error: no output encoders are registered");
            return 2;
        }

        string resolvedOutputDirectory = outputDirectory ?? Path.Combine(
            Directory.GetCurrentDirectory(), $"mige-benchmark-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(resolvedOutputDirectory);

        // Each format is written as deep as it goes, up to the depth asked for.
        var formatOptions = new Dictionary<string, EncodeOptions>();
        var shallow = new List<string>();
        var depthNotes = new List<string>();
        foreach (string token in formats)
        {
            bool holdsMore = BitDepthOption.Check(bitDepth, token, encoders, out _, out string? depthNote);
            formatOptions[token] = new EncodeOptions(BitDepth: holdsMore ? bitDepth : 8, ColorSpace: colorSpace);
            if (!holdsMore) shallow.Add(token);
            if (depthNote is not null) depthNotes.Add(depthNote);
        }
        if (shallow.Count > 0) WriteNote($"benchmarked at 8 bits, the most they hold: {string.Join(", ", shallow)}");
        depthNotes.ForEach(WriteNote);
        if (ColorSpaceOption.BandingNote(colorSpace, bitDepth, encoders) is { } bandingNote) WriteNote(bandingNote);

        var items = new List<BenchmarkWorkItem>();
        var usedSubfolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (string inputFile in inputFiles)
        {
            string subfolderName = Path.GetFileName(inputFile);
            string candidate = subfolderName;
            int suffix = 1;
            while (!usedSubfolders.Add(candidate))
            {
                candidate = $"{subfolderName}-{++suffix}";
            }

            string inputOutputDir = Path.Combine(resolvedOutputDirectory, candidate);
            Directory.CreateDirectory(inputOutputDir);

            foreach (string token in formats)
            {
                // Name files with a real extension (jpegli -> .jpg). When the
                // extension differs from the token, tag the name with the
                // token so e.g. "jpg" and "jpegli" outputs don't collide.
                string baseName = Path.GetFileNameWithoutExtension(inputFile);
                string extension = FileExtensionForFormat(token);
                string fileName = string.Equals(extension, token, StringComparison.OrdinalIgnoreCase)
                    ? $"{baseName}.{extension}"
                    : $"{baseName}-{token}.{extension}";
                string outputPath = Path.Combine(inputOutputDir, fileName);
                items.Add(new BenchmarkWorkItem(inputFile, token, outputPath, formatOptions[token]));
            }
        }

        var stopwatch = Stopwatch.StartNew();
        WriteProgressLine(0, items.Count, stopwatch.Elapsed);

        int completed = 0;
        var progress = new SynchronousProgress<BenchmarkResultEntry>(e =>
        {
            int nowCompleted = Interlocked.Increment(ref completed);
            lock (ConsoleLock)
            {
                if (e.Error is not null)
                {
                    ClearProgressLine();
                    Console.Error.WriteLine(
                        $"error: {Path.GetFileName(e.Item.InputPath)} -> {e.Item.Format}: {e.Error.Message}");
                }
                WriteProgressLine(nowCompleted, items.Count, stopwatch.Elapsed);
            }
        });

        // Every format decodes the file again, and would repeat its notes. A note holds only the file name, which
        // inputs in different folders can share, so they are told apart by the item under way: the runner converts
        // one at a time, on this thread.
        var noted = new HashSet<(string Input, string Message)>();
        var runner = new BenchmarkRunner(decoders, encoders);
        IReadOnlyList<BenchmarkResultEntry> results = runner.Run(
            items, options: null, progress, cancellationToken: default,
            diagnostics: message => { if (noted.Add((items[completed].InputPath, message))) WriteNote(message); });

        stopwatch.Stop();
        RgbColorSpace renderSpace = colorSpace ?? RgbColorSpace.Srgb; // as the DNG decoder takes it
        List<string[]> renderRows = RenderBenchmark.Rows(TimeRenders(inputFiles, bitDepth, renderSpace, decoders, renderWarmUp));

        bool multipleInputs = inputFiles.Count > 1;
        PrintBenchmarkTable(results, multipleInputs, includeBitDepth: bitDepth > 8);

        if (renderRows.Count > 0)
        {
            Console.WriteLine();
            Console.WriteLine(
                $"DNG colour render only{(bitDepth > 8 ? $" at {bitDepth} bits" : string.Empty)}" +
                $"{(renderSpace != RgbColorSpace.Srgb ? $" in {renderSpace.DisplayName()}" : string.Empty)} (no decode, post steps or encoding): median of {RenderBenchmark.Repeats} " +
                $"after {RenderBenchmark.WarmUp.TotalSeconds:0.#} s of warm-up");
            WriteTable(RenderBenchmark.Headers, renderRows);
        }

        int failedCount = results.Count(r => !r.Success);
        Console.WriteLine();
        Console.WriteLine(
            $"benchmarked {results.Count - failedCount}/{results.Count} conversion(s) in " +
            $"{FormatElapsed(stopwatch.Elapsed)}" + (failedCount > 0 ? $", {failedCount} failed" : string.Empty));
        Console.WriteLine($"output written to {resolvedOutputDirectory}");

        return failedCount > 0 ? 1 : 0;
    }

    /// <summary>The CPU and GPU colour-render times of each input, measured under a status line.</summary>
    private static List<(string Input, RenderTimes Times)> TimeRenders(
        List<string> inputFiles, int bitDepth, RgbColorSpace space, DecoderRegistry decoders, TimeSpan? warmUp)
    {
        var results = new List<(string, RenderTimes)>(inputFiles.Count);
        foreach (string inputFile in inputFiles)
        {
            lock (ConsoleLock)
            {
                ClearProgressLine();
                Console.Write($"timing the colour render {results.Count + 1}/{inputFiles.Count}");
                _progressLineActive = true;
            }

            results.Add((Path.GetFileName(inputFile), RenderBenchmark.Measure(inputFile, decoders, WriteNote, warmUp, bitDepth, space)));
        }

        lock (ConsoleLock)
        {
            ClearProgressLine();
        }

        return results;
    }

    private static void PrintBenchmarkTable(
        IReadOnlyList<BenchmarkResultEntry> results, bool includeInputColumn, bool includeBitDepth)
    {
        var rows = results.Select(r => Row(
            Path.GetFileName(r.Item.InputPath),
            r.EncoderName,
            r.OutputBitDepth?.ToString() ?? "-",
            r.Success ? FormatSize(r.OutputSizeBytes!.Value) : "ERROR",
            FormatDuration(r.Elapsed))).ToList();

        Console.WriteLine();
        WriteTable(Row("Input", "File Type", "Bits", "File Size", "Processing Time"), rows);

        string[] Row(string input, string type, string bits, string size, string time) =>
            [.. includeInputColumn ? [input] : Array.Empty<string>(), type, .. includeBitDepth ? [bits] : Array.Empty<string>(), size, time];
    }

    private static void WriteTable(string[] headers, List<string[]> rows)
    {
        var widths = headers.Select((h, i) => Math.Max(h.Length, rows.Count == 0 ? 0 : rows.Max(r => r[i].Length)))
            .ToArray();

        WriteTableRow(headers, widths);
        Console.WriteLine(string.Join("-+-", widths.Select(w => new string('-', w))));
        foreach (var row in rows)
        {
            WriteTableRow(row, widths);
        }
    }

    private static void WriteTableRow(IReadOnlyList<string> cells, IReadOnlyList<int> widths)
    {
        Console.WriteLine(string.Join(" | ", cells.Select((c, i) => c.PadRight(widths[i]))));
    }

    private static string FormatSize(long bytes)
    {
        const long kb = 1024;
        const long mb = kb * 1024;
        return bytes switch
        {
            >= mb => $"{bytes / (double)mb:0.00} MB",
            >= kb => $"{bytes / (double)kb:0.00} KB",
            _ => $"{bytes} B",
        };
    }

    internal static string FormatDuration(TimeSpan elapsed) =>
        elapsed.TotalMilliseconds < 1000 ? $"{elapsed.TotalMilliseconds:0} ms" : $"{elapsed.TotalSeconds:0.00} s";

    private static bool TryParseBenchmarkArgs(
        string[] args, out List<string> patterns, out string? outputDirectory, out string? error)
    {
        patterns = [];
        outputDirectory = null;
        error = null;

        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "--output-dir" or "-o")
            {
                if (i + 1 >= args.Length)
                {
                    error = "--output-dir requires a value";
                    return false;
                }
                outputDirectory = args[++i];
            }
            else
            {
                patterns.Add(args[i]);
            }
        }

        if (patterns.Count == 0)
        {
            error = "benchmark requires at least one input file or wildcard pattern";
            return false;
        }

        return true;
    }

    /// <summary>
    /// Maps an output format token to the file extension its output should
    /// carry. Most tokens are already real extensions; tokens that name an
    /// encoder rather than a file type (e.g. "jpegli", which writes JPEG)
    /// map to the extension of the format they produce.
    /// </summary>
    private static string FileExtensionForFormat(string format) => format.ToLowerInvariant() switch
    {
        "jpegli" => "jpg",
        var other => other,
    };

    /// <summary>
    /// Computes the destination path for every file in a wildcard batch:
    /// same base name as the source, re-extensioned for <paramref name="format"/>,
    /// placed in <paramref name="outputDirectory"/> if given (otherwise next to
    /// the source file). If a destination already exists on disk, equals any
    /// input file of the batch, or equals another item's destination, an "-m"
    /// (then "-m2", "-m3", ...) suffix is inserted, so batch mode never
    /// overwrites an existing file and no two workers write the same file.
    /// </summary>
    private static List<BatchWorkItem> ComputeBatchOutputPaths(
        IReadOnlyList<string> inputFiles, string? outputDirectory, string format)
    {
        // Windows/macOS file systems are case-insensitive by default; Linux is not.
        var pathComparer = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var reserved = new HashSet<string>(inputFiles.Select(Path.GetFullPath), pathComparer);
        string extension = FileExtensionForFormat(format);

        var items = new List<BatchWorkItem>(inputFiles.Count);
        foreach (string inputFile in inputFiles)
        {
            string baseName = Path.GetFileNameWithoutExtension(inputFile);
            string directory = outputDirectory is not null
                ? Path.GetFullPath(outputDirectory)
                : Path.GetDirectoryName(Path.GetFullPath(inputFile)) ?? Path.GetFullPath(".");

            string outputPath = Path.Combine(directory, $"{baseName}.{extension}");
            for (int attempt = 1; reserved.Contains(outputPath) || Path.Exists(outputPath); attempt++)
            {
                string suffix = attempt == 1 ? "-m" : $"-m{attempt}";
                outputPath = Path.Combine(directory, $"{baseName}{suffix}.{extension}");
            }

            reserved.Add(outputPath);
            items.Add(new BatchWorkItem(inputFile, outputPath));
        }

        return items;
    }

    private static void ReportProgress(BatchProgressEvent e, Stopwatch stopwatch, ref int highestCompleted)
    {
        lock (ConsoleLock)
        {
            if (e.Error is not null)
            {
                ClearProgressLine();
                Console.Error.WriteLine($"error: {Path.GetFileName(e.Item.InputPath)}: {e.Error.Message}");
            }
            // Workers increment the counter before reporting, so two reports
            // can arrive in either order — never draw the bar going backwards.
            highestCompleted = Math.Max(highestCompleted, e.Completed);
            WriteProgressLine(highestCompleted, e.Total, stopwatch.Elapsed);
        }
    }

    /// <summary>
    /// An <see cref="IProgress{T}"/> that invokes its handler inline on the
    /// reporting thread, unlike <see cref="Progress{T}"/>, which posts to the
    /// captured SynchronizationContext (the thread pool in a console app) and
    /// so can run handlers late and out of order.
    /// </summary>
    private sealed class SynchronousProgress<T>(Action<T> handler) : IProgress<T>
    {
        public void Report(T value) => handler(value);
    }

    private static void WriteProgressLine(int completed, int total, TimeSpan elapsed)
    {
        double fraction = total == 0 ? 1.0 : (double)completed / total;
        int filled = (int)Math.Round(ProgressBarWidth * fraction);
        string bar = new string('#', filled) + new string(' ', ProgressBarWidth - filled);
        Console.Write($"\r[{bar}] {completed}/{total} ({fraction * 100:0}%) elapsed {FormatElapsed(elapsed)}");
        _progressLineActive = true;
    }

    private static void ClearProgressLine()
    {
        Console.Write("\r" + new string(' ', 100) + "\r");
        _progressLineActive = false;
    }

    private static string FormatElapsed(TimeSpan elapsed) =>
        $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";

    internal static void RegisterBuiltIns(
        DecoderRegistry decoders, EncoderRegistry encoders, GpuDngRenderBackend? gpu, DngDecodeOptions decodeOptions)
    {
        // Before the DNG decoder: a .tif that is neither goes to the first one that claims the name, for its error.
        decoders.Register(new TiffImageDecoder(WriteNote));
        decoders.Register(new DngImageDecoder(gpu, WriteNote, decodeOptions));
        decoders.Register(new LibRawImageDecoder());
        decoders.Register(new HeifImageDecoder(WriteNote));
        decoders.Register(new CommonImageDecoder(WriteNote));

        encoders.Register(new JpegImageEncoder());
        encoders.Register(new PngImageEncoder());
        encoders.Register(new WebPImageEncoder());
        encoders.Register(new TiffImageEncoder());
        encoders.Register(new JpegliImageEncoder());
        encoders.Register(new AvifImageEncoder());
        encoders.Register(new JpegXlImageEncoder());
    }

    /// <summary>Writes a non-fatal note to stderr without garbling the progress bar.</summary>
    private static void WriteNote(string message)
    {
        lock (ConsoleLock)
        {
            if (_progressLineActive) ClearProgressLine();
            Console.Error.WriteLine($"note: {message}");
        }
    }

    private static bool TryParseArgs(
        string[] args, out string input, out string? output, out string? format, out string? error)
    {
        input = string.Empty;
        output = null;
        format = null;
        error = null;

        var positional = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] is "--format" or "-f")
            {
                if (i + 1 >= args.Length)
                {
                    error = "--format requires a value";
                    return false;
                }
                format = args[++i];
            }
            else
            {
                positional.Add(args[i]);
            }
        }

        if (positional.Count is < 1 or > 2)
        {
            error = $"expected 1 or 2 positional arguments (input [output]), got {positional.Count}";
            return false;
        }

        input = positional[0];
        output = positional.Count == 2 ? positional[1] : null;
        return true;
    }

    private static void PrintUsage()
    {
        Console.Error.WriteLine();
        Console.Error.WriteLine("usage: mige <input> <output> [--format <fmt>] [--bit-depth 8|16]");
        Console.Error.WriteLine("            [--color-space <space>] [--all-images] [--gpu <mode>] [render options]");
        Console.Error.WriteLine("       mige <input-glob> [output-dir] --format <fmt> [--jobs <n>] [--bit-depth 8|16]");
        Console.Error.WriteLine("            [--color-space <space>] [--all-images] [--gpu <mode>] [render options]");
        Console.Error.WriteLine("       mige benchmark <input> [input2 ...] [--output-dir <dir>] [--bit-depth 8|16]");
        Console.Error.WriteLine("            [--color-space <space>] [--gpu <mode>] [render options]");
        Console.Error.WriteLine("       mige serve [--jobs <n>] [--gpu <mode>] [render options]");
        Console.Error.WriteLine("       mige --version");
        Console.Error.WriteLine("render options: [--xmp-develop] [--exposure <n>] [--recover-highlights]");
        Console.Error.WriteLine("       [--linear-negative-exposure] [--set <Name>=<value>]... [--look-dir <dir>]...");
        Console.Error.WriteLine();
        Console.Error.WriteLine("  <input>          path to the source image (e.g. photo.dng)");
        Console.Error.WriteLine("  <output>         path to write the converted image to (e.g. out.jpg)");
        Console.Error.WriteLine("  --format <fmt>   override the output format instead of inferring");
        Console.Error.WriteLine("                   it from <output>'s extension (e.g. --format webp)");
        Console.Error.WriteLine($"  --jobs <n>       wildcard mode only: files converted at once (default {JobsOption.Default},");
        Console.Error.WriteLine("                   at least 1). More is a little faster but needs the memory of");
        Console.Error.WriteLine("                   that many conversions; use 1 if large files run out of it.");
        Console.Error.WriteLine("                   Renders on the CPU (such as with --gpu off) do not wait for");
        Console.Error.WriteLine("                   each other, so the peak varies more and can be higher.");
        Console.Error.WriteLine("  --bit-depth <n>  bits per channel, 8 (default) or 16. 16 keeps the precision of");
        Console.Error.WriteLine("                   DNG, camera RAW, 16-bit PNG, TIFF and HEIC over 8 bits in");
        Console.Error.WriteLine("                   png, tiff and jxl, and at most 12 bits in avif; other formats");
        Console.Error.WriteLine("                   are an error (benchmark writes them at 8).");
        Console.Error.WriteLine("                   Sources that decode to 8 bits give 8-bit files, with a note.");
        Console.Error.WriteLine("  --color-space <space>       colours of the output: srgb (default), p3, adobergb,");
        Console.Error.WriteLine("                   prophoto, rec2020, or source (that of the input; sRGB for DNG");
        Console.Error.WriteLine("                   and camera RAW). Inputs with a colour profile are converted.");
        Console.Error.WriteLine("                   Any output but sRGB is tagged with its space. For prophoto");
        Console.Error.WriteLine("                   and rec2020, use --bit-depth 16 if the source has more");
        Console.Error.WriteLine("                   than 8 bits.");
        Console.Error.WriteLine("  --all-images     convert every image of a HEIC or TIFF that holds several, to");
        Console.Error.WriteLine("                   numbered files: out.jpg gives out-1.jpg, out-2.jpg, ... Without");
        Console.Error.WriteLine("                   it, only the main image of a HEIC or the first of a TIFF is");
        Console.Error.WriteLine("                   converted. A file with one image keeps the name. Not for");
        Console.Error.WriteLine("                   benchmark.");
        Console.Error.WriteLine("  --gpu <mode>     where DNG colour rendering runs: auto (default; CUDA,");
        Console.Error.WriteLine("                   then OpenCL, else CPU), cuda, opencl, or off (CPU only).");
        Console.Error.WriteLine("                   Files the GPU cannot render (e.g. HDR profiles) or that");
        Console.Error.WriteLine("                   fail on it (e.g. out of device memory) use the CPU.");
        Console.Error.WriteLine("  --xmp-develop    apply the Camera Raw settings Mige supports (exposure, look,");
        Console.Error.WriteLine("                   straight crop) from the sidecar <name>.xmp or the DNG's XMP;");
        Console.Error.WriteLine("                   settings it cannot apply yet are reported as a note.");
        Console.Error.WriteLine("                   A negative exposure is split: a share (0.65 by default)");
        Console.Error.WriteLine("                   darkens linearly, the rest natively, with highlight");
        Console.Error.WriteLine("                   recovery. A floating-point DNG that Camera Raw never");
        Console.Error.WriteLine("                   processed gets its defaults (Adobe Color, Sharpness 40,");
        Console.Error.WriteLine("                   colour NR 25, HDR editing); an integer DNG does not.");
        Console.Error.WriteLine("  --exposure <n>   extra exposure in stops (-10 to 10, e.g. +0.5); under");
        Console.Error.WriteLine("                   --xmp-develop, --look-dir or --set, it adds to Exposure2012.");
        Console.Error.WriteLine("  --recover-highlights        dngSharp highlight recovery (always on for a");
        Console.Error.WriteLine("                   negative develop exposure)");
        Console.Error.WriteLine("  --linear-negative-exposure  dngSharp linear-negative exposure mode; for a");
        Console.Error.WriteLine("                   negative develop exposure, all of it linear (no split)");
        Console.Error.WriteLine("  --set <Name>=<value>        override one Camera Raw setting (repeatable;");
        Console.Error.WriteLine("                   implies --xmp-develop), e.g. --set Exposure2012=0.5");
        Console.Error.WriteLine("  --look-dir <dir>            extra folder to search for look tables (repeatable;");
        Console.Error.WriteLine("                   implies --xmp-develop)");
        Console.Error.WriteLine("  The render options apply to every mode, including wildcard and benchmark.");
        Console.Error.WriteLine();
        Console.Error.WriteLine("wildcard mode: when <input> contains * or ? (e.g. photos\\*.dng), every");
        Console.Error.WriteLine($"matching file is converted, {JobsOption.Default} at once unless --jobs says otherwise, with");
        Console.Error.WriteLine("progress shown as a live progress bar. --format is required in this mode.");
        Console.Error.WriteLine("[output-dir], if given, must be an existing directory; each converted file");
        Console.Error.WriteLine("keeps its source base name there. If omitted, files are written next to");
        Console.Error.WriteLine("their source. Existing files are never overwritten: if the output name is");
        Console.Error.WriteLine("already taken (on disk or by another file in the batch), an '-m' suffix is");
        Console.Error.WriteLine("inserted (e.g. photo.tif -> photo-m.tif, then photo-m2.tif, ...).");
        Console.Error.WriteLine("With --all-images, a file fails, with nothing written, when one of its");
        Console.Error.WriteLine("numbered names exists or belongs to another file of the batch. So a second");
        Console.Error.WriteLine("run fails for files with several images until the numbered files are moved.");
        Console.Error.WriteLine("The '-m' comes before the number: if p.jpg exists, p.heic gives p-m-1.jpg, ...");
        Console.Error.WriteLine();
        Console.Error.WriteLine("benchmark mode: converts each <input> (literal file or wildcard, one or");
        Console.Error.WriteLine("more) to every built-in output format, one conversion at a time (no");
        Console.Error.WriteLine("concurrency, so timings are comparable), then prints a results table of");
        Console.Error.WriteLine("File Type, File Size, and Processing Time, and a second table with each");
        Console.Error.WriteLine("DNG's colour-render time on the CPU and on the GPU and the speed-up");
        Console.Error.WriteLine($"(median of {RenderBenchmark.Repeats} renders after a warm-up). [--output-dir <dir>], if given,");
        Console.Error.WriteLine("is created if missing; otherwise a fresh .\\mige-benchmark-<timestamp>\\");
        Console.Error.WriteLine("directory is created under the current directory. Each input file gets its");
        Console.Error.WriteLine("own subfolder holding one output file per format.");
        Console.Error.WriteLine();
        Console.Error.WriteLine("built-in decoders: dng, tif/tiff, jpg/jpeg, png, webp, bmp, gif, " +
            "cr2/cr3/nef/arw/raf/rw2/orf/pef/... (LibRaw, needs dcraw_emu), " +
            "heic/heif/hif (needs heif-dec)");
        Console.Error.WriteLine("built-in encoders: jpg/jpeg, png, webp, tif/tiff (uncompressed), " +
            "jpegli (needs cjpegli), avif (needs avifenc), " +
            "jxl (needs cjxl)");
        Console.Error.WriteLine("a release carries these tools; else they are looked for on PATH");
    }
}
