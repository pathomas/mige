using System.Threading.Channels;

namespace Mige.Core;

/// <summary>
/// A single input/output pair to be converted as part of a batch.
/// </summary>
/// <param name="InputPath">Path to the source image.</param>
/// <param name="OutputPath">Path to write the converted image to.</param>
public readonly record struct BatchWorkItem(string InputPath, string OutputPath);

/// <summary>
/// Reported after each work item finishes (successfully or not), so a host
/// (CLI, GUI, ...) can render progress however it likes without
/// <see cref="BatchConverter"/> knowing anything about UI. With more than one
/// worker, events arrive in no guaranteed order: neither that of the items nor
/// that of <paramref name="Completed"/>.
/// </summary>
/// <param name="Item">The work item that just finished.</param>
/// <param name="Completed">
/// Number of work items finished so far (including this one). In a batch
/// that runs to the end, each value from 1 to <paramref name="Total"/> is
/// reported once, but a higher one can arrive first.
/// </param>
/// <param name="Total">Total number of work items in the batch.</param>
/// <param name="Error">Null on success, otherwise the exception that caused the item to fail.</param>
public sealed record BatchProgressEvent(BatchWorkItem Item, int Completed, int Total, Exception? Error)
{
    /// <summary>True if this item converted successfully.</summary>
    public bool Success => Error is null;
}

/// <summary>
/// The outcome of a full batch run: how many items were requested, and the
/// failures (if any) encountered along the way. Successful items are not
/// listed individually — callers that need per-item detail should use the
/// <see cref="BatchProgressEvent"/> stream instead.
/// </summary>
/// <param name="Total">Total number of work items processed.</param>
/// <param name="Failures">
/// Work items that failed, paired with the exception that caused the failure, in
/// no guaranteed order.
/// </param>
public sealed record BatchResult(int Total, IReadOnlyList<(BatchWorkItem Item, Exception Error)> Failures)
{
    /// <summary>Number of work items that converted successfully.</summary>
    public int Succeeded => Total - Failures.Count;
}

/// <summary>
/// Converts many files concurrently through an internal queue, using
/// <see cref="ImageConverter"/> under the hood for each item. Isolates
/// per-item failures — one bad file doesn't abort the rest of the batch —
/// and reports progress via <see cref="IProgress{T}"/> so hosts can render
/// their own UI (a CLI progress bar, a GUI list, ...).
/// </summary>
public sealed class BatchConverter(DecoderRegistry decoders, EncoderRegistry encoders)
{
    /// <summary>Convenience constructor using the process-wide default registries.</summary>
    public BatchConverter() : this(DecoderRegistry.Default, EncoderRegistry.Default)
    {
    }

    /// <summary>
    /// Converts every item in <paramref name="items"/> concurrently, using up
    /// to <paramref name="maxDegreeOfParallelism"/> worker tasks pulling from
    /// an internal queue. Per-item conversion failures are caught and
    /// recorded rather than propagated, so the rest of the batch keeps
    /// running.
    /// </summary>
    /// <param name="items">
    /// The input/output pairs to convert. The output paths must be distinct, and
    /// none may be the input of another item: items run at the same time and in no
    /// guaranteed order, and this is not checked.
    /// </param>
    /// <param name="format">
    /// The output format to encode every item as (e.g. "jpg"). All items in a
    /// batch share the same target format.
    /// </param>
    /// <param name="options">Shared encode options for every item, or defaults if null.</param>
    /// <param name="maxDegreeOfParallelism">
    /// Maximum number of items converted at once. Capped to the number of
    /// items so small batches don't spin up idle workers.
    /// </param>
    /// <param name="progress">
    /// Optional progress sink, invoked once per finished item (success or
    /// failure) from whichever worker finished it — implementations must be
    /// safe to call concurrently from multiple threads.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels remaining, not-yet-started items. Items under way are finished
    /// first; then the call throws and returns no result.
    /// </param>
    /// <param name="diagnostics">
    /// Optional sink for non-fatal notes about single items (see
    /// <see cref="ImageConverter.Convert"/>); each note names its file. Called
    /// from the workers, so it must be safe to call concurrently from multiple
    /// threads; notes of different items arrive in no guaranteed order, but
    /// before the progress event of their own item. It must not throw: that
    /// would record a finished item as failed.
    /// </param>
    /// <param name="allImages">
    /// Convert every image of a file that holds several (<see cref="ImageConverter.ConvertAll"/>), to numbered names. An
    /// item fails, with nothing written, when a numbered name exists or is the input or output of another item, also one
    /// that differs only in case.
    /// </param>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was cancelled.
    /// </exception>
    public async Task<BatchResult> ConvertBatchAsync(
        IReadOnlyList<BatchWorkItem> items,
        string format,
        EncodeOptions? options = null,
        int maxDegreeOfParallelism = 1,
        IProgress<BatchProgressEvent>? progress = null,
        CancellationToken cancellationToken = default,
        Action<string>? diagnostics = null,
        bool allImages = false)
    {
        if (items.Count == 0)
        {
            return new BatchResult(0, []);
        }

        int workerCount = Math.Clamp(maxDegreeOfParallelism, 1, items.Count);
        var channel = Channel.CreateUnbounded<BatchWorkItem>();
        foreach (var item in items)
        {
            channel.Writer.TryWrite(item);
        }
        channel.Writer.Complete();

        var converter = new ImageConverter(decoders, encoders);
        // Every planned path first, so that no numbered name takes one.
        var claimed = new HashSet<string>(
            allImages ? items.SelectMany(item => new[] { item.InputPath, item.OutputPath }).Select(Path.GetFullPath) : [],
            StringComparer.OrdinalIgnoreCase);
        int completed = 0;
        var failures = new List<(BatchWorkItem, Exception)>();
        var failuresLock = new object();

        // Task.Run, not a bare async call: the queue is already full, so reading it never suspends, and a worker
        // started on this thread would convert every item before the next worker was even created.
        var workers = Enumerable.Range(0, workerCount).Select(_ => Task.Run(WorkAsync));
        await Task.WhenAll(workers);

        return new BatchResult(items.Count, failures);

        bool Claim(BatchWorkItem item, string path)
        {
            if (path == item.OutputPath) return true;
            lock (claimed)
            {
                return !Path.Exists(path) && claimed.Add(Path.GetFullPath(path));
            }
        }

        async Task WorkAsync()
        {
            await foreach (var item in channel.Reader.ReadAllAsync(cancellationToken))
            {
                Exception? error = null;
                try
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    if (allImages)
                    {
                        converter.ConvertAll(item.InputPath, item.OutputPath, format, options, diagnostics, path => Claim(item, path));
                    }
                    else
                    {
                        converter.Convert(item.InputPath, item.OutputPath, format, options, diagnostics);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
                {
                    // Isolate per-item failures (a bad/corrupt source file, a
                    // codec-specific decode error, missing external tool,
                    // etc.) so one file can't abort the rest of the batch.
                    error = ex;
                }

                if (error is not null)
                {
                    lock (failuresLock)
                    {
                        failures.Add((item, error));
                    }
                }

                int nowCompleted = Interlocked.Increment(ref completed);
                progress?.Report(new BatchProgressEvent(item, nowCompleted, items.Count, error));
            }
        }
    }
}
