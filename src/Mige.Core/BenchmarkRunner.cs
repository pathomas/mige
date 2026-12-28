using System.Diagnostics;

namespace Mige.Core;

/// <summary>
/// A single (input, target format) conversion to run as part of a benchmark.
/// </summary>
/// <param name="InputPath">Path to the source image.</param>
/// <param name="Format">The output format token to encode as (e.g. "jpg").</param>
/// <param name="OutputPath">Path to write the converted image to.</param>
/// <param name="Options">Encode options for this item, or null for those of the run.</param>
public readonly record struct BenchmarkWorkItem(string InputPath, string Format, string OutputPath, EncodeOptions? Options = null);

/// <summary>
/// Reported once for each finished benchmark item, so a host (CLI, GUI, ...)
/// can render a live progress indicator and/or a final results table.
/// </summary>
/// <param name="Item">The work item that just finished.</param>
/// <param name="EncoderName">Human-readable name of the encoder that handled <see cref="Item"/>.Format.</param>
/// <param name="OutputSizeBytes">The written output file's size in bytes, or null if the conversion failed.</param>
/// <param name="Elapsed">Wall-clock time spent on this single conversion (decode + encode + write).</param>
/// <param name="Error">Null on success, otherwise the exception that caused the item to fail.</param>
/// <param name="OutputBitDepth">The bits per sample of the written file, or null if the conversion failed.</param>
public sealed record BenchmarkResultEntry(
    BenchmarkWorkItem Item, string EncoderName, long? OutputSizeBytes, TimeSpan Elapsed, Exception? Error, int? OutputBitDepth = null)
{
    /// <summary>True if this item converted successfully.</summary>
    public bool Success => Error is null;
}

/// <summary>
/// Runs a set of (input, format) conversions <b>sequentially</b> — by design,
/// unlike <see cref="BatchConverter"/> — since benchmark timing is only
/// meaningful if conversions aren't contending with each other for CPU or
/// external-process slots. Isolates per-item failures (e.g. a codec's
/// external tool isn't installed) so one bad combination doesn't abort the
/// rest of the run.
/// </summary>
public sealed class BenchmarkRunner(DecoderRegistry decoders, EncoderRegistry encoders)
{
    /// <summary>Convenience constructor using the process-wide default registries.</summary>
    public BenchmarkRunner() : this(DecoderRegistry.Default, EncoderRegistry.Default)
    {
    }

    /// <summary>
    /// Converts every item in <paramref name="items"/> one at a time, timing
    /// each conversion and recording the resulting output file's size.
    /// Per-item failures are caught and recorded (with the elapsed
    /// time-to-failure) rather than propagated, so the rest of the run keeps
    /// going.
    /// </summary>
    /// <param name="items">The (input, format, output) triples to benchmark.</param>
    /// <param name="options">Encode options for every item without its own, or defaults if null.</param>
    /// <param name="progress">
    /// Optional progress sink, invoked once per finished item (success or
    /// failure), always from the calling thread — this runner has no
    /// internal concurrency.
    /// </param>
    /// <param name="cancellationToken">Checked between items; cancels remaining, not-yet-started items.</param>
    /// <param name="diagnostics">
    /// Optional sink for non-fatal notes about single items (see
    /// <see cref="ImageConverter.Convert"/>), always called from the calling
    /// thread. The time it takes counts towards the item. It must not throw:
    /// that would record a finished item as failed.
    /// </param>
    public IReadOnlyList<BenchmarkResultEntry> Run(
        IReadOnlyList<BenchmarkWorkItem> items,
        EncodeOptions? options = null,
        IProgress<BenchmarkResultEntry>? progress = null,
        CancellationToken cancellationToken = default,
        Action<string>? diagnostics = null)
    {
        var converter = new ImageConverter(decoders, encoders);
        var results = new List<BenchmarkResultEntry>(items.Count);

        foreach (var item in items)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string encoderName = encoders.Resolve(item.Format)?.Name ?? item.Format;
            var stopwatch = Stopwatch.StartNew();
            Exception? error = null;
            long? size = null;
            int? bitDepth = null;
            try
            {
                int written = converter.Convert(item.InputPath, item.OutputPath, item.Format, item.Options ?? options, diagnostics);
                size = new FileInfo(item.OutputPath).Length;
                bitDepth = written;
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
            {
                // Isolate per-item failures so one bad file/format
                // combination (corrupt source, missing external codec tool,
                // etc.) doesn't abort the rest of the benchmark.
                error = ex;
            }
            stopwatch.Stop();

            var entry = new BenchmarkResultEntry(item, encoderName, size, stopwatch.Elapsed, error, bitDepth);
            results.Add(entry);
            progress?.Report(entry);
        }

        return results;
    }
}
