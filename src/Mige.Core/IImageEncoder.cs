namespace Mige.Core;

/// <summary>
/// Encodes a <see cref="DecodedImage"/> into the bytes of some output image
/// format. Implementations register themselves into an
/// <see cref="EncoderRegistry"/> — this is the extension point for adding
/// new output formats.
/// </summary>
public interface IImageEncoder
{
    /// <summary>
    /// A short, human-readable name for this encoder (used in diagnostics).
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Returns true if this encoder can produce output in
    /// <paramref name="format"/> (a lowercase format token, e.g. "jpg",
    /// "jpeg", "png", "webp" — matched case-insensitively by the registry).
    /// </summary>
    bool CanEncode(string format);

    /// <summary>
    /// Encodes <paramref name="image"/> to bytes in the format this encoder
    /// handles, honoring <paramref name="options"/> where applicable.
    /// </summary>
    byte[] Encode(DecodedImage image, EncodeOptions options);
}
