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
    /// <exception cref="MigeConversionException">
    /// Thrown when no decoder can handle the input or no encoder can produce
    /// the requested output format.
    /// </exception>
    public void Convert(string inputPath, string outputPath, string? format = null, EncodeOptions? options = null)
    {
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

        DecodedImage decoded;
        using (var input = File.OpenRead(inputPath))
        {
            decoded = decoder.Decode(input, new DecodeContext(Path.GetFullPath(inputPath)));
        }
        decoded.Validate();

        byte[] encoded = encoder.Encode(decoded, options ?? new EncodeOptions());
        File.WriteAllBytes(outputPath, encoded);
    }

    private string DescribeDecoders() =>
        decoders.Decoders.Count == 0 ? "(none)" : string.Join(", ", decoders.Decoders.Select(d => d.Name));

    private string DescribeEncoders() =>
        encoders.Encoders.Count == 0 ? "(none)" : string.Join(", ", encoders.Encoders.Select(e => e.Name));
}
