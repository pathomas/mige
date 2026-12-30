using Mige.Core;

namespace Mige.Codecs.Common;

/// <summary>
/// Decodes common raster formats (JPEG, PNG, WebP, BMP, GIF) into a
/// <see cref="DecodedImage"/> via <see cref="SkiaImageReader"/>. Complements
/// this project's encoders — <c>Mige.Codecs.Common</c> can now round-trip
/// these formats as both input and output.
/// </summary>
/// <remarks>
/// Deliberately does <b>not</b> claim <c>.tif</c>/<c>.tiff</c> — those stay
/// with <see cref="Mige.Codecs.Dng.DngImageDecoder"/>, which also handles
/// TIFF-structured DNGs, preserving the existing decoder-overlap rule.
/// </remarks>
public sealed class CommonImageDecoder : IImageDecoder
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".webp", ".bmp", ".gif",
    };

    private readonly Action<string>? _diagnostics;

    /// <summary>Creates a decoder that gives no notes.</summary>
    public CommonImageDecoder()
        : this(diagnostics: null)
    {
    }

    /// <param name="diagnostics">
    /// Receives a human-readable note when the colour profile of a file cannot be used, or its colour space cannot
    /// be kept. Can be called from several threads at once.
    /// </param>
    public CommonImageDecoder(Action<string>? diagnostics) => _diagnostics = diagnostics;

    public string Name => "Common";

    public bool CanDecode(string path) => SupportedExtensions.Contains(Path.GetExtension(path));

    public bool CanDecode(ReadOnlySpan<byte> header)
    {
        // JPEG: FF D8 FF
        if (header.Length >= 3 && header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF) return true;

        // PNG: 89 50 4E 47 0D 0A 1A 0A
        if (header.Length >= 8
            && header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47
            && header[4] == 0x0D && header[5] == 0x0A && header[6] == 0x1A && header[7] == 0x0A)
        {
            return true;
        }

        // BMP: "BM"
        if (header.Length >= 2 && header[0] == (byte)'B' && header[1] == (byte)'M') return true;

        // GIF: "GIF8" (GIF87a/GIF89a)
        if (header.Length >= 4
            && header[0] == (byte)'G' && header[1] == (byte)'I' && header[2] == (byte)'F' && header[3] == (byte)'8')
        {
            return true;
        }

        // WebP: "RIFF" .... "WEBP"
        if (header.Length >= 12
            && header[0] == (byte)'R' && header[1] == (byte)'I' && header[2] == (byte)'F' && header[3] == (byte)'F'
            && header[8] == (byte)'W' && header[9] == (byte)'E' && header[10] == (byte)'B' && header[11] == (byte)'P')
        {
            return true;
        }

        return false;
    }

    public DecodedImage Decode(Stream stream) => Decode(stream, new DecodeContext());

    public DecodedImage Decode(Stream stream, DecodeContext context)
    {
        // Names the file, since batch mode interleaves files.
        string prefix = string.IsNullOrEmpty(context.SourcePath) ? "Common decoder: " : $"Common decoder: {Path.GetFileName(context.SourcePath)}: ";
        return SkiaImageReader.Decode(stream, context, _diagnostics is null ? null : note => _diagnostics(prefix + note));
    }
}
