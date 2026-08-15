using System.Collections.Concurrent;

namespace Mige.Core;

/// <summary>
/// Mutable registry of <see cref="IImageEncoder"/>s. New encoders (e.g. more
/// output formats) register themselves here at startup; callers then resolve
/// an encoder for a given output format string (typically the target file's
/// extension, without the dot).
/// </summary>
public sealed class EncoderRegistry
{
    private readonly ConcurrentBag<IImageEncoder> _encoders = [];

    /// <summary>The process-wide default registry, populated by host startup code.</summary>
    public static EncoderRegistry Default { get; } = new();

    /// <summary>Registers an encoder. Safe to call multiple times with different encoders.</summary>
    public void Register(IImageEncoder encoder) => _encoders.Add(encoder);

    /// <summary>All currently-registered encoders, in registration order.</summary>
    public IReadOnlyCollection<IImageEncoder> Encoders => _encoders;

    /// <summary>
    /// Resolves the first registered encoder that claims it can encode
    /// <paramref name="format"/> (e.g. "jpg", "png", "webp"). Returns
    /// <see langword="null"/> if none can.
    /// </summary>
    public IImageEncoder? Resolve(string format) => _encoders.FirstOrDefault(e => e.CanEncode(format));
}
