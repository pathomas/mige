using Mige.Core;
using SkiaSharp;

namespace Mige.Codecs.Common;

/// <summary>
/// Decodes ordinary TIFF pictures: grey, RGB, palette and YCbCr, of up to 16 bits, and floating point
/// ones of 16 or 32 bits, which it gives at 16. A DNG, which is a TIFF too, goes to
/// the DNG decoder, and a camera RAW built like one is refused.
/// </summary>
public sealed class TiffImageDecoder : IMultiImageDecoder
{
    private readonly Action<string>? _diagnostics;

    /// <summary>Creates a decoder that gives no notes.</summary>
    public TiffImageDecoder()
        : this(diagnostics: null)
    {
    }

    /// <param name="diagnostics">
    /// Receives a human-readable note when the colour profile of a file cannot be used, its colour space cannot be kept,
    /// floating point samples are too light, or it holds more images than the one that is converted. Can be called from several threads at once.
    /// </param>
    public TiffImageDecoder(Action<string>? diagnostics) => _diagnostics = diagnostics;

    public string Name => "Tiff";

    public bool CanDecode(string path) => Path.GetExtension(path).ToLowerInvariant() is ".tif" or ".tiff";

    /// <summary>Whether it is a TIFF. The header does not tell whether it is a DNG; the overload for a stream does.</summary>
    public bool CanDecode(ReadOnlySpan<byte> header) => TiffPage.IsTiff(header);

    /// <summary>Whether it is a TIFF and not a DNG. Also true for one that <see cref="Decode(Stream)"/> refuses, for its error.</summary>
    public bool CanDecode(Stream stream)
    {
        Span<byte> header = stackalloc byte[16];
        header = header[..stream.ReadAtLeast(header, header.Length, throwOnEndOfStream: false)];
        return CanDecode(header) && !DngSignature.IsDng(stream);
    }

    public DecodedImage Decode(Stream stream) => Decode(stream, new DecodeContext());

    public DecodedImage Decode(Stream stream, DecodeContext context) => Run(() =>
    {
        List<TiffPage> pages = TiffPage.ReadImages(stream, out string? problem);
        pages[0].Check();
        DecodedImage image = Decode(pages[0], context);
        if (problem is not null) NoteFor(context)?.Invoke($"the file is damaged after the first image: {problem}; converted the first one");
        else if (pages.Count > 1) NoteFor(context)?.Invoke($"the file holds {pages.Count} images; converted the first one");
        return image;
    });

    public int DecodeAll(Stream stream, DecodeContext context, Action<int, int, DecodedImage> onImage)
    {
        List<TiffPage> pages = Run(() =>
        {
            List<TiffPage> all = TiffPage.ReadImages(stream, out string? problem);
            if (problem is not null) throw new InvalidDataException($"the file is damaged: {problem}");
            for (int i = 0; i < all.Count; i++)
            {
                try
                {
                    all[i].Check();
                }
                catch (InvalidDataException ex) when (all.Count > 1)
                {
                    throw new InvalidDataException($"image {i + 1}: {ex.Message}", ex);
                }
            }

            return all;
        });

        // An error of onImage is not one of the file, so it is called outside Run.
        for (int i = 0; i < pages.Count; i++)
        {
            TiffPage page = pages[i];
            onImage(i + 1, pages.Count, Run(() => Decode(page, context)));
        }

        return pages.Count;
    }

    private DecodedImage Decode(TiffPage page, DecodeContext context)
    {
        Action<string>? note = NoteFor(context);
        DecodedImage image = page.IsFloat ? DecodeFloat(page, context.ColorSpace, note)
            : page.ProfileLength > ColorTag.MaxProfile ? ColorConversion.NotUsed(page.Decode(), "it is too large", note)
            : ColorConversion.FromIcc(page.Decode(), page.ReadProfile(), context.ColorSpace, note, page.IsGrey);
        // Last, so that the colours are converted with all their bits.
        return image.BitDepth == 16 && context.BitDepth == 8 ? Reduce(image) : image;
    }

    /// <summary>Floating point samples are linear light, as other programs take them, unless a profile gives them a curve.</summary>
    private static DecodedImage DecodeFloat(TiffPage page, RgbColorSpace? wanted, Action<string>? note)
    {
        SKColorSpace? tagged = null;
        string? unusable = page.ProfileLength > ColorTag.MaxProfile ? "it is too large" : null;
        try
        {
            if (unusable is null && page.ReadProfile() is { } icc)
            {
                tagged = ColorConversion.ReadIcc(icc, page.IsGrey);
                unusable = ColorConversion.Problem(tagged);
            }
        }
        catch (InvalidDataException ex)
        {
            unusable = ex.Message;
        }

        bool linear = tagged is null || unusable is not null || ColorConversion.IsLinear(tagged);
        DecodedImage image = page.DecodeFloat(linear, out double over);
        if (over > 0)
        {
            string share = over < 0.001 ? "less than 0.1%" : FormattableString.Invariant($"{over * 100:0.#}%");
            note?.Invoke($"{share} of its samples are above 1, the most that can be kept, and are cut to 1");
        }

        if (unusable is not null)
        {
            note?.Invoke($"colour profile not used: {unusable}; the samples are read as linear light in the colours of sRGB");
            return image with { ColorSpaceNoted = note is not null };
        }

        // The image has the curve of sRGB now, and still the colours of the profile.
        if (linear && tagged is not null) tagged = SKColorSpace.CreateRgb(SKColorSpaceTransferFn.Srgb, tagged.ToColorSpaceXyz());
        return ColorConversion.FromTagged(image, tagged, wanted, note);
    }

    private static DecodedImage Reduce(DecodedImage image)
    {
        ushort[] wide = image.Pixels16;
        byte[] pixels = new byte[wide.Length];
        int row = image.Width * 3;
        Parallel.For(0, image.Height, y =>
        {
            ReadOnlySpan<ushort> from = wide.AsSpan(y * row, row);
            Span<byte> to = pixels.AsSpan(y * row, row);
            for (int i = 0; i < to.Length; i++) to[i] = (byte)((from[i] + 128) / 257); // rounds v * 255 / 65535
        });
        return new DecodedImage(image.Width, image.Height, pixels) { ColorSpace = image.ColorSpace, ColorSpaceNoted = image.ColorSpaceNoted };
    }

    // Names the file, since batch mode interleaves files.
    private Action<string>? NoteFor(DecodeContext context)
    {
        if (_diagnostics is null) return null;
        string prefix = string.IsNullOrEmpty(context.SourcePath) ? "Tiff decoder: " : $"Tiff decoder: {Path.GetFileName(context.SourcePath)}: ";
        return note => _diagnostics(prefix + note);
    }

    /// <summary>
    /// Makes one kind of error of all that a damaged file can cause, such as an EndOfStreamException.
    /// </summary>
    private static T Run<T>(Func<T> read)
    {
        try
        {
            return read();
        }
        catch (InvalidDataException ex)
        {
            throw new MigeConversionException($"Tiff decoder: {ex.Message}", ex);
        }
        catch (Exception ex) when (ex is not (MigeConversionException or OutOfMemoryException or OperationCanceledException))
        {
            throw new MigeConversionException($"Tiff decoder: the file is damaged: {ex.Message}", ex);
        }
    }
}
