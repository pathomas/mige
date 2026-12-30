using System.Diagnostics;
using Mige.Codecs.Common;
using Mige.Core;

namespace Mige.Codecs.Jpegli;

/// <summary>
/// Encodes a <see cref="DecodedImage"/> to JPEG using Google's
/// <see href="https://github.com/google/jpegli">jpegli</see> encoder — an
/// improved, libjpeg62 ABI-compatible JPEG encoder that generally produces
/// smaller files at equal perceptual quality than a standard libjpeg/
/// SkiaSharp encode. Claims the <c>"jpegli"</c> output format token (not
/// <c>"jpg"</c>/<c>"jpeg"</c>, which stay mapped to
/// <see cref="Mige.Codecs.Common.JpegImageEncoder"/>) so callers opt in
/// explicitly via <c>--format jpegli</c>.
/// </summary>
/// <remarks>
/// The repo holds no jpegli source or binary. This encoder shells out to a
/// <c>cjpegli</c> program: the one a release archive carries, or one built or
/// installed separately — see
/// <see cref="CjpegliLocator"/> for how it's located. The <see cref="DecodedImage"/>
/// is handed to <c>cjpegli</c> as a temporary PPM (P6) file, one of cjpegli's
/// supported input formats, and the resulting JPEG bytes are read back.
/// The ICC profile of an image that is not sRGB goes along in a file of its own.
/// </remarks>
public sealed class JpegliImageEncoder : IImageEncoder
{
    public string Name => "Jpegli";

    public bool CanEncode(string format) => format.Equals("jpegli", StringComparison.OrdinalIgnoreCase);

    public byte[] Encode(DecodedImage image, EncodeOptions options)
    {
        image.Validate();

        string cjpegli = CjpegliLocator.Resolve();

        string ppmPath = Path.Combine(Path.GetTempPath(), $"mige-jpegli-{Guid.NewGuid():N}.ppm");
        string jpgPath = Path.Combine(Path.GetTempPath(), $"mige-jpegli-{Guid.NewGuid():N}.jpg");
        string? iccPath = image.ColorSpace == RgbColorSpace.Srgb
            ? null
            : Path.Combine(Path.GetTempPath(), $"mige-jpegli-{Guid.NewGuid():N}.icc");
        try
        {
            if (iccPath is not null) File.WriteAllBytes(iccPath, IccProfile.For(image.ColorSpace));
            WritePpm(ppmPath, image);
            RunCjpegli(cjpegli, ppmPath, jpgPath, options, iccPath);
            return File.ReadAllBytes(jpgPath);
        }
        finally
        {
            TryDelete(ppmPath);
            TryDelete(jpgPath);
            if (iccPath is not null) TryDelete(iccPath);
        }
    }

    /// <summary>Writes <paramref name="image"/> as a binary PPM (P6) file.</summary>
    private static void WritePpm(string path, DecodedImage image)
    {
        using var stream = new FileStream(path, FileMode.Create, FileAccess.Write);
        string header = $"P6\n{image.Width} {image.Height}\n255\n";
        stream.Write(System.Text.Encoding.ASCII.GetBytes(header));
        stream.Write(image.Pixels);
    }

    private static void RunCjpegli(string cjpegliPath, string ppmPath, string jpgPath, EncodeOptions options, string? iccPath)
    {
        var psi = new ProcessStartInfo(cjpegliPath);
        psi.ArgumentList.Add(ppmPath);
        psi.ArgumentList.Add(jpgPath);
        psi.ArgumentList.Add($"--quality={Math.Clamp(options.Quality, 1, 100)}");
        if (iccPath is not null)
        {
            psi.ArgumentList.Add("-x");
            psi.ArgumentList.Add($"icc_pathname={iccPath}");
        }

        var (exitCode, _, stderr) = ExternalTool.Run(psi, message => new JpegliNotAvailableException(message));

        if (exitCode != 0)
        {
            throw new JpegliNotAvailableException(
                $"cjpegli exited with code {exitCode}: {stderr.Trim()}");
        }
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
