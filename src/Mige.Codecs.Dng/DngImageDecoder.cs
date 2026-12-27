using DngSharp.Dng.Sdk;
using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Codecs.LosslessJpeg;
using DngSharp.Dng.Sdk.Errors;
using DngSharp.Dng.Sdk.Jxl;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng.Develop;
using Mige.Core;

namespace Mige.Codecs.Dng;

/// <summary>
/// Decodes DNG (and DNG-flavored TIFF) raw files into a fully-rendered
/// <see cref="DecodedImage"/> with dngSharp's <see cref="DngRenderer"/>, the
/// render chain dngSharp checks against Adobe's native <c>dng_validate</c>:
/// <see cref="DngRenderer.Prepare"/> (decode, opcode lists 1–3, linearize,
/// demosaic, crop, transparency and semantic masks) on the CPU, then the colour
/// render (camera profile, exposure ramp, tone curve, look tables, gain map,
/// RGB tables) on <see cref="RenderBackend"/>, then the image is turned upright
/// for its orientation.
///
/// <para>The colour render runs on the GPU when a GPU backend is passed in and
/// it accepts the file (<see cref="IRenderBackend.CanRender"/>); otherwise, or
/// when the GPU render fails, it runs on the CPU. Output is the same within a
/// couple of 8-bit codes either way.</para>
///
/// <para>When <see cref="DecodeContext.BitDepth"/> asks for 16 bits, the colour render always
/// runs on the CPU, since a GPU backend returns 8 bits only; the backend is not
/// called, so it opens no device, and one note per decoder says so.</para>
/// </summary>
public sealed class DngImageDecoder : IImageDecoder
{
    private readonly IRenderBackend? _accelerated;
    private readonly Action<string>? _diagnostics;
    private readonly DngDecodeOptions _options;
    private int _cpuFor16BitsNoted; // 1 once noted; workers share the decoder

    /// <summary>CPU-only decoder.</summary>
    public DngImageDecoder()
        : this(acceleratedBackend: null, diagnostics: null)
    {
    }

    /// <param name="acceleratedBackend">
    /// Optional backend tried before the CPU (e.g. dngSharp's GPU backend). Must
    /// be safe to call from several threads at once: batch mode decodes files
    /// in parallel.
    /// </param>
    /// <param name="diagnostics">
    /// Optional sink for non-fatal notes: parts of the file dngSharp skipped,
    /// accelerated renders that failed and fell back to the CPU, 16-bit renders
    /// that leave the accelerated backend out, and Camera Raw settings that could
    /// not be read or applied.
    /// </param>
    /// <param name="options">
    /// Render and develop options; null for <see cref="DngDecodeOptions.Default"/>,
    /// which renders exactly as dngSharp does with default settings.
    /// </param>
    public DngImageDecoder(IRenderBackend? acceleratedBackend, Action<string>? diagnostics = null, DngDecodeOptions? options = null)
    {
        _accelerated = acceleratedBackend;
        _diagnostics = diagnostics;
        _options = options ?? DngDecodeOptions.Default;
    }

    public string Name => "Dng";

    /// <summary>The accelerated backend, or null when this decoder renders on the CPU only.</summary>
    public IRenderBackend? RenderBackend => _accelerated;

    public bool CanDecode(string path)
    {
        string ext = Path.GetExtension(path);
        return ext.Equals(".dng", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tif", StringComparison.OrdinalIgnoreCase)
            || ext.Equals(".tiff", StringComparison.OrdinalIgnoreCase);
    }

    public bool CanDecode(ReadOnlySpan<byte> header)
    {
        // TIFF magic: "II*\0" (little-endian) or "MM\0*" (big-endian). DNG is
        // a TIFF-structured format, so this is the same sniff for both.
        if (header.Length < 4) return false;
        bool little = header[0] == 'I' && header[1] == 'I' && header[2] == 42 && header[3] == 0;
        bool big = header[0] == 'M' && header[1] == 'M' && header[2] == 0 && header[3] == 42;
        return little || big;
    }

    public DecodedImage Decode(Stream stream) => Decode(stream, new DecodeContext());

    /// <summary>
    /// Decodes and renders <paramref name="stream"/>. With develop processing enabled
    /// (<see cref="DngDecodeOptions.DevelopEnabled"/>) the Camera Raw settings come from the
    /// <c>&lt;name&gt;.xmp</c> sidecar next to <see cref="DecodeContext.SourcePath"/> when there is one,
    /// otherwise from the XMP embedded in the file, with <see cref="DngDecodeOptions.Overrides"/> on top.
    /// The image has <see cref="DecodeContext.BitDepth"/> bits per sample.
    /// </summary>
    public DecodedImage Decode(Stream stream, DecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        // Each note at most once per file: a step or the plan may report the same problem twice.
        // With a source path every note names the file, since batch mode interleaves files.
        var noted = new HashSet<string>(StringComparer.Ordinal);
        string prefix = string.IsNullOrEmpty(context.SourcePath) ? "Dng decoder: " : $"Dng decoder: {Path.GetFileName(context.SourcePath)}: ";
        void Note(string message)
        {
            if (_diagnostics is { } sink && noted.Add(message)) sink(prefix + message);
        }

        var (prepared, settings, options) = Load(stream, context, Note);
        if (context.BitDepth == 16 && _accelerated is not null && Interlocked.Exchange(ref _cpuFor16BitsNoted, 1) == 0)
        {
            Note("16-bit output renders on the CPU, for every file in this run; GPU rendering is 8-bit only");
        }

        return DngDevelop.Render(prepared, settings, options, _accelerated, Note, context.BitDepth);
    }

    /// <summary>What <see cref="Decode(Stream, DecodeContext)"/> renders: the prepared file, its settings and the options.</summary>
    internal (PreparedNegative Negative, DevelopSettings Settings, DngDecodeOptions Options) Load(Stream stream, DecodeContext context, Action<string> note)
    {
        var prepared = DngDevelop.Prepare(stream, out bool floatingPoint);
        var settings = _options.DevelopEnabled ? XmpSidecar.ReadSettings(context.SourcePath, prepared.Xmp, floatingPoint, note) : DevelopSettings.Empty;

        // The file name seeds the grain; a stream with no path keeps the caller's SourceName.
        var options = string.IsNullOrEmpty(context.SourcePath) ? _options
            : _options with { SourceName = Path.GetFileName(context.SourcePath) };
        return (prepared, settings, options);
    }

    // dngSharp reports most damage as DngException, but truncated or corrupt data also
    // surfaces as InvalidOperationException, AggregateException (parallel tile decode),
    // IndexOutOfRangeException and the like. All of those mean "this file cannot be read".
    // Cancellation and out-of-memory are not file problems and propagate unchanged.
    internal static bool IsUnreadableFile(Exception ex) =>
        ex is not (OperationCanceledException or OutOfMemoryException or MigeConversionException)
        && !(ex is AggregateException agg && agg.Flatten().InnerExceptions.Any(e => e is OperationCanceledException or OutOfMemoryException));

    internal static MigeConversionException ToConversionException(Exception ex)
    {
        // Parallel tile decode wraps DngExceptions in an AggregateException; report the first one
        // exactly as a bare DngException.
        var first = ex is AggregateException agg
            ? agg.Flatten().InnerExceptions.ToList() is { Count: > 0 } all && all.All(e => e is DngException) ? all[0] : null
            : ex as DngException;
        return first is not null
            ? new MigeConversionException($"Dng decoder: {first.Message}", ex)
            : new MigeConversionException($"Dng decoder: could not read the file: {ex.GetType().Name}: {ex.Message}", ex);
    }

    internal static CodecRegistry CreateCodecRegistry()
    {
        var registry = new CodecRegistry();
        registry.Register(new UncompressedDecoder());
        registry.Register(new DeflateDecoder());
        registry.Register(new LosslessJpegDecoder());
        if (JxlDecoder.IsAvailable) registry.Register(new JxlDecoder());
        return registry;
    }
}
