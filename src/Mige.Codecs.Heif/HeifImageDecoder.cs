using System.Diagnostics;
using Mige.Codecs.Common;
using Mige.Core;

namespace Mige.Codecs.Heif;

/// <summary>
/// Decodes HEIC/HEIF files (e.g. iPhone photos) into a fully-rendered
/// <see cref="DecodedImage"/> using
/// <see href="https://github.com/strukturag/libheif">libheif</see>'s
/// <c>heif-dec</c> sample tool.
/// </summary>
/// <remarks>
/// mige does not build or bundle libheif. This decoder shells out to a
/// <c>heif-dec</c> binary that must already be built/installed — see
/// <see cref="HeifDecLocator"/> for how it's located, and
/// <c>build\Get-Heif.ps1</c> for how to build one. The input file is copied
/// to a temporary file, decoded by <c>heif-dec &lt;in.heic&gt; &lt;out.png&gt;</c>
/// (the only lossless output format <c>heif-dec</c> can write without extra
/// codec libraries mige doesn't build), and the resulting PNG is decoded into
/// RGB24 via <see cref="SkiaImageReader"/>.
///
/// <para><b>Decode-only, by design:</b> there is no corresponding HEIC
/// encoder in mige. HEIC encoding needs the x265 HEVC encoder
/// (GPL-2.0-or-later); this codec only builds/uses libde265 (the HEVC
/// *decoder*, LGPL-3.0-or-commercial), so it can never produce HEIC output.
/// See README.md for the full licensing rationale.</para>
/// </remarks>
public sealed class HeifImageDecoder : IImageDecoder
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".heic", ".heif", ".hif",
    };

    public string Name => "Heif";

    public bool CanDecode(string path) => SupportedExtensions.Contains(Path.GetExtension(path));

    public bool CanDecode(ReadOnlySpan<byte> header)
    {
        // ISOBMFF ("ftyp") box: 4-byte size, "ftyp", then a 4-byte brand.
        // HEIC/HEIF brands: heic/heix/hevc/hevx (single image), heim/heis
        // (image sequence variants), mif1/msf1 (generic HEIF containers).
        if (header.Length < 12) return false;
        if (header[4] != (byte)'f' || header[5] != (byte)'t' || header[6] != (byte)'y' || header[7] != (byte)'p')
        {
            return false;
        }

        string brand = System.Text.Encoding.ASCII.GetString(header.Slice(8, 4));
        return brand is "heic" or "heix" or "hevc" or "hevx" or "heim" or "heis" or "mif1" or "msf1";
    }

    public DecodedImage Decode(Stream stream)
    {
        string heifDec = HeifDecLocator.Resolve();

        string inPath = Path.Combine(Path.GetTempPath(), $"mige-heif-{Guid.NewGuid():N}.heic");
        string outPath = Path.Combine(Path.GetTempPath(), $"mige-heif-{Guid.NewGuid():N}.png");
        try
        {
            using (var inFile = new FileStream(inPath, FileMode.Create, FileAccess.Write))
            {
                stream.CopyTo(inFile);
            }

            RunHeifDec(heifDec, inPath, outPath);

            using var pngStream = new FileStream(outPath, FileMode.Open, FileAccess.Read);
            return SkiaImageReader.DecodeToRgb24(pngStream);
        }
        finally
        {
            TryDelete(inPath);
            TryDelete(outPath);
        }
    }

    private static void RunHeifDec(string heifDecPath, string inPath, string outPath)
    {
        var psi = new ProcessStartInfo(heifDecPath)
        {
            UseShellExecute = false,
            RedirectStandardError = true,
            RedirectStandardOutput = true,
            CreateNoWindow = true,
        };
        psi.ArgumentList.Add(inPath);
        psi.ArgumentList.Add(outPath);

        // heif-dec links dynamically against libheif/libde265/libpng, all
        // installed alongside it by build\Get-Heif.ps1. Windows resolves
        // DLLs from the exe's own directory automatically; on Linux/macOS
        // the loader needs an explicit hint since heif-dec has no rpath set
        // up by our build.
        string? binDir = Path.GetDirectoryName(heifDecPath);
        if (!string.IsNullOrEmpty(binDir))
        {
            AppendLibraryPath(psi, "LD_LIBRARY_PATH", binDir);
            AppendLibraryPath(psi, "DYLD_LIBRARY_PATH", binDir);
        }

        using var process = Process.Start(psi)
            ?? throw new HeifNotAvailableException($"Failed to start '{heifDecPath}'.");

        string stderr = process.StandardError.ReadToEnd();
        string stdout = process.StandardOutput.ReadToEnd();
        process.WaitForExit();

        if (process.ExitCode != 0 || !File.Exists(outPath))
        {
            string message = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
            throw new MigeConversionException(
                $"heif-dec failed to decode the HEIC/HEIF file (exit code {process.ExitCode}): {message.Trim()}");
        }
    }

    private static void AppendLibraryPath(ProcessStartInfo psi, string variable, string dir)
    {
        string? existing = Environment.GetEnvironmentVariable(variable);
        psi.Environment[variable] = string.IsNullOrEmpty(existing) ? dir : $"{dir}{Path.PathSeparator}{existing}";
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
