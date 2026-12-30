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
    private readonly ConcurrentQueue<IImageDecoder> _decoders = [];

    /// <summary>The process-wide default registry, populated by host startup code.</summary>
    public static DecoderRegistry Default { get; } = new();

    /// <summary>Registers a decoder. Safe to call multiple times with different decoders.</summary>
    public void Register(IImageDecoder decoder) => _decoders.Enqueue(decoder);

    /// <summary>All currently-registered decoders, in registration order.</summary>
    public IReadOnlyCollection<IImageDecoder> Decoders => _decoders;

    /// <summary>
    /// Resolves a decoder for <paramref name="path"/>: first by extension
    /// (<see cref="IImageDecoder.CanDecode(string)"/>), then — if none
    /// claimed it, or as a confirming check — by the content of
    /// the file via <see cref="IImageDecoder.CanDecode(Stream)"/>.
    /// Returns <see langword="null"/> if no registered decoder can handle it.
    /// </summary>
    public IImageDecoder? Resolve(string path)
    {
        var byExtension = _decoders.Where(d => d.CanDecode(path)).ToList();
        if (byExtension.Count == 1) return byExtension[0];

        // Zero or multiple extension matches: disambiguate/confirm via content sniff.
        IEnumerable<IImageDecoder> candidates = byExtension.Count > 0 ? byExtension : _decoders;
        try
        {
            using var fs = File.OpenRead(path);
            // A pipe is not looked at: what is read from it here would be missing in Decode().
            if (fs.CanSeek && candidates.FirstOrDefault(decoder => Recognizes(decoder, fs)) is { } found) return found;
        }
        catch (IOException)
        {
            // File unreadable here — let the caller's later Decode() surface the real error.
        }

        return byExtension.Count > 0 ? byExtension[0] : null;
    }

    private static bool Recognizes(IImageDecoder decoder, Stream stream)
    {
        try
        {
            stream.Position = 0;
            return decoder.CanDecode(stream);
        }
        catch (IOException)
        {
            return false; // the next decoder is still asked
        }
    }
}
