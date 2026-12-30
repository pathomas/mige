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
    /// The most bits per sample this encoder can write. With more than 8 it
    /// must accept 16-bit images, reducing them itself if its limit is lower
    /// than 16. With 8, the default, it is never given one by
    /// <see cref="ImageConverter"/>.
    /// </summary>
    int MaxBitDepth => 8;

    /// <summary>
    /// Encodes <paramref name="image"/> to bytes in the format this encoder
    /// handles, honoring <paramref name="options"/> where applicable. An image
    /// whose <see cref="DecodedImage.ColorSpace"/> is not sRGB must have that
    /// space written into the file, or be converted to sRGB; else its colours
    /// come out wrong without a note.
    /// </summary>
    byte[] Encode(DecodedImage image, EncodeOptions options);
}
