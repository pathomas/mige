using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using Mige.Codecs.Common;
using Mige.Core;

namespace Mige.Codecs.LibRaw;

/// <summary>
/// Decodes RAW camera files (CR2, CR3, NEF, ARW, RAF, RW2, ORF, PEF, SRW, ...)
/// into a fully-rendered <see cref="DecodedImage"/> using
/// <see href="https://www.libraw.org/">LibRaw</see>'s <c>dcraw_emu</c> sample
/// tool — a near-complete <c>dcraw</c> emulator that reads hundreds of camera
/// RAW formats and writes a demosaiced, color-rendered PPM/TIFF image.
/// </summary>
/// <remarks>
/// The repo holds no LibRaw source or binary. This decoder shells out to a
/// <c>dcraw_emu</c> program: the one a release archive carries, or one built or
/// installed separately — see
/// <see cref="DcrawEmuLocator"/> for how it's located. The input RAW file (or a
/// temporary copy, see <see cref="ExternalTool.SourceFile"/>) is decoded by <c>dcraw_emu -w -g 2.4 12.92 -Z &lt;out.ppm&gt;</c>
/// (camera white balance, the sRGB primaries and curve, 8-bit output, or 16-bit
/// with <c>-6</c>), and the resulting binary PPM (P6) is parsed directly into RGB.
/// Another colour space is converted from that sRGB.
///
/// <para>Deliberately does <b>not</b> claim <c>.dng</c>/<c>.tif</c>/<c>.tiff</c>
/// — those stay with <see cref="Mige.Codecs.Dng.DngImageDecoder"/>. LibRaw can
/// also decode plain DNGs, but mige only routes to it for RAW extensions the
/// DNG decoder doesn't already own, so the two never compete for the same
/// file.</para>
/// </remarks>
public sealed class LibRawImageDecoder : IImageDecoder
{
    private const int SamplesPerRead = 1 << 20;

    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".cr2", ".cr3", ".crw",             // Canon
        ".nef", ".nrw",                     // Nikon
        ".arw", ".srf", ".sr2",             // Sony
        ".raf",                             // Fujifilm
        ".rw2",                             // Panasonic
        ".orf",                             // Olympus
        ".pef", ".ptx",                     // Pentax
        ".dcr", ".kdc", ".k25",             // Kodak
        ".mrw",                             // Minolta
        ".mos",                             // Leaf
        ".3fr", ".fff",                     // Hasselblad
        ".iiq",                             // Phase One
        ".x3f",                             // Sigma (Foveon)
        ".erf",                             // Epson
        ".mef",                             // Mamiya
        ".rwl",                             // Leica
        ".srw",                             // Samsung
        ".raw",                             // generic/Panasonic legacy
    };

    public string Name => "LibRaw";

    public bool CanDecode(string path) => SupportedExtensions.Contains(Path.GetExtension(path));

    // No magic-byte sniff: most of the formats above are TIFF-structured
    // (same "II*\0"/"MM\0*" signature as DNG), so a content sniff can't
    // reliably disambiguate them from Mige.Codecs.Dng's DngImageDecoder.
    // Extension-based resolution (above) is the supported path; an
    // extensionless RAW file falls back to whatever decoder's sniff claims
    // it and will surface a clear error from Decode() if that's wrong.
    public bool CanDecode(ReadOnlySpan<byte> header) => false;

    public DecodedImage Decode(Stream stream) => Decode(stream, new DecodeContext());

    public DecodedImage Decode(Stream stream, DecodeContext context)
    {
        string dcrawEmu = DcrawEmuLocator.Resolve();

        string? source = ExternalTool.SourceFile(stream, context.SourcePath);
        string copyPath = Path.Combine(Path.GetTempPath(), $"mige-libraw-{Guid.NewGuid():N}.raw");
        // A full path: dcraw_emu would add one that starts with "." to the name of the input file, and write there.
        string ppmPath = Path.GetFullPath(Path.Combine(Path.GetTempPath(), $"mige-libraw-{Guid.NewGuid():N}.ppm"));
        try
        {
            if (source is null)
            {
                using var copy = new FileStream(copyPath, FileMode.Create, FileAccess.Write);
                stream.CopyTo(copy);
            }

            RunDcrawEmu(dcrawEmu, source ?? copyPath, ppmPath, context.BitDepth);
            // Always the colours of sRGB, so another space holds no more of them. sRGB itself keeps its numbers.
            return ColorConversion.Convert(
                ReadPpm(ppmPath, context.BitDepth), ColorConversion.Skia(RgbColorSpace.Srgb), context.ColorSpace ?? RgbColorSpace.Srgb);
        }
        finally
        {
            TryDelete(copyPath);
            TryDelete(ppmPath);
        }
    }

    private static void RunDcrawEmu(string dcrawEmuPath, string rawPath, string ppmPath, int bitDepth)
    {
        var psi = new ProcessStartInfo(dcrawEmuPath);
        psi.ArgumentList.Add("-w"); // use camera white balance when available
        psi.ArgumentList.Add("-g"); // the curve of sRGB (power, slope of the dark end); the default is that of BT.709
        psi.ArgumentList.Add("2.4");
        psi.ArgumentList.Add("12.92");
        if (bitDepth == 16) psi.ArgumentList.Add("-6"); // 16 bits per sample
        psi.ArgumentList.Add("-Z"); // without it the output goes next to the input
        psi.ArgumentList.Add(ppmPath);
        psi.ArgumentList.Add(rawPath);

        // dcraw_emu links dynamically against libraw (libraw.dll/libraw*.so),
        // installed alongside it by build\Get-LibRaw.ps1. Windows resolves
        // DLLs from the exe's own directory automatically; on Linux/macOS the
        // loader needs an explicit hint since dcraw_emu has no rpath set up
        // by our build.
        string? binDir = Path.GetDirectoryName(dcrawEmuPath);
        if (!string.IsNullOrEmpty(binDir))
        {
            AppendLibraryPath(psi, "LD_LIBRARY_PATH", binDir);
            AppendLibraryPath(psi, "DYLD_LIBRARY_PATH", binDir);
        }

        var (exitCode, stdout, stderr) = ExternalTool.Run(psi, message => new LibRawNotAvailableException(message));

        if (exitCode != 0 || !File.Exists(ppmPath))
        {
            string message = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            throw new MigeConversionException(
                $"dcraw_emu failed to decode the RAW file (exit code {exitCode}): {message.Trim()}");
        }
    }

    private static void AppendLibraryPath(ProcessStartInfo psi, string variable, string dir)
    {
        string? existing = Environment.GetEnvironmentVariable(variable);
        psi.Environment[variable] = string.IsNullOrEmpty(existing) ? dir : $"{dir}{Path.PathSeparator}{existing}";
    }

    /// <summary>
    /// Parses a binary PPM (P6) file into a <see cref="DecodedImage"/>: 8-bit, or 16-bit when
    /// <paramref name="bitDepth"/> asks for it and the file holds it.
    /// </summary>
    private static DecodedImage ReadPpm(string path, int bitDepth)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);

        string magic = ReadToken(stream);
        if (magic != "P6")
        {
            throw new MigeConversionException($"dcraw_emu produced an unexpected PPM format '{magic}' (expected P6).");
        }

        int width = ReadNumber(stream);
        int height = ReadNumber(stream);
        int maxVal = ReadNumber(stream);
        bool sixteen = maxVal == 65535 && bitDepth == 16;
        if (maxVal != 255 && !sixteen)
        {
            throw new MigeConversionException(
                $"dcraw_emu produced a {maxVal + 1L}-level PPM; expected maxval 255" +
                (bitDepth == 16 ? " or 65535." : "."));
        }

        if ((long)width * height > Array.MaxLength / 3)
        {
            throw new MigeConversionException($"dcraw_emu produced a {width} x {height} PPM, which is too large to hold.");
        }

        int sampleCount = width * height * 3;
        // Before the samples are allocated, so that a wrong header cannot ask for more than the file holds.
        if (stream.Length - stream.Position < (long)sampleCount * (sixteen ? 2 : 1))
        {
            throw new MigeConversionException("dcraw_emu produced a truncated PPM file.");
        }

        if (!sixteen)
        {
            var pixels = new byte[sampleCount];
            stream.ReadExactly(pixels);
            return new DecodedImage(width, height, pixels);
        }

        var samples = new ushort[sampleCount];
        // In parts: the bytes of a large image are more than one span holds.
        for (int start = 0; start < sampleCount;)
        {
            Span<ushort> part = samples.AsSpan(start, Math.Min(SamplesPerRead, sampleCount - start));
            stream.ReadExactly(MemoryMarshal.AsBytes(part));
            // A PPM holds the high byte first.
            if (BitConverter.IsLittleEndian) BinaryPrimitives.ReverseEndianness(part, part);
            start += part.Length; // ends at the count; a step of a full part could pass int.MaxValue
        }
        return new DecodedImage(width, height, samples);
    }

    /// <summary>Reads a header token that must be a number above 0.</summary>
    private static int ReadNumber(Stream stream)
    {
        string token = ReadToken(stream);
        return int.TryParse(token, NumberStyles.None, CultureInfo.InvariantCulture, out int number) && number > 0
            ? number
            : throw new MigeConversionException($"dcraw_emu produced a PPM file with '{token}' where a number above 0 belongs.");
    }

    /// <summary>
    /// Reads one whitespace-delimited PPM header token, skipping <c>#</c>
    /// comments, per the PPM (netpbm) format spec.
    /// </summary>
    private static string ReadToken(Stream stream)
    {
        var token = new System.Text.StringBuilder();
        bool inComment = false;
        int b;
        while ((b = stream.ReadByte()) != -1)
        {
            char c = (char)b;
            if (inComment)
            {
                if (c is '\n') inComment = false;
                continue;
            }

            if (c == '#' && token.Length == 0)
            {
                inComment = true;
                continue;
            }

            if (char.IsWhiteSpace(c))
            {
                if (token.Length > 0) return token.ToString();
                continue;
            }

            token.Append(c);
        }

        if (token.Length > 0) return token.ToString();
        throw new MigeConversionException("dcraw_emu produced a PPM file with a truncated header.");
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException)
        {
            // Best-effort temp-file cleanup.
        }
    }
}
