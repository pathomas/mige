using System.Diagnostics;
using Mige.Codecs.Avif;
using Mige.Codecs.Common;
using Mige.Codecs.Dng;
using Mige.Codecs.Heif;
using Mige.Codecs.JpegXl;
using Mige.Codecs.Jpegli;
using Mige.Codecs.LibRaw;
using Mige.Core;

namespace Mige.Cli;

/// <summary>
/// mige — Multi-Image Converter. Usage:
/// <c>mige &lt;input&gt; &lt;output&gt; [--format &lt;fmt&gt;]</c> for a single file, or
/// <c>mige &lt;input-glob&gt; [output-dir] --format &lt;fmt&gt;</c> to batch-convert
/// every file matching a wildcard.
/// </summary>
internal static class Program
{
    private static readonly object ConsoleLock = new();
    private const int ProgressBarWidth = 30;

    /// <summary>
    /// Format tokens exercised by <c>benchmark</c> mode — the fixed set this
    /// CLI's <see cref="RegisterBuiltIns"/> actually wires up. Resolved
    /// through the registry rather than assumed present, so an unregistered
    /// format just disappears from the results instead of crashing.
    /// </summary>
    private static readonly string[] BenchmarkFormatCandidates =
        ["jpg", "png", "webp", "tiff", "jpegli", "avif", "jxl"];

    /// <summary>
    /// Default worker count for wildcard batch mode: half the machine's
    /// logical processor count (rounded down), floored at 1 — leaves
    /// headroom for other work on the machine instead of saturating every
    /// core. <see cref="BatchConverter.ConvertBatchAsync"/> further clamps
    /// this down to the number of items being converted.
    /// </summary>
    private static int DefaultMaxParallelism => Math.Max(1, Environment.ProcessorCount / 2);

    private static async Task<int> Main(string[] args)
    {
        RegisterBuiltIns();

        if (args.Length > 0 && string.Equals(args[0], "benchmark", StringComparison.OrdinalIgnoreCase))
        {
            return await RunBenchmarkAsync(args[1..]);
        }

        if (!TryParseArgs(args, out string input, out string? output, out string? format, out string? error))
        {
            Console.Error.WriteLine($"error: {error}");
            PrintUsage();
            return 2;
        }

        bool isWildcard = input.Contains('*') || input.Contains('?');
        return isWildcard
            ? await RunBatchAsync(input, output, format)
            : RunSingle(input, output, format);
    }

    private static int RunSingle(string input, string? output, string? format)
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
            var converter = new ImageConverter();
            converter.Convert(input, output, format);
            Console.WriteLine($"wrote {output}");
            return 0;
        }
        catch (MigeConversionException ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 1;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            return 1;
        }
    }

    private static async Task<int> RunBatchAsync(string inputGlob, string? outputDirectory, string? format)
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

        var items = matches
            .Select(file => new BatchWorkItem(file, ComputeOutputPath(file, outputDirectory, format)))
            .ToList();

        var stopwatch = Stopwatch.StartNew();
        WriteProgressLine(0, items.Count, stopwatch.Elapsed);

        var progress = new Progress<BatchProgressEvent>(e => ReportProgress(e, stopwatch));
        var batchConverter = new BatchConverter();
        BatchResult result = await batchConverter.ConvertBatchAsync(
            items, format, options: null, maxDegreeOfParallelism: DefaultMaxParallelism, progress);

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

    private static async Task<int> RunBenchmarkAsync(string[] args)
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
                if (pattern.Contains('*') || pattern.Contains('?'))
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

        var formats = BenchmarkFormatCandidates
            .Select(token => (Token: token, Encoder: EncoderRegistry.Default.Resolve(token)))
            .Where(f => f.Encoder is not null)
            .Select(f => (f.Token, EncoderName: f.Encoder!.Name))
            .ToList();

        if (formats.Count == 0)
        {
            Console.Error.WriteLine("error: no output encoders are registered");
            return 2;
        }

        string resolvedOutputDirectory = outputDirectory ?? Path.Combine(
            Directory.GetCurrentDirectory(), $"mige-benchmark-{DateTime.Now:yyyyMMdd-HHmmss}");
        Directory.CreateDirectory(resolvedOutputDirectory);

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

            foreach (var (token, _) in formats)
            {
                string baseName = Path.GetFileNameWithoutExtension(inputFile);
                string outputPath = Path.Combine(inputOutputDir, $"{baseName}.{token}");
                items.Add(new BenchmarkWorkItem(inputFile, token, outputPath));
            }
        }

        var stopwatch = Stopwatch.StartNew();
        WriteProgressLine(0, items.Count, stopwatch.Elapsed);

        int completed = 0;
        var progress = new Progress<BenchmarkResultEntry>(e =>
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

        var runner = new BenchmarkRunner();
        IReadOnlyList<BenchmarkResultEntry> results = runner.Run(
            items, options: null, progress, cancellationToken: default);

        stopwatch.Stop();
        lock (ConsoleLock)
        {
            ClearProgressLine();
        }

        bool multipleInputs = inputFiles.Count > 1;
        PrintBenchmarkTable(results, multipleInputs);

        int failedCount = results.Count(r => !r.Success);
        Console.WriteLine();
        Console.WriteLine(
            $"benchmarked {results.Count - failedCount}/{results.Count} conversion(s) in " +
            $"{FormatElapsed(stopwatch.Elapsed)}" + (failedCount > 0 ? $", {failedCount} failed" : string.Empty));
        Console.WriteLine($"output written to {resolvedOutputDirectory}");

        return failedCount > 0 ? 1 : 0;
    }

    private static void PrintBenchmarkTable(IReadOnlyList<BenchmarkResultEntry> results, bool includeInputColumn)
    {
        string[] headers = includeInputColumn
            ? ["Input", "File Type", "File Size", "Processing Time"]
            : ["File Type", "File Size", "Processing Time"];

        var rows = results.Select(r =>
        {
            string sizeCell = r.Success ? FormatSize(r.OutputSizeBytes!.Value) : "ERROR";
            string timeCell = FormatDuration(r.Elapsed);
            return includeInputColumn
                ? new[] { Path.GetFileName(r.Item.InputPath), r.EncoderName, sizeCell, timeCell }
                : new[] { r.EncoderName, sizeCell, timeCell };
        }).ToList();

        var widths = headers.Select((h, i) => Math.Max(h.Length, rows.Count == 0 ? 0 : rows.Max(r => r[i].Length)))
            .ToArray();

        Console.WriteLine();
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

    private static string FormatDuration(TimeSpan elapsed) =>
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
    /// Computes the destination path for a single file in a wildcard batch:
    /// same base name as the source, re-extensioned to <paramref name="format"/>,
    /// placed in <paramref name="outputDirectory"/> if given (otherwise next to
    /// the source file). If that would keep the source file's original
    /// extension unchanged, an "-m" suffix is inserted to avoid overwriting it.
    /// </summary>
    private static string ComputeOutputPath(string inputFile, string? outputDirectory, string format)
    {
        string baseName = Path.GetFileNameWithoutExtension(inputFile);
        string sourceExtension = Path.GetExtension(inputFile).TrimStart('.');
        string targetExtension = format.ToLowerInvariant();

        string fileName = string.Equals(sourceExtension, targetExtension, StringComparison.OrdinalIgnoreCase)
            ? $"{baseName}-m.{targetExtension}"
            : $"{baseName}.{targetExtension}";

        string directory = outputDirectory ?? Path.GetDirectoryName(Path.GetFullPath(inputFile)) ?? ".";
        return Path.Combine(directory, fileName);
    }

    private static void ReportProgress(BatchProgressEvent e, Stopwatch stopwatch)
    {
        lock (ConsoleLock)
        {
            if (e.Error is not null)
            {
                ClearProgressLine();
                Console.Error.WriteLine($"error: {Path.GetFileName(e.Item.InputPath)}: {e.Error.Message}");
            }
            WriteProgressLine(e.Completed, e.Total, stopwatch.Elapsed);
        }
    }

    private static void WriteProgressLine(int completed, int total, TimeSpan elapsed)
    {
        double fraction = total == 0 ? 1.0 : (double)completed / total;
        int filled = (int)Math.Round(ProgressBarWidth * fraction);
        string bar = new string('#', filled) + new string(' ', ProgressBarWidth - filled);
        Console.Write($"\r[{bar}] {completed}/{total} ({fraction * 100:0}%) elapsed {FormatElapsed(elapsed)}");
    }

    private static void ClearProgressLine()
    {
        Console.Write("\r" + new string(' ', 100) + "\r");
    }

    private static string FormatElapsed(TimeSpan elapsed) =>
        $"{(int)elapsed.TotalMinutes:00}:{elapsed.Seconds:00}";

    private static void RegisterBuiltIns()
    {
        DecoderRegistry.Default.Register(new DngImageDecoder());
        DecoderRegistry.Default.Register(new LibRawImageDecoder());
        DecoderRegistry.Default.Register(new HeifImageDecoder());

        EncoderRegistry.Default.Register(new JpegImageEncoder());
        EncoderRegistry.Default.Register(new PngImageEncoder());
        EncoderRegistry.Default.Register(new WebPImageEncoder());
        EncoderRegistry.Default.Register(new TiffImageEncoder());
        EncoderRegistry.Default.Register(new JpegliImageEncoder());
        EncoderRegistry.Default.Register(new AvifImageEncoder());
        EncoderRegistry.Default.Register(new JpegXlImageEncoder());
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
        Console.Error.WriteLine("usage: mige <input> <output> [--format <fmt>]");
        Console.Error.WriteLine("       mige <input-glob> [output-dir] --format <fmt>");
        Console.Error.WriteLine("       mige benchmark <input> [input2 ...] [--output-dir <dir>]");
        Console.Error.WriteLine();
        Console.Error.WriteLine("  <input>          path to the source image (e.g. photo.dng)");
        Console.Error.WriteLine("  <output>         path to write the converted image to (e.g. out.jpg)");
        Console.Error.WriteLine("  --format <fmt>   override the output format instead of inferring");
        Console.Error.WriteLine("                   it from <output>'s extension (e.g. --format webp)");
        Console.Error.WriteLine();
        Console.Error.WriteLine("wildcard mode: when <input> contains * or ? (e.g. photos\\*.dng), every");
        Console.Error.WriteLine("matching file is converted concurrently through an internal queue, with");
        Console.Error.WriteLine("progress shown as a live progress bar. --format is required in this mode.");
        Console.Error.WriteLine("[output-dir], if given, must be an existing directory; each converted file");
        Console.Error.WriteLine("keeps its source base name there. If omitted, files are written next to");
        Console.Error.WriteLine("their source. If the resulting extension matches the source file's own");
        Console.Error.WriteLine("extension, an '-m' suffix is inserted (e.g. photo.tif -> photo-m.tif) so");
        Console.Error.WriteLine("the original is never overwritten.");
        Console.Error.WriteLine();
        Console.Error.WriteLine("benchmark mode: converts each <input> (literal file or wildcard, one or");
        Console.Error.WriteLine("more) to every built-in output format, one conversion at a time (no");
        Console.Error.WriteLine("concurrency, so timings are comparable), then prints a results table of");
        Console.Error.WriteLine("File Type, File Size, and Processing Time. [--output-dir <dir>], if given,");
        Console.Error.WriteLine("is created if missing; otherwise a fresh .\\mige-benchmark-<timestamp>\\");
        Console.Error.WriteLine("directory is created under the current directory. Each input file gets its");
        Console.Error.WriteLine("own subfolder holding one output file per format.");
        Console.Error.WriteLine();
        Console.Error.WriteLine("built-in decoders: dng, tif/tiff (DNG-flavored), " +
            "cr2/cr3/nef/arw/raf/rw2/orf/pef/... (LibRaw, needs dcraw_emu on PATH), " +
            "heic/heif/hif (needs heif-dec on PATH)");
        Console.Error.WriteLine("built-in encoders: jpg/jpeg, png, webp, tif/tiff (uncompressed), " +
            "jpegli (needs cjpegli on PATH), avif (needs avifenc on PATH), " +
            "jxl (needs cjxl on PATH)");
    }
}
