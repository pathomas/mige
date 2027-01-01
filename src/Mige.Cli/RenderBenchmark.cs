using System.Diagnostics;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Common;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;

namespace Mige.Cli;

/// <summary>The colour-render times of one benchmark input.</summary>
/// <param name="Cpu">Median time on the CPU, or null when it did not render the input.</param>
/// <param name="Gpu">Median time on the GPU, or null when the GPU did not do every render itself.</param>
/// <param name="GpuReason">Why <paramref name="Gpu"/> is null (or both are), in a word or two.</param>
/// <param name="CpuReason">Why <paramref name="Cpu"/> alone is null.</param>
internal sealed record RenderTimes(TimeSpan? Cpu, TimeSpan? Gpu, string? GpuReason = null, string? CpuReason = null)
{
    /// <summary>CPU time over GPU time (above 1 the GPU is faster), or null without both.</summary>
    public double? SpeedUp => Cpu is { } cpu && Gpu is { } gpu && gpu > TimeSpan.Zero ? cpu / gpu : null;
}

/// <summary>
/// Times the DNG colour render on the CPU and on the GPU for benchmark mode, with the settings the
/// conversion renders with, at the depth and in the colour space asked for. Only the render
/// call is timed (on the GPU with its upload and download), not <see cref="DngDevelop.Prepare(Stream)"/>,
/// rotation, post-render steps or encoding. Each side renders untimed for <see cref="WarmUp"/>, at least once,
/// for device start-up, kernel compilation and the JIT, then <see cref="Repeats"/> times for the median.
/// </summary>
internal static class RenderBenchmark
{
    /// <summary>
    /// The least time each side warms up. A count will not do: with a GPU the conversions never ran the CPU
    /// render, and on a 1-megapixel file the JIT needs about ten renders to reach its final code.
    /// </summary>
    internal static readonly TimeSpan WarmUp = TimeSpan.FromSeconds(1);

    /// <summary>Timed renders on each side; odd, so that the median is one of them.</summary>
    internal const int Repeats = 3;

    internal const string NotADng = "not a DNG";
    private const string OutOfMemory = "out of memory";
    private const string Failed = "failed";

    internal static readonly string[] Headers = ["Input", "CPU Render", "GPU Render", "Speed-up"];

    /// <summary>The table's rows, or none when no input is a DNG.</summary>
    internal static List<string[]> Rows(IReadOnlyList<(string Input, RenderTimes Times)> inputs) =>
        inputs.All(i => i.Times.GpuReason == NotADng) ? [] : [.. inputs.Select(i => Row(i.Input, i.Times))];

    internal static string[] Row(string input, RenderTimes times) =>
    [
        input,
        Cell(times.Cpu, times.CpuReason),
        Cell(times.Gpu, times.GpuReason),
        times.SpeedUp is { } speedUp ? $"{speedUp:0.0}x" : "-",
    ];

    private static string Cell(TimeSpan? time, string? reason) =>
        time is { } t ? Program.FormatDuration(t) : reason is null ? "-" : $"- ({reason})";

    /// <summary>Prepares the file at <paramref name="path"/> once and times its renders. Never throws for a bad file.</summary>
    /// <param name="path">The input file.</param>
    /// <param name="decoders">Where the conversion finds its decoder; only a <see cref="DngImageDecoder"/> has a colour render to time.</param>
    /// <param name="note">Receives why a render that was tried failed.</param>
    /// <param name="warmUp">Null for <see cref="WarmUp"/>.</param>
    /// <param name="bitDepth">The depth to render at, 8 or 16.</param>
    /// <param name="space">The colour space to render into.</param>
    internal static RenderTimes Measure(string path, DecoderRegistry decoders, Action<string> note, TimeSpan? warmUp = null, int bitDepth = 8, RgbColorSpace space = RgbColorSpace.Srgb)
    {
        string reason = "unreadable";
        try
        {
            if (decoders.Resolve(path) is not DngImageDecoder dng) return new RenderTimes(null, null, NotADng);

            using var stream = File.OpenRead(path);
            // The decoder of the DNGs claims .tif by name. A .dng without the signature is damaged, which Load reports.
            if (!dng.CanDecode(stream) && !Path.GetExtension(path).Equals(".dng", StringComparison.OrdinalIgnoreCase))
                return new RenderTimes(null, null, NotADng);

            // The conversions have already given the notes about the file and its settings.
            var (negative, settings, options) = dng.Load(stream, new DecodeContext(Path.GetFullPath(path)), _ => { });
            reason = Failed;
            var plan = DngDevelop.Plan(negative, settings, options);
            return Measure(plan.Negative, plan.Settings, dng.RenderBackend, message => note($"{Path.GetFileName(path)}: {message}"), warmUp, bitDepth, space);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            note($"{Path.GetFileName(path)}: colour render not timed: {ex.Message}");
            return new RenderTimes(null, null, reason);
        }
    }

    /// <summary>Times the renders of a prepared negative, which is not changed. A side that fails does not lose the other's time.</summary>
    internal static RenderTimes Measure(PreparedNegative negative, RenderSettings settings, IRenderBackend? gpu, Action<string> note, TimeSpan? warmUp = null, int bitDepth = 8, RgbColorSpace space = RgbColorSpace.Srgb)
    {
        settings = DngDevelop.In(space, settings);
        var (gpuTime, gpuReason) = MeasureGpu(negative, settings, gpu, note, warmUp ?? WarmUp, bitDepth, space);
        try
        {
            return new RenderTimes(MedianTime(() => Render(negative, settings, null, bitDepth, space), warmUp ?? WarmUp), gpuTime, gpuReason);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            note($"CPU render not timed: {ex.Message}");
            return new RenderTimes(null, gpuTime, gpuReason, Failed);
        }
    }

    /// <summary>
    /// One colour render as <see cref="DngDevelop.Render"/> does it, on <paramref name="gpu"/> or, without one, on the
    /// CPU: with the curve of the space, and with the roll-off of an HDR profile.
    /// </summary>
    /// <param name="settings">Those for <paramref name="space"/> (<see cref="DngDevelop.In"/>).</param>
    internal static Array Render(PreparedNegative negative, RenderSettings settings, IRenderBackend? gpu, int bitDepth, RgbColorSpace space)
    {
        bool ownCurve = DngDevelop.HasOwnCurve(space);
        if (bitDepth != 16 && !ownCurve) return gpu?.RenderRgb8(negative, settings) ?? DngDevelop.RenderCpu8(negative, settings);

        ushort[] rgb = gpu?.RenderRgb16(negative, settings) ?? DngDevelop.RenderCpu16(negative, settings);
        if (!ownCurve) return rgb;
        var bounds = negative.Stage3.Bounds;
        DecodedImage image = ColorConversion.FromSrgbCurve(new DecodedImage((int)bounds.W, (int)bounds.H, rgb), space, bitDepth);
        return bitDepth == 16 ? image.Pixels16 : image.Pixels;
    }

    // Calls the backend directly: DngDevelop would fall back to the CPU, and its time would pass for the GPU's.
    private static (TimeSpan? Time, string? Reason) MeasureGpu(PreparedNegative negative, RenderSettings settings, IRenderBackend? gpu, Action<string> note, TimeSpan warmUp, int bitDepth, RgbColorSpace space)
    {
        if (gpu is null) return (null, "GPU off");
        try
        {
            // DngDevelop keeps HDR output off the backend, so no time is taken for it, although the backend accepts it.
            bool hdr = DngRenderer.IsHdrOutput(negative, settings);
            // The conversions ran first, so a file too large for the device has usually failed on it already.
            if (!hdr && gpu is GpuDngRenderBackend limited && limited.IsOverMemoryLimit(negative, settings))
                return (null, OutOfMemory);
            if (!hdr && gpu.CanRender(negative, settings)) return (MedianTime(() => Render(negative, settings, gpu, bitDepth, space), warmUp), null);

            if (gpu is GpuDngRenderBackend { IsAvailable: false }) return (null, "no device");
            return (null, hdr ? "HDR profile" : "declined");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            note($"{gpu.Name} render not timed: {ex.Message}");
            return (null, DeviceMemoryLimit.IsOutOfDeviceMemory(ex) ? OutOfMemory : Failed);
        }
    }

    private static TimeSpan MedianTime(Func<Array> render, TimeSpan warmUp)
    {
        long start = Stopwatch.GetTimestamp();
        do render();
        while (Stopwatch.GetElapsedTime(start) < warmUp);

        var times = new TimeSpan[Repeats];
        for (int i = 0; i < Repeats; i++)
        {
            start = Stopwatch.GetTimestamp();
            render();
            times[i] = Stopwatch.GetElapsedTime(start);
        }

        return Median(times);
    }

    /// <summary>The middle one of an odd number of times.</summary>
    internal static TimeSpan Median(IReadOnlyList<TimeSpan> times) => times.Order().ElementAt(times.Count / 2);
}
