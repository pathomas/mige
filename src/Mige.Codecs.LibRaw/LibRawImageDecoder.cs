using System.Diagnostics;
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
/// mige does not build or bundle LibRaw. This decoder shells out to a
/// <c>dcraw_emu</c> binary that must already be built/installed — see
/// <see cref="DcrawEmuLocator"/> for how it's located. The input RAW file is
/// copied to a temporary file, decoded by <c>dcraw_emu -w -Z &lt;out.ppm&gt;</c>
/// (camera white balance, default sRGB/gamma rendering, 8-bit output), and the
/// resulting binary PPM (P6) is parsed directly into RGB24.
///
/// <para>Deliberately does <b>not</b> claim <c>.dng</c>/<c>.tif</c>/<c>.tiff</c>
/// — those stay with <see cref="Mige.Codecs.Dng.DngImageDecoder"/>. LibRaw can
/// also decode plain DNGs, but mige only routes to it for RAW extensions the
/// DNG decoder doesn't already own, so the two never compete for the same
/// file.</para>
/// </remarks>
public sealed class LibRawImageDecoder : IImageDecoder
{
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

    public DecodedImage Decode(Stream stream)
    {
        string dcrawEmu = DcrawEmuLocator.Resolve();

        string rawPath = Path.Combine(Path.GetTempPath(), $"mige-libraw-{Guid.NewGuid():N}.raw");
        string ppmPath = Path.Combine(Path.GetTempPath(), $"mige-libraw-{Guid.NewGuid():N}.ppm");
        try
        {
            using (var rawFile = new FileStream(rawPath, FileMode.Create, FileAccess.Write))
            {
                stream.CopyTo(rawFile);
            }

            RunDcrawEmu(dcrawEmu, rawPath, ppmPath);
            return ReadPpm(ppmPath);
        }
        finally
        {
            TryDelete(rawPath);
            TryDelete(ppmPath);
        }
    }

    private static void RunDcrawEmu(string dcrawEmuPath, string rawPath, string ppmPath)
    {
        var psi = new ProcessStartInfo(dcrawEmuPath)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add("-w"); // use camera white balance when available
        psi.ArgumentList.Add("-Z");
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

        using var process = Process.Start(psi)
            ?? throw new LibRawNotAvailableException($"Failed to start '{dcrawEmuPath}'.");

        string stderr = process.StandardError.ReadToEnd();
        string stdout = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        if (process.ExitCode != 0 || !File.Exists(ppmPath))
        {
            string message = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            throw new MigeConversionException(
                $"dcraw_emu failed to decode the RAW file (exit code {process.ExitCode}): {message.Trim()}");
        }
    }

    private static void AppendLibraryPath(ProcessStartInfo psi, string variable, string dir)
    {
        string? existing = Environment.GetEnvironmentVariable(variable);
        psi.Environment[variable] = string.IsNullOrEmpty(existing) ? dir : $"{dir}{Path.PathSeparator}{existing}";
    }

    /// <summary>Parses a binary PPM (P6, 8-bit) file into a <see cref="DecodedImage"/>.</summary>
    private static DecodedImage ReadPpm(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read);

        string magic = ReadToken(stream);
        if (magic != "P6")
        {
            throw new MigeConversionException($"dcraw_emu produced an unexpected PPM format '{magic}' (expected P6).");
        }

        int width = int.Parse(ReadToken(stream));
        int height = int.Parse(ReadToken(stream));
        int maxVal = int.Parse(ReadToken(stream));
        if (maxVal != 255)
        {
            throw new MigeConversionException(
                $"dcraw_emu produced a {maxVal + 1}-level PPM; only 8-bit (maxval 255) output is supported.");
        }

        int pixelCount = checked(width * height * 3);
        var pixels = new byte[pixelCount];
        int totalRead = 0;
        while (totalRead < pixelCount)
        {
            int read = stream.Read(pixels, totalRead, pixelCount - totalRead);
            if (read == 0) throw new MigeConversionException("dcraw_emu produced a truncated PPM file.");
            totalRead += read;
        }

        return new DecodedImage(width, height, pixels);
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
