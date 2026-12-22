namespace Mige.Core;

/// <summary>
/// Decodes an image file/stream of some source format into a fully-rendered
/// <see cref="DecodedImage"/> (RGB24 pixel buffer). Implementations register
/// themselves into a <see cref="DecoderRegistry"/> so the format-conversion
/// pipeline (<see cref="ImageConverter"/>) can pick the right decoder without
/// knowing about it at compile time — this is the extension point for adding
/// new source formats (additional RAW codecs, HEIC, etc.).
/// </summary>
public interface IImageDecoder
{
    /// <summary>
    /// A short, human-readable name for this decoder (used in diagnostics).
    /// </summary>
    string Name { get; }

    /// <summary>
    /// Returns true if this decoder is able to handle the file at
    /// <paramref name="path"/>, based on its extension.
    /// </summary>
    bool CanDecode(string path);

    /// <summary>
    /// Returns true if this decoder recognizes the content at the start of
    /// <paramref name="header"/> (a magic-byte sniff). Used by
    /// <see cref="DecoderRegistry"/> as a fallback/confirmation when the
    /// extension is missing or ambiguous. Implementations must not advance
    /// any stream position — <paramref name="header"/> is a snapshot.
    /// </summary>
    bool CanDecode(ReadOnlySpan<byte> header);

    /// <summary>
    /// Decodes the image data in <paramref name="stream"/> into a
    /// <see cref="DecodedImage"/>. The stream must be seekable and positioned
    /// at the start of the file.
    /// </summary>
    DecodedImage Decode(Stream stream);

    /// <summary>
    /// Decodes like <see cref="Decode(Stream)"/>, additionally given a
    /// <see cref="DecodeContext"/> (e.g. the source path). Decoders that
    /// do not need the context need not override this.
    /// </summary>
    DecodedImage Decode(Stream stream, DecodeContext context) => Decode(stream);
}
