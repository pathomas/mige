using System.Diagnostics;
using System.Text.RegularExpressions;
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
/// The repo holds no libheif source or binary. This decoder shells out to a
/// <c>heif-dec</c> program: the one a release archive carries, or one built or
/// installed separately — see
/// <see cref="HeifDecLocator"/> for how it's located, and
/// <c>build\Get-Heif.ps1</c> for how to build one. The input file (or a
/// temporary copy, see <see cref="ExternalTool.SourceFile"/>) is decoded by
/// <c>heif-dec --png-compression-level 0 &lt;in.heic&gt; &lt;out.png&gt;</c>
/// (the only lossless output format <c>heif-dec</c> can write without extra
/// codec libraries mige doesn't build), and the resulting PNG is decoded into
/// RGB via <see cref="SkiaImageReader"/>.
///
/// <para>Of a file over 8 bits <c>heif-dec</c> writes a 16-bit PNG, with the samples shifted up to 16 bits (white in
/// a 10-bit file is 65472, not 65535), and when 16 bits are asked for those samples are kept. Every other file gives
/// 8 bits.</para>
///
/// <para>The colours are converted here, not by <c>heif-dec</c>, from the space that the boxes of the image name
/// (see <see cref="HeifColour"/>) or else its PNG.</para>
///
/// <para>Of a file with several images, the main one (its <c>pitm</c> box) is converted, with a note: a second run
/// decodes a temporary copy in which the others are hidden, see <see cref="HeifMainImage"/>.
/// <see cref="DecodeAll"/> gives them all, from one run.</para>
///
/// <para><b>Decode-only, by design:</b> there is no corresponding HEIC
/// encoder in mige. HEIC encoding needs the x265 HEVC encoder
/// (GPL-2.0-or-later); this codec only builds/uses libde265 (the HEVC
/// *decoder*, LGPL-3.0-or-commercial), so it can never produce HEIC output.
/// See README.md for the full licensing rationale.</para>
/// </remarks>
public sealed class HeifImageDecoder : IMultiImageDecoder
{
    private static readonly HashSet<string> SupportedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".heic", ".heif", ".hif",
    };

    private const string CompressionOption = "--png-compression-level";

    private readonly Action<string>? _diagnostics;

    /// <summary>Creates a decoder that gives no notes.</summary>
    public HeifImageDecoder()
        : this(diagnostics: null)
    {
    }

    /// <param name="diagnostics">
    /// Receives a human-readable note when a file holds several images, or a colour space that cannot be used.
    /// Can be called from several threads at once.
    /// </param>
    public HeifImageDecoder(Action<string>? diagnostics) => _diagnostics = diagnostics;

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

    public DecodedImage Decode(Stream stream) => Decode(stream, new DecodeContext());

    public DecodedImage Decode(Stream stream, DecodeContext context)
    {
        string heifDec = HeifDecLocator.Resolve();

        string? source = ExternalTool.SourceFile(stream, context.SourcePath);
        // A folder of its own, because heif-dec can write more files than the one it is asked for.
        string folder = Directory.CreateTempSubdirectory("mige-heif-").FullName;
        string copyPath = Path.Combine(folder, "in.heic");
        string outPath = Path.Combine(folder, "out.png");
        string? note = null;
        try
        {
            if (source is null) CopyInput(stream, copyPath);
            var run = RunHeifDec(heifDec, source ?? copyPath, outPath);

            int written = CountNumbered(outPath);
            if (written > 0 || !File.Exists(outPath))
            {
                // heif-dec stops at the first image it cannot decode: only a good run has written them all, and one
                // without any file can have failed at another image than the main one.
                note = written == 0 ? "heif-dec could not decode the whole file; converted only its main image"
                    : $"the file holds {(run.ExitCode == 0 ? written : "several")} images; converted the main one";

                outPath = Path.Combine(folder, "main.png");
                try
                {
                    if (source is not null) CopyInput(stream, copyPath);
                    DecodeMain(heifDec, copyPath, outPath, knownSeveral: written > 0);
                }
                // A second run that took too long says so itself.
                catch (Exception ex) when (written == 0 && ex is (MigeConversionException or IOException)
                    && ex.InnerException is not TimeoutException)
                {
                    throw Failure(run);
                }
            }
            else if (run.ExitCode != 0)
            {
                throw Failure(run);
            }

            bool noted = false;
            var image = ReadPng(outPath, source ?? copyPath, context, 1, 1, ref noted);
            if (note is not null) _diagnostics?.Invoke(NotePrefix(context) + note);
            return image;
        }
        finally
        {
            TryDelete(folder);
        }
    }

    /// <inheritdoc/>
    /// <remarks>Gives notes about colours only. An image that heif-dec cannot decode is an error, before any image is given.</remarks>
    public int DecodeAll(Stream stream, DecodeContext context, Action<int, int, DecodedImage> onImage)
    {
        string heifDec = HeifDecLocator.Resolve();

        string? source = ExternalTool.SourceFile(stream, context.SourcePath);
        string folder = Directory.CreateTempSubdirectory("mige-heif-").FullName;
        string copyPath = Path.Combine(folder, "in.heic");
        string outPath = Path.Combine(folder, "out.png");
        bool noted = false;
        try
        {
            if (source is null) CopyInput(stream, copyPath);
            var run = RunHeifDec(heifDec, source ?? copyPath, outPath);

            int numbered = CountNumbered(outPath);
            int count = numbered > 0 ? numbered : File.Exists(outPath) ? 1 : 0;
            // heif-dec stops at an image it cannot decode, but goes on, with exit code 0, after a file it cannot write.
            int stated = StatedCount(run.Output) ?? count;
            if (run.ExitCode != 0 || count == 0 || count != stated || run.Message.Contains("could not write image"))
            {
                throw numbered > 0 || stated > 1 ? NotAllError(run) : Failure(run);
            }

            for (int i = 1; i <= count; i++) GiveImage(numbered > 0 ? NumberedPath(outPath, i) : outPath, i, count);
            return count;
        }
        finally
        {
            TryDelete(folder);
        }

        // A method of its own, so that nothing holds the image when the next one is read.
        void GiveImage(string path, int index, int count)
        {
            var image = ReadPng(path, source ?? copyPath, context, index, count, ref noted);
            TryDelete(path);
            onImage(index, count, image);
        }
    }

    private static void CopyInput(Stream stream, string copyPath)
    {
        using var copy = new FileStream(copyPath, FileMode.Create, FileAccess.Write);
        stream.CopyTo(copy);
    }

    /// <summary>Reads image <paramref name="index"/> of <paramref name="count"/>, in the colour space that is wanted.</summary>
    /// <param name="heicPath">The file that heif-dec has made the PNG from.</param>
    /// <param name="noted">Whether the note that the colour boxes cannot be read was given. It is about the whole file.</param>
    private DecodedImage ReadPng(string path, string heicPath, DecodeContext context, int index, int count, ref bool noted)
    {
        Action<string>? note = _diagnostics is null ? null
            : text => _diagnostics(NotePrefix(context) + (count > 1 ? $"image {index}: " : "") + text);
        HeifColour? colour = null;
        string? problem = null;
        try
        {
            using var heic = new FileStream(heicPath, FileMode.Open, FileAccess.Read);
            colour = HeifColour.Read(heic, index, count);
        }
        // heif-dec has decoded the file, so this is no reason to fail.
        catch (Exception ex) when (ex is InvalidDataException or IOException or UnauthorizedAccessException)
        {
            problem = ex.Message;
        }

        using var pngStream = new FileStream(path, FileMode.Open, FileAccess.Read);
        // heif-dec writes the pixels upright. It also copies the EXIF data, normally with the orientation reset,
        // but an orientation left in the PNG must not turn the image a second time.
        const bool applyOrientation = false;
        if (colour is { Icc: null })
        {
            // Not what the PNG says: a heif-dec that writes the codes there would have them used twice.
            var image = SkiaImageReader.Decode(pngStream, context.BitDepth, applyOrientation);
            var (primaries, curve) = (colour.Primaries, colour.Curve);
            var space = primaries <= byte.MaxValue && curve <= byte.MaxValue ? ColorConversion.FromCicp((byte)primaries, (byte)curve) : null;
            return space is null
                ? ColorConversion.NotUsed(image, $"mige does not know the nclx codes {primaries}/{curve}", note)
                : ColorConversion.FromTagged(image, space, context.ColorSpace, note);
        }

        // The profile of the box is in the PNG too, unless heif-dec found it wrong. The reader must see it there,
        // because Skia uses some profiles itself.
        bool unknown = false;
        var result = SkiaImageReader.Decode(pngStream, context, note, applyOrientation, image =>
        {
            unknown = problem is not null;
            return unknown ? image with { ColorSpaceNoted = note is not null } : ColorConversion.FromIcc(image, colour?.Icc, context.ColorSpace, note);
        });
        if (unknown && !noted)
        {
            noted = true;
            _diagnostics?.Invoke($"{NotePrefix(context)}the colour boxes of the file cannot be read: {problem}; the numbers are kept as they are, as sRGB");
        }

        return result;
    }

    // Names the file, since batch mode interleaves files.
    private static string NotePrefix(DecodeContext context) =>
        string.IsNullOrEmpty(context.SourcePath) ? "Heif decoder: " : $"Heif decoder: {Path.GetFileName(context.SourcePath)}: ";

    /// <summary>How many files heif-dec has written in place of <paramref name="outPath"/>: out-1.png, out-2.png, ...</summary>
    private static int CountNumbered(string outPath)
    {
        int count = 0;
        while (File.Exists(NumberedPath(outPath, count + 1))) count++;
        return count;
    }

    private static string NumberedPath(string outPath, int number) => $"{Path.ChangeExtension(outPath, null)}-{number}.png";

    /// <summary>How many images heif-dec says the file has ("File contains 2 images"), or null without that line.</summary>
    private static int? StatedCount(string output) =>
        Regex.Match(output, @"File contains (\d+) image") is { Success: true } match
            && int.TryParse(match.Groups[1].ValueSpan, out int count) ? count : null;

    /// <summary>Hides all images but the main one in the file <paramref name="copyPath"/>, and decodes that.</summary>
    /// <param name="knownSeveral">False to give up, without a run, when the file holds no other image.</param>
    private static void DecodeMain(string heifDec, string copyPath, string outPath, bool knownSeveral)
    {
        try
        {
            using var file = new FileStream(copyPath, FileMode.Open, FileAccess.ReadWrite);
            if (HeifMainImage.HideOthers(file) == 0 && !knownSeveral) throw MainImageError("it is the only one");
        }
        catch (InvalidDataException ex)
        {
            throw MainImageError(ex.Message);
        }

        var run = RunHeifDec(heifDec, copyPath, outPath);
        if (CountNumbered(outPath) > 0) throw MainImageError("heif-dec still finds several");
        if (run.ExitCode == 0 && File.Exists(outPath)) return;

        // libheif takes a thumbnail or an auxiliary image off its list, also when the file names it as the main one.
        throw run.Message.Contains("doesn't contain any images")
            ? MainImageError("it is not an image of its own, but for example a thumbnail of another")
            : Failure(run);
    }

    private static MigeConversionException Failure((int ExitCode, string Message, string Output) run) =>
        new($"heif-dec failed to decode the HEIC/HEIF file (exit code {run.ExitCode}): {run.Message}");

    private static MigeConversionException NotAllError((int ExitCode, string Message, string Output) run) =>
        new($"heif-dec could not decode every image of the HEIC/HEIF file (exit code {run.ExitCode}): "
            + $"{run.Message.TrimEnd('.')}. Without --all-images only the main image is converted.");

    private static MigeConversionException MainImageError(string reason) =>
        new($"The HEIC/HEIF file holds several images, and its main one could not be converted: {reason}.");

    /// <summary>Runs heif-dec. The message is its error output, or its normal output when there is none.</summary>
    private static (int ExitCode, string Message, string Output) RunHeifDec(string heifDecPath, string inPath, string outPath)
    {
        // The PNG is read once and deleted, so compressing it only takes time.
        var (exitCode, stdout, stderr) = Run(heifDecPath, [CompressionOption, "0", inPath, outPath]);

        // An older heif-dec names the option it does not know and prints its help, with exit code 0.
        if (!File.Exists(outPath) && stderr.Contains(CompressionOption.TrimStart('-')))
        {
            (exitCode, stdout, stderr) = Run(heifDecPath, [inPath, outPath]);
        }

        return (exitCode, (string.IsNullOrWhiteSpace(stderr) ? stdout : stderr).Trim(), stdout);
    }

    private static (int ExitCode, string Output, string Error) Run(string heifDecPath, string[] arguments)
    {
        var psi = new ProcessStartInfo(heifDecPath, arguments);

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

        return ExternalTool.Run(psi, message => new HeifNotAvailableException(message));
    }

    private static void AppendLibraryPath(ProcessStartInfo psi, string variable, string dir)
    {
        string? existing = Environment.GetEnvironmentVariable(variable);
        psi.Environment[variable] = string.IsNullOrEmpty(existing) ? dir : $"{dir}{Path.PathSeparator}{existing}";
    }

    /// <summary>Deletes a file, or a folder with all in it.</summary>
    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
            else Directory.Delete(path, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Best-effort temp-file cleanup.
        }
    }
}
