using DngSharp.Dng.Sdk;
using DngSharp.Dng.Sdk.Codecs;
using DngSharp.Dng.Sdk.Codecs.LosslessJpeg;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Errors;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Jxl;
using DngSharp.Dng.Sdk.Primitives;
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
/// </summary>
public sealed class DngImageDecoder : IImageDecoder
{
    private readonly IRenderBackend? _accelerated;
    private readonly Action<string>? _diagnostics;
    private readonly DngDecodeOptions _options;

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
    /// accelerated renders that failed and fell back to the CPU, and Camera Raw
    /// settings that could not be read or applied.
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
    /// </summary>
    public DecodedImage Decode(Stream stream, DecodeContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        PreparedNegative prepared;
        try
        {
            using var dngStream = new DngStream(stream, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
            var container = DngContainer.Parse(dngStream);
            prepared = DngRenderer.Prepare(dngStream, container, CreateCodecRegistry());
        }
        catch (Exception ex) when (IsUnreadableFile(ex))
        {
            throw ToConversionException(ex);
        }

        // Each note at most once per file: a step or the plan may report the same problem twice.
        // With a source path every note names the file, since batch mode interleaves files.
        var noted = new HashSet<string>(StringComparer.Ordinal);
        string prefix = string.IsNullOrEmpty(context.SourcePath) ? "Dng decoder: " : $"Dng decoder: {Path.GetFileName(context.SourcePath)}: ";
        void Note(string message)
        {
            if (_diagnostics is { } sink && noted.Add(message)) sink(prefix + message);
        }

        if (prepared.MaskWarning is { } maskWarning) Note(maskWarning);
        if (prepared.SemanticMaskWarning is { } semanticWarning) Note(semanticWarning);

        var settings = _options.DevelopEnabled ? ReadSettings(prepared, context, Note) : DevelopSettings.Empty;
        if (_options.Overrides is { } overrides) settings = settings.With(overrides);

        var plan = DevelopRenderer.Plan(prepared, settings, _options);
        foreach (string note in plan.Notes) Note(note);
        if (plan.Unapplied.Count > 0) Note($"Camera Raw settings not applied: {string.Join(", ", plan.Unapplied)}");
        if (plan.Unrecognised.Count > 0) Note($"unrecognised Camera Raw settings: {string.Join(", ", plan.Unrecognised)}");

        byte[] rgb = Render(plan.Negative, plan.Settings, Note);

        int width = (int)plan.Negative.Stage3.Bounds.W;
        int height = (int)plan.Negative.Stage3.Bounds.H;
        // Native dng_validate turns the final image upright for its Orientation
        // tag (or the XMP tiff:Orientation fallback); do the same, since the
        // encoders write no orientation metadata.
        var orientation = DngOrientation.FromTiff(plan.Negative.Orientation);
        if (orientation.IsValid && plan.Negative.Orientation != 1)
        {
            (rgb, width, height) = OrientedImage.Rotate(rgb, width, height, 3, orientation);
        }

        // Post-render steps (crop, ...) work on the upright image, as Camera Raw measures them.
        var image = new DecodedImage(width, height, rgb);
        foreach (var step in plan.PostSteps) image = step.Apply(image, Note);
        return image;
    }

    // Settings source order (the caller applies overrides on top): sidecar, then embedded XMP.
    // A sidecar that cannot be read or parsed, or that has no crs: content at all, falls back to the
    // embedded XMP with one note; embedded XMP that cannot be parsed gives no settings with one note.
    // Neither fails the conversion.
    private static DevelopSettings ReadSettings(PreparedNegative prepared, DecodeContext context, Action<string> note)
    {
        if (XmpSidecar.TryRead(context.SourcePath, out byte[] sidecar, out string? sidecarPath, out string? problem))
        {
            string name = Path.GetFileName(sidecarPath)!;
            try
            {
                var parsed = DevelopSettings.Parse(sidecar);
                if (parsed.HasCameraRawContent) return parsed;
                note($"sidecar '{name}' has no Camera Raw settings; using the XMP in the file");
            }
            catch (FormatException ex)
            {
                note($"sidecar '{name}' ignored, using the XMP in the file: {ex.Message}");
            }
        }
        else if (problem is not null)
        {
            note($"{problem}; using the XMP in the file");
        }

        try
        {
            return DevelopSettings.Parse(prepared.Xmp.Span);
        }
        catch (FormatException ex)
        {
            note($"the XMP in the file is not valid, Camera Raw settings ignored: {ex.Message}");
            return DevelopSettings.Empty;
        }
    }

    private byte[] Render(PreparedNegative prepared, RenderSettings settings, Action<string> note)
    {
        if (_accelerated is { } backend && backend.CanRender(prepared, settings))
        {
            try
            {
                return backend.RenderRgb8(prepared, settings);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Typically out of device memory on a very large file. The CPU
                // path has no such limit, so the conversion still succeeds.
                note($"{backend.Name} render failed, using the CPU: {ex.Message}");
            }
        }

        try
        {
            return DngRenderer.RenderRgb8(prepared, settings);
        }
        catch (Exception ex) when (IsUnreadableFile(ex))
        {
            throw ToConversionException(ex);
        }
    }

    // dngSharp reports most damage as DngException, but truncated or corrupt data also
    // surfaces as InvalidOperationException, AggregateException (parallel tile decode),
    // IndexOutOfRangeException and the like. All of those mean "this file cannot be read".
    // Cancellation and out-of-memory are not file problems and propagate unchanged.
    private static bool IsUnreadableFile(Exception ex) =>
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
