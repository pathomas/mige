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
public sealed record EncodeOptions(int Quality = 90, bool Lossless = false);
