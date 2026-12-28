namespace Mige.Core;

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
    /// fewer bits than <see cref="EncodeOptions.BitDepth"/> asks for. Called on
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
        options ??= new EncodeOptions();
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

        DecodedImage decoded;
        using (var input = File.OpenRead(inputPath))
        {
            decoded = decoder.Decode(input, new DecodeContext(Path.GetFullPath(inputPath), options.BitDepth));
        }
        decoded.Validate();
        if (decoded.BitDepth > options.BitDepth)
        {
            throw new MigeConversionException(
                $"Decoder '{decoder.Name}' returned {decoded.BitDepth} bits per sample for '{inputPath}'; {options.BitDepth} were requested.");
        }

        byte[] encoded = encoder.Encode(decoded, options);
        File.WriteAllBytes(outputPath, encoded);

        if (decoded.BitDepth < options.BitDepth)
        {
            diagnostics?.Invoke($"{Path.GetFileName(inputPath)}: decoded at 8 bits, so the output is 8-bit");
        }

        return Math.Min(decoded.BitDepth, encoder.MaxBitDepth);
    }

    private string DescribeDecoders() =>
        decoders.Decoders.Count == 0 ? "(none)" : string.Join(", ", decoders.Decoders.Select(d => d.Name));

    private string DescribeEncoders() =>
        encoders.Encoders.Count == 0 ? "(none)" : string.Join(", ", encoders.Encoders.Select(e => e.Name));
}
