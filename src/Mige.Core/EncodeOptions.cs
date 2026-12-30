namespace Mige.Core;

/// <summary>
/// Knobs an <see cref="IImageEncoder"/> may use when producing output bytes.
/// Not every option applies to every format — encoders ignore knobs that
/// don't apply to them.
/// </summary>
/// <param name="Quality">
/// Encoder quality, 1-100. Interpretation is format-specific (e.g. JPEG/WebP
/// lossy quality). Defaults to 90.
/// </param>
/// <param name="Lossless">
/// When supported by the target format (e.g. WebP, PNG is always lossless),
/// prefer a lossless encode over a lossy one at <see cref="Quality"/>.
/// </param>
/// <param name="BitDepth">
/// Bits per sample asked for: 8, or 16 for as many as the format holds, up to
/// 16. <see cref="ImageConverter"/> also asks the decoder for this depth. An
/// encoder writes the depth of the image it is given, not this one.
/// </param>
/// <param name="ColorSpace">
/// The colour space of the output, or null for that of the source. <see cref="ImageConverter"/> asks the decoder for
/// it. An encoder writes, and tags, the space of the image it is given, not this one.
/// </param>
public sealed record EncodeOptions(
    int Quality = 90, bool Lossless = false, int BitDepth = 8, RgbColorSpace? ColorSpace = RgbColorSpace.Srgb);
