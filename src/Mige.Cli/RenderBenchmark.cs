using System.Diagnostics;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;

namespace Mige.Cli;

/// <summary>The colour-render times of one benchmark input.</summary>
/// <param name="Cpu">Median time on the CPU, or null when the input was not rendered.</param>
/// <param name="Gpu">Median time on the GPU, or null when the GPU did not do every render itself.</param>
/// <param name="GpuReason">Why <paramref name="Gpu"/> is null, in a word or two.</param>
internal sealed record RenderTimes(TimeSpan? Cpu, TimeSpan? Gpu, string? GpuReason = null)
{
    /// <summary>CPU time over GPU time (above 1 the GPU is faster), or null without both.</summary>
    public double? SpeedUp => Cpu is { } cpu && Gpu is { } gpu && gpu > TimeSpan.Zero ? cpu / gpu : null;
}

/// <summary>
/// Times the DNG colour render on the CPU and on the GPU for benchmark mode, with the settings the
/// conversion renders with. Only the render call is timed (on the GPU with its upload and download), not
/// <see cref="DngDevelop.Prepare(Stream)"/>, rotation, post-render steps or encoding. Each side renders
/// <see cref="WarmUps"/> time untimed, for device start-up, kernel compilation and the JIT, then
/// <see cref="Repeats"/> times for the median.
/// </summary>
internal static class RenderBenchmark
{
    internal const int WarmUps = 1;
    internal const int Repeats = 3;

    internal static readonly string[] Headers = ["Input", "CPU Render", "GPU Render", "Speed-up"];

    internal static string[] Row(string input, RenderTimes times) =>
    [
        input,
        times.Cpu is { } cpu ? Program.FormatDuration(cpu) : "-",
        times.Gpu is { } gpu ? Program.FormatDuration(gpu) : times.GpuReason is { } reason ? $"- ({reason})" : "-",
        times.SpeedUp is { } speedUp ? $"{speedUp:0.0}x" : "-",
    ];

    /// <summary>Prepares the file at <paramref name="path"/> once and times its renders. Never throws for a bad file.</summary>
    /// <param name="path">The input file.</param>
    /// <param name="decoders">Where the conversion finds its decoder; only a <see cref="DngImageDecoder"/> has a colour render to time.</param>
    /// <param name="note">Receives why a render that was tried failed.</param>
    internal static RenderTimes Measure(string path, DecoderRegistry decoders, Action<string> note)
    {
        try
        {
            if (decoders.Resolve(path) is not DngImageDecoder dng) return new RenderTimes(null, null, "not a DNG");

            using var stream = File.OpenRead(path);
            // The conversions have already given the notes about the file and its settings.
            var (negative, settings, options) = dng.Load(stream, new DecodeContext(Path.GetFullPath(path)), _ => { });
            var plan = DngDevelop.Plan(negative, settings, options);
            return Measure(plan.Negative, plan.Settings, dng.RenderBackend, note);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            note($"{Path.GetFileName(path)}: colour render not timed: {ex.Message}");
            return new RenderTimes(null, null, "unreadable");
        }
    }

    /// <summary>Times the renders of a prepared negative, which is not changed.</summary>
    internal static RenderTimes Measure(PreparedNegative negative, RenderSettings settings, IRenderBackend? gpu, Action<string> note)
    {
        var (gpuTime, reason) = MeasureGpu(negative, settings, gpu, note);
        return new RenderTimes(MedianTime(() => DngRenderer.RenderRgb8(negative, settings)), gpuTime, reason);
    }

    // Calls the backend directly: DngDevelop would fall back to the CPU, and its time would pass for the GPU's.
    private static (TimeSpan? Time, string? Reason) MeasureGpu(PreparedNegative negative, RenderSettings settings, IRenderBackend? gpu, Action<string> note)
    {
        if (gpu is null) return (null, "GPU off");
        try
        {
            if (gpu.CanRender(negative, settings)) return (MedianTime(() => gpu.RenderRgb8(negative, settings)), null);
            if (gpu is GpuDngRenderBackend { IsAvailable: false }) return (null, "no device");
            return (null, DngRenderer.IsHdrOutput(negative, settings) ? "HDR profile" : "declined");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            note($"{gpu.Name} render not timed: {ex.Message}");
            return (null, DeviceMemoryLimit.IsOutOfDeviceMemory(ex) ? "out of memory" : "failed");
        }
    }

    private static TimeSpan MedianTime(Func<byte[]> render)
    {
        for (int i = 0; i < WarmUps; i++) render();

        var times = new TimeSpan[Repeats];
        for (int i = 0; i < Repeats; i++)
        {
            long start = Stopwatch.GetTimestamp();
            render();
            times[i] = Stopwatch.GetElapsedTime(start);
        }

        return Median(times);
    }

    internal static TimeSpan Median(IReadOnlyList<TimeSpan> times)
    {
        var sorted = times.Order().ToArray();
        int middle = sorted.Length / 2;
        return sorted.Length % 2 == 1 ? sorted[middle] : (sorted[middle - 1] + sorted[middle]) / 2;
    }
}
