using System.Collections.Concurrent;

namespace Mige.Core;

/// <summary>
/// Mutable registry of <see cref="IImageDecoder"/>s. New decoders (e.g. more
/// RAW formats, HEIC, ...) register themselves here at startup; callers then
/// resolve a decoder for a given file by extension, falling back to
/// content-sniffing (magic bytes) when no registered decoder claims the
/// extension. Mirrors the spirit of Dng.Sdk's <c>CodecRegistry</c>.
/// </summary>
public sealed class DecoderRegistry
{
    private readonly ConcurrentBag<IImageDecoder> _decoders = [];

    /// <summary>The process-wide default registry, populated by host startup code.</summary>
    public static DecoderRegistry Default { get; } = new();

    /// <summary>Registers a decoder. Safe to call multiple times with different decoders.</summary>
    public void Register(IImageDecoder decoder) => _decoders.Add(decoder);

    /// <summary>All currently-registered decoders, in registration order.</summary>
    public IReadOnlyCollection<IImageDecoder> Decoders => _decoders;

    /// <summary>
    /// Resolves a decoder for <paramref name="path"/>: first by extension
    /// (<see cref="IImageDecoder.CanDecode(string)"/>), then — if none
    /// claimed it, or as a confirming check — by sniffing the first bytes of
    /// the file via <see cref="IImageDecoder.CanDecode(ReadOnlySpan{byte})"/>.
    /// Returns <see langword="null"/> if no registered decoder can handle it.
    /// </summary>
    public IImageDecoder? Resolve(string path)
    {
        var byExtension = _decoders.Where(d => d.CanDecode(path)).ToList();
        if (byExtension.Count == 1) return byExtension[0];

        // Zero or multiple extension matches: disambiguate/confirm via content sniff.
        Span<byte> header = stackalloc byte[16];
        int read = 0;
        try
        {
            using var fs = File.OpenRead(path);
            read = fs.Read(header);
        }
        catch (IOException)
        {
            // File unreadable here — let the caller's later Decode() surface the real error.
        }

        IEnumerable<IImageDecoder> candidates = byExtension.Count > 0 ? byExtension : _decoders;
        foreach (var decoder in candidates)
        {
            if (decoder.CanDecode(header[..read])) return decoder;
        }

        return byExtension.Count > 0 ? byExtension[0] : null;
    }
}
