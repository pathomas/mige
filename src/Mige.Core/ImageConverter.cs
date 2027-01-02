namespace Mige.Core;

/// <summary>Metadata for a completed single-image conversion.</summary>
public sealed record ConversionMetadata(
    int Width,
    int Height,
    int BitDepth,
    RgbColorSpace ColorSpace,
    IReadOnlyList<string> Paths);

/// <summary>
/// Orchestrates an end-to-end format conversion: pick a decoder for the
/// input, decode it, pick an encoder for the requested output format, encode,
/// and write the result. This is the single entry point hosts (CLI, future
/// GUI, library consumers) should call — it has no knowledge of any specific
/// image format, only of the registries it's given.
/// </summary>
public sealed class ImageConverter(DecoderRegistry decoders, EncoderRegistry encoders)
{
    /// <summary>Convenience constructor using the process-wide default registries.</summary>
    public ImageConverter() : this(DecoderRegistry.Default, EncoderRegistry.Default)
    {
    }

    /// <summary>
    /// Converts the file at <paramref name="inputPath"/> and writes the
    /// result to <paramref name="outputPath"/>. The output format is
    /// <paramref name="format"/> if given, otherwise inferred from
    /// <paramref name="outputPath"/>'s extension.
    /// </summary>
    /// <param name="inputPath">Path to the source image.</param>
    /// <param name="outputPath">Path to write the converted image to.</param>
    /// <param name="format">The output format token (e.g. "jpg"), or null to infer it.</param>
    /// <param name="options">Encode options, or defaults if null.</param>
    /// <param name="diagnostics">
    /// Optional sink for non-fatal notes, such as a source that decodes to
    /// fewer bits than <see cref="EncodeOptions.BitDepth"/> asks for, or to
    /// another colour space than <see cref="EncodeOptions.ColorSpace"/>. Called on
    /// the calling thread, once the output is written. It must not throw: that
    /// would report a finished conversion as failed.
    /// </param>
    /// <returns>
    /// The bits per sample written: those of the decoded image, or the format's
    /// limit (<see cref="IImageEncoder.MaxBitDepth"/>) if that is lower.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// <see cref="EncodeOptions.BitDepth"/> is neither 8 nor 16.
    /// </exception>
    /// <exception cref="MigeConversionException">
    /// Thrown when no decoder can handle the input, no encoder can produce the
    /// requested output format, that format cannot hold the requested bit
    /// depth, or the decoder returned a deeper image than requested.
    /// </exception>
    public int Convert(
        string inputPath, string outputPath, string? format = null, EncodeOptions? options = null, Action<string>? diagnostics = null)
    {
        return ConvertWithMetadata(inputPath, outputPath, format, options, diagnostics).BitDepth;
    }

    /// <summary>
    /// Converts one image and returns the decoded dimensions and colour space in addition to the written depth.
    /// This is the metadata form used by JSON/process hosts.
    /// </summary>
    public ConversionMetadata ConvertWithMetadata(
        string inputPath, string outputPath, string? format = null, EncodeOptions? options = null, Action<string>? diagnostics = null)
    {
        options ??= new EncodeOptions();
        var (decoder, encoder) = Resolve(inputPath, outputPath, format, options);

        DecodedImage decoded;
        using (var input = File.OpenRead(inputPath))
        {
            decoded = decoder.Decode(input, Context(inputPath, options));
        }

        Write(decoded, decoder, encoder, inputPath, outputPath, options);
        if (decoded.BitDepth < options.BitDepth) diagnostics?.Invoke(DepthNote(inputPath));
        if (IsInUnnotedSpace(decoded, options)) diagnostics?.Invoke(SpaceNote(inputPath, options, [decoded.ColorSpace], 1));

        return new ConversionMetadata(
            decoded.Width,
            decoded.Height,
            Math.Min(decoded.BitDepth, encoder.MaxBitDepth),
            decoded.ColorSpace,
            [outputPath]);
    }

    /// <summary>
    /// Converts like <see cref="Convert"/>, but every image of a file that holds several
    /// (<see cref="IMultiImageDecoder"/>). Their files get a number: "out.jpg" becomes "out-1.jpg", "out-2.jpg" and so
    /// on, and a note says how many were written. A file with one image gives <paramref name="outputPath"/> itself.
    /// Existing files are overwritten.
    /// </summary>
    /// <param name="inputPath">As for <see cref="Convert"/>.</param>
    /// <param name="outputPath">The path to write to, without the number.</param>
    /// <param name="format">As for <see cref="Convert"/>.</param>
    /// <param name="options">As for <see cref="Convert"/>.</param>
    /// <param name="diagnostics">As for <see cref="Convert"/>.</param>
    /// <param name="claimOutput">
    /// Called with every path of this input before the first is written. It returns false for one that must not be
    /// written, because it exists or belongs to another file of the same run; then nothing is written.
    /// <para>It is called on the converting thread, so with parallel jobs it must check and claim in one atomic step.
    /// It must return true for a path that this input already holds, such as one reserved for it beforehand. The paths
    /// are derived from <paramref name="outputPath"/> and not normalised. Claims are not given back when the conversion
    /// fails.</para>
    /// </param>
    /// <returns>The paths written, in the order of the images.</returns>
    /// <exception cref="ArgumentOutOfRangeException">As for <see cref="Convert"/>.</exception>
    /// <exception cref="MigeConversionException">
    /// As for <see cref="Convert"/>; also when <paramref name="claimOutput"/> refuses a path, when a numbered path is
    /// the input file itself, and for any error after the first image was written: those before it stay, and the message
    /// says how many.
    /// </exception>
    public IReadOnlyList<string> ConvertAll(
        string inputPath, string outputPath, string? format = null, EncodeOptions? options = null,
        Action<string>? diagnostics = null, Func<string, bool>? claimOutput = null)
    {
        options ??= new EncodeOptions();
        var (decoder, encoder) = Resolve(inputPath, outputPath, format, options);

        string[] paths = [outputPath];
        int written = 0, shallow = 0;
        var otherSpaces = new List<RgbColorSpace>();
        DecodedImage? only = null;
        using (var input = File.OpenRead(inputPath))
        {
            var context = Context(inputPath, options);
            if (decoder is IMultiImageDecoder several)
            {
                try
                {
                    several.DecodeAll(input, context, OnImage);
                }
                catch (Exception ex) when (written > 0)
                {
                    throw new MigeConversionException(
                        $"Image {written + 1} of {paths.Length} could not be converted, and only the {written} before it " +
                        $"{(written == 1 ? "was" : "were")} written: {ex.Message}", ex);
                }
            }
            else
            {
                only = decoder.Decode(input, context);
            }
        }

        if (only is not null)
        {
            Claim();
            WriteNext(only);
        }

        if (paths.Length > 1) diagnostics?.Invoke($"{Path.GetFileName(inputPath)}: {written} images written");
        if (shallow > 0)
        {
            diagnostics?.Invoke(shallow == written ? DepthNote(inputPath)
                : $"{Path.GetFileName(inputPath)}: {shallow} of {written} images decoded at 8 bits, so their output is 8-bit");
        }
        if (otherSpaces.Count > 0) diagnostics?.Invoke(SpaceNote(inputPath, options, otherSpaces, written));

        return paths;

        void OnImage(int index, int count, DecodedImage image)
        {
            if (count == 1)
            {
                only = image; // written as Convert does, once the input is closed
                return;
            }

            if (index == 1)
            {
                string extension = Path.GetExtension(outputPath);
                string stem = outputPath[..^extension.Length];
                paths = [.. Enumerable.Range(1, count).Select(number => $"{stem}-{number}{extension}")];
                RefuseInput();
                Claim();
            }

            WriteNext(image);
        }

        // The input is still open here. With one image it is closed first, so there Convert's rule holds.
        void RefuseInput()
        {
            // Windows/macOS file systems are case-insensitive by default; Linux is not.
            var comparison = OperatingSystem.IsLinux() ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
            string fullInput = Path.GetFullPath(inputPath);
            if (paths.FirstOrDefault(path => string.Equals(Path.GetFullPath(path), fullInput, comparison)) is { } same)
            {
                throw new MigeConversionException($"'{same}' is the input file itself, so nothing was written.");
            }
        }

        void Claim()
        {
            foreach (string path in paths)
            {
                if (claimOutput?.Invoke(path) == false)
                {
                    throw new MigeConversionException(
                        $"'{path}' already exists or belongs to another file of this run, so nothing was written.");
                }
            }
        }

        void WriteNext(DecodedImage image)
        {
            Write(image, decoder, encoder, inputPath, paths[written], options);
            written++;
            if (image.BitDepth < options.BitDepth) shallow++;
            if (IsInUnnotedSpace(image, options)) otherSpaces.Add(image.ColorSpace);
        }
    }

    private static DecodeContext Context(string inputPath, EncodeOptions options) =>
        new(Path.GetFullPath(inputPath), options.BitDepth, options.ColorSpace);

    private static string DepthNote(string inputPath) =>
        $"{Path.GetFileName(inputPath)}: decoded at 8 bits, so the output is 8-bit";

    private static bool IsInUnnotedSpace(DecodedImage image, EncodeOptions options) =>
        options.ColorSpace is { } wanted && image.ColorSpace != wanted && !image.ColorSpaceNoted;

    /// <param name="spaces">The spaces of the images that are not in the one asked for.</param>
    /// <param name="written">The number of all images.</param>
    private static string SpaceNote(string inputPath, EncodeOptions options, List<RgbColorSpace> spaces, int written)
    {
        string wanted = options.ColorSpace!.Value.DisplayName(), given = string.Join(" or ", spaces.Distinct().Select(space => space.DisplayName()));
        return $"{Path.GetFileName(inputPath)}: " + (spaces.Count == written
            ? $"not converted to {wanted}, so the output is in {given}"
            : $"{spaces.Count} of {written} images not converted to {wanted}, so their output is in {given}");
    }

    /// <summary>Finds the decoder and the encoder, and checks all that can be checked before decoding.</summary>
    private (IImageDecoder Decoder, IImageEncoder Encoder) Resolve(
        string inputPath, string outputPath, string? format, EncodeOptions options)
    {
        if (options.BitDepth is not (8 or 16))
        {
            throw new ArgumentOutOfRangeException(nameof(options), options.BitDepth, "BitDepth must be 8 or 16.");
        }

        var decoder = decoders.Resolve(inputPath)
            ?? throw new MigeConversionException(
                $"No registered decoder can read '{inputPath}'. " +
                $"Registered decoders: {DescribeDecoders()}");

        string resolvedFormat = (format ?? Path.GetExtension(outputPath).TrimStart('.')).ToLowerInvariant();
        if (string.IsNullOrEmpty(resolvedFormat))
        {
            throw new MigeConversionException(
                $"Could not determine an output format for '{outputPath}' — pass --format explicitly.");
        }

        var encoder = encoders.Resolve(resolvedFormat)
            ?? throw new MigeConversionException(
                $"No registered encoder can produce '.{resolvedFormat}' output. " +
                $"Registered encoders: {DescribeEncoders()}");

        if (options.BitDepth > 8 && encoder.MaxBitDepth <= 8)
        {
            throw new MigeConversionException(
                $"'.{resolvedFormat}' output holds at most 8 bits per sample, not {options.BitDepth}.");
        }

        return (decoder, encoder);
    }

    /// <summary>Checks a decoded image, encodes it and writes the file.</summary>
    private static void Write(
        DecodedImage decoded, IImageDecoder decoder, IImageEncoder encoder, string inputPath, string outputPath, EncodeOptions options)
    {
        decoded.Validate();
        if (decoded.BitDepth > options.BitDepth)
        {
            throw new MigeConversionException(
                $"Decoder '{decoder.Name}' returned {decoded.BitDepth} bits per sample for '{inputPath}'; {options.BitDepth} were requested.");
        }

        byte[] encoded = encoder.Encode(decoded, options);
        File.WriteAllBytes(outputPath, encoded);
    }

    private string DescribeDecoders() =>
        decoders.Decoders.Count == 0 ? "(none)" : string.Join(", ", decoders.Decoders.Select(d => d.Name));

    private string DescribeEncoders() =>
        encoders.Encoders.Count == 0 ? "(none)" : string.Join(", ", encoders.Encoders.Select(e => e.Name));
}
