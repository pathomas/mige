namespace Mige.Core;

/// <summary>
/// Extra information about the source being decoded, and what is wanted of it.
/// </summary>
/// <param name="SourcePath">
/// The full path of the input file when known, so a decoder can look for
/// companion files (for example a sidecar) next to it.
/// </param>
/// <param name="BitDepth">
/// The bits per sample wanted, 8 or 16. At 16 this is a request: a decoder that
/// cannot meet it returns an 8-bit image, not one padded to 16. At 8 the image
/// must be 8-bit.
/// </param>
/// <param name="ColorSpace">
/// The colour space wanted, or null for the space of the source.
/// <see cref="DecodedImage.ColorSpace"/> says which one the image has.
/// </param>
public sealed record DecodeContext(string? SourcePath = null, int BitDepth = 8, RgbColorSpace? ColorSpace = RgbColorSpace.Srgb);
