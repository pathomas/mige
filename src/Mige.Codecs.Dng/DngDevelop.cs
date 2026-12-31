using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Primitives;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Common;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Codecs.Dng.Develop.Local;
using Mige.Codecs.Dng.Develop.Post;
using Mige.Core;

namespace Mige.Codecs.Dng;

/// <summary>
/// The DNG decoder's develop path as an API: <see cref="Prepare"/> reads a file once, and
/// <see cref="Render"/> renders the prepared negative with given Camera Raw settings, any number of
/// times. <see cref="DngImageDecoder"/> is <see cref="Prepare"/> plus settings selection
/// (<see cref="XmpSidecar.ReadSettings"/>: sidecar or embedded XMP, with Camera Raw's defaults underneath
/// for a floating-point file it never processed) plus <see cref="Render"/>, which applies <see cref="DngDecodeOptions.Overrides"/>.
/// </summary>
public static class DngDevelop
{
    /// <summary>
    /// The text in the note <see cref="Render"/> gives when the backend accepted a render but failed or
    /// skipped it, and the CPU rendered.
    /// </summary>
    public const string GpuFallbackMarker = "using the CPU";

    /// <summary>
    /// Parses the DNG container in <paramref name="dng"/> and runs <see cref="DngRenderer.Prepare"/>
    /// (decode, opcodes, linearize, demosaic, crop, masks). The stream is left open.
    /// </summary>
    /// <exception cref="MigeConversionException">The file cannot be read.</exception>
    public static PreparedNegative Prepare(Stream dng) => Prepare(dng, out _);

    /// <summary>
    /// <see cref="Prepare(Stream)"/>, also giving whether the main image is floating point
    /// (<see cref="DngSource.IsFloatingPoint(DngStream, DngContainer)"/>), read from the same parse, for
    /// <see cref="XmpSidecar.ReadSettings(string?, ReadOnlyMemory{byte}, bool, Action{string})"/>.
    /// </summary>
    /// <exception cref="MigeConversionException">The file cannot be read.</exception>
    public static PreparedNegative Prepare(Stream dng, out bool floatingPoint)
    {
        ArgumentNullException.ThrowIfNull(dng);
        try
        {
            // The signature is read first, so the stream must go back.
            using MemoryStream? copy = dng.CanSeek ? null : SkiaImageReader.CopyRest(dng);
            dng = copy ?? dng;

            // dngSharp would take an ordinary TIFF for linear raw data and render a wrong picture.
            if (!DngSignature.IsDng(dng)) throw new MigeConversionException("Dng decoder: not a DNG, or damaged: no DNGVersion tag was found");

            using var dngStream = new DngStream(dng, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
            var container = DngContainer.Parse(dngStream);
            floatingPoint = DngSource.IsFloatingPoint(dngStream, container);
            return DngRenderer.Prepare(dngStream, container, DngImageDecoder.CreateCodecRegistry());
        }
        catch (Exception ex) when (DngImageDecoder.IsUnreadableFile(ex))
        {
            throw DngImageDecoder.ToConversionException(ex);
        }
    }

    /// <summary>
    /// Plans and renders <paramref name="negative"/> with <paramref name="settings"/>: the colour render
    /// on <paramref name="backend"/> when it accepts the plan (falling back to the CPU, with a note, when
    /// it fails), otherwise on the CPU; then orientation, then the plan's post-render steps.
    /// <paramref name="negative"/> is not changed, so it can be rendered again.
    /// With an HDR profile, what is above white is rolled off.
    /// </summary>
    /// <param name="negative">From <see cref="Prepare"/>.</param>
    /// <param name="settings">
    /// The Camera Raw settings, applied only when <see cref="DngDecodeOptions.DevelopEnabled"/> is true.
    /// <see cref="DngDecodeOptions.Overrides"/> are applied on top here, so they need not be merged in;
    /// <see cref="DevelopSettings.Empty"/> renders with the overrides alone.
    /// </param>
    /// <param name="options">Render and develop options.</param>
    /// <param name="backend">Optional accelerated backend tried before the CPU, at either depth.</param>
    /// <param name="note">
    /// Receives non-fatal notes (mask warnings, the plan's notes, unapplied and unrecognised settings,
    /// GPU fallback, post-step notes), unprefixed and possibly repeated.
    /// </param>
    /// <param name="bitDepth">The bits per sample of the returned image, 8 or 16.</param>
    /// <param name="colorSpace">The colour space of the returned image, into which the colours are rendered.</param>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="bitDepth"/> is neither 8 nor 16.</exception>
    /// <exception cref="MigeConversionException">The file cannot be rendered.</exception>
    public static DecodedImage Render(
        PreparedNegative negative, DevelopSettings settings, DngDecodeOptions options, IRenderBackend? backend, Action<string> note, int bitDepth = 8,
        RgbColorSpace colorSpace = RgbColorSpace.Srgb)
    {
        ArgumentNullException.ThrowIfNull(negative);
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(note);
        if (bitDepth is not (8 or 16)) throw new ArgumentOutOfRangeException(nameof(bitDepth), bitDepth, "The bit depth must be 8 or 16.");

        if (negative.MaskWarning is { } maskWarning) note(maskWarning);
        if (negative.SemanticMaskWarning is { } semanticWarning) note(semanticWarning);

        var plan = Plan(negative, settings, options);
        foreach (string planNote in plan.Notes) note(planNote);
        if (plan.Unapplied.Count > 0) note($"Camera Raw settings not applied: {string.Join(", ", plan.Unapplied)}");
        if (plan.Unrecognised.Count > 0) note($"unrecognised Camera Raw settings: {string.Join(", ", plan.Unrecognised)}");

        var render = In(colorSpace, plan.Settings);
        if (DngRenderer.IsHdrOutput(plan.Negative, render)) note("HDR profile: rendered as SDR, highlights above white rolled off");

        // The post steps were fitted for the curve of sRGB, so a space with another one gets it after them.
        bool ownCurve = HasOwnCurve(colorSpace);

        // These steps work on the numbers of the space as they are. The tints of colour grading are converted for a
        // mid grey, which leaves a visible difference only in ProPhoto.
        string[] different = [.. plan.PostSteps.SelectMany(step => step switch
        {
            ChannelCurveStep curves when colorSpace != RgbColorSpace.Srgb => curves.CurveNames,
            DehazeStep when ownCurve => ["Dehaze"], // hardly visible in P3
            ColorGradeStep { HasTint: true } when colorSpace == RgbColorSpace.ProPhotoRgb => [step.Name],
            _ => (IReadOnlyList<string>)[],
        })];
        if (different.Length > 0) note($"{string.Join(", ", different)}: fitted for sRGB, look different in {colorSpace.DisplayName()}");
        var steps = plan.PostSteps.Select(step => step is ColorGradeStep grade ? grade.In(colorSpace) : step).ToList();

        int width = (int)plan.Negative.Stage3.Bounds.W;
        int height = (int)plan.Negative.Stage3.Bounds.H;
        // Native dng_validate turns the final image upright for its Orientation
        // tag (or the XMP tiff:Orientation fallback); do the same, since the
        // encoders write no orientation metadata.
        var orientation = DngOrientation.FromTiff(plan.Negative.Orientation);
        bool turn = orientation.IsValid && plan.Negative.Orientation != 1;
        DecodedImage image;
        if (bitDepth == 16 || ownCurve)
        {
            ushort[] rgb = RenderColours(plan.Negative, render, backend, note, Render16);
            if (turn) (rgb, width, height) = ImageTurn.Turn(rgb, width, height, orientation);
            image = new DecodedImage(width, height, rgb);
        }
        else
        {
            byte[] rgb = RenderColours(plan.Negative, render, backend, note, Render8);
            if (turn) (rgb, width, height) = ImageTurn.Turn(rgb, width, height, orientation);
            image = new DecodedImage(width, height, rgb);
        }

        // Post-render steps (crop, ...) work on the upright image, as Camera Raw measures them.
        image = ApplyPostSteps(image, steps, note);
        return ownCurve ? ColorConversion.FromSrgbCurve(image, colorSpace, bitDepth) : image with { ColorSpace = colorSpace };
    }

    /// <summary>
    /// Whether <paramref name="space"/> has another curve than sRGB, which dngSharp gives every space. Such a space is
    /// rendered at 16 bits and gets its curve last (<see cref="ColorConversion.FromSrgbCurve"/>), so that the result is
    /// rounded once.
    /// </summary>
    internal static bool HasOwnCurve(RgbColorSpace space) => space is not (RgbColorSpace.Srgb or RgbColorSpace.DisplayP3);

    /// <summary>
    /// The colour render at 8 bits, on <paramref name="backend"/> or, without one, on the CPU. With an HDR profile,
    /// what is above white is rolled off.
    /// </summary>
    internal static byte[] Render8(PreparedNegative negative, RenderSettings settings, IRenderBackend? backend) =>
        DngRenderer.IsHdrOutput(negative, settings) ? DngRenderer.Quantize8(RenderRolledOff(negative, settings, backend), negative.Mask)
        : backend is null ? DngRenderer.RenderRgb8(negative, settings)
        : backend.RenderRgb8(negative, settings);

    /// <summary>As <see cref="Render8"/>, at 16 bits.</summary>
    internal static ushort[] Render16(PreparedNegative negative, RenderSettings settings, IRenderBackend? backend) =>
        DngRenderer.IsHdrOutput(negative, settings) ? DngRenderer.Quantize16(RenderRolledOff(negative, settings, backend), negative.Mask)
        : backend is null ? DngRenderer.RenderRgb16(negative, settings)
        : backend.RenderRgb16(negative, settings);

    // From linear light: in the finished samples of a backend everything above white is lost. The roll-off and the
    // quantising are on the CPU, after the backend has given up its lock, so the next file can use the device.
    private static SimpleImage RenderRolledOff(PreparedNegative negative, RenderSettings settings, IRenderBackend? backend) =>
        HdrRollOff.Apply(backend is null ? DngRenderer.RenderLinear(negative, settings) : backend.RenderLinear(negative, settings));

    /// <summary>The settings that render into <paramref name="space"/>.</summary>
    internal static RenderSettings In(RgbColorSpace space, RenderSettings settings) => settings with
    {
        ColorSpace = space switch
        {
            RgbColorSpace.Srgb => OutputColorSpace.Srgb,
            RgbColorSpace.DisplayP3 => OutputColorSpace.DisplayP3,
            RgbColorSpace.AdobeRgb => OutputColorSpace.AdobeRgb,
            RgbColorSpace.ProPhotoRgb => OutputColorSpace.ProPhotoRgb,
            RgbColorSpace.Rec2020 => OutputColorSpace.Rec2020,
            _ => throw new ArgumentOutOfRangeException(nameof(space), space, null),
        },
    };

    /// <summary>The plan <see cref="Render"/> executes: <paramref name="settings"/> with the overrides on top.</summary>
    internal static DevelopPlan Plan(PreparedNegative negative, DevelopSettings settings, DngDecodeOptions options) =>
        DevelopRenderer.Plan(negative, options.Overrides is { } overrides ? settings.With(overrides) : settings, options);

    // The steps in order, lending their scratch planes to one another (PlaneScratch). A step must keep the bit depth.
    internal static DecodedImage ApplyPostSteps(DecodedImage image, IReadOnlyList<IPostRenderStep> steps, Action<string> note)
    {
        using var scratch = PlaneScratch.Enter();
        foreach (var step in steps)
        {
            int bitDepth = image.BitDepth;
            image = step.Apply(image, note);
            if (image.BitDepth != bitDepth)
            {
                throw new InvalidOperationException(
                    $"The post-render step '{step.Name}' changed the image from {bitDepth} to {image.BitDepth} bits per sample.");
            }
        }

        return image;
    }

    // The colour render at one bit depth: T is byte or ushort, and the function renders at that depth.
    private static T[] RenderColours<T>(
        PreparedNegative prepared, RenderSettings settings, IRenderBackend? backend, Action<string> note,
        Func<PreparedNegative, RenderSettings, IRenderBackend?, T[]> render)
    {
        if (backend is not null && backend.CanRender(prepared, settings))
        {
            try
            {
                return render(prepared, settings, backend);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Typically out of device memory on a very large file. The CPU
                // path has no such limit, so the conversion still succeeds.
                // NotSupportedException is how a backend refuses a render without trying it.
                string outcome = ex is NotSupportedException ? "skipped" : "failed";
                note($"{backend.Name} render {outcome}, {GpuFallbackMarker}: {ex.Message}");
            }
        }

        try
        {
            return render(prepared, settings, null);
        }
        catch (Exception ex) when (DngImageDecoder.IsUnreadableFile(ex))
        {
            throw DngImageDecoder.ToConversionException(ex);
        }
    }
}
