using System.IO.Enumeration;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Tiff;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Codecs.Dng.Develop.Tone;

namespace Mige.DevelopFit;

/// <summary>One DNG of a reference folder, with its Camera Raw JPEG when there is one.</summary>
/// <param name="Name">The file name without its extension.</param>
/// <param name="Group">
/// The active <see cref="ReferenceSet.GroupNames"/>, then the families <c>ToneCurve</c>, <c>Parametric</c>,
/// <c>HSL</c> and <c>CropAngle</c>, then <c>Look</c> (a look of the file's own), then <c>Defaults</c> (Camera Raw's
/// defaults were applied: a floating-point file with no <c>crs:ProcessVersion</c>), joined with <c>+</c>, or
/// <c>"none"</c>, which an integer file with no <c>crs:</c> settings at all is.
/// </param>
/// <param name="ExcludeReason">Why the case is left out of aggregates and fits (a plain run still renders it), or null.</param>
/// <param name="SidecarNote">What was wrong with the sidecar or the XMP when the settings were read, or null.</param>
public sealed record ReferenceCase(string Name, string DngPath, string? JpegPath, string Group, string? ExcludeReason, string? SidecarNote = null);

/// <summary>A folder of DNG + Camera Raw JPEG pairs. Only ever reads the folder.</summary>
public static class ReferenceSet
{
    public static readonly IReadOnlyList<string> GroupNames =
    [
        "Exposure2012", "Contrast2012", "Highlights2012", "Shadows2012", "Whites2012", "Blacks2012",
        "Vibrance", "Saturation", "Temperature", "Tint",
    ];

    // Settings too many to name in a group one by one: one token when any of them is active, in this order.
    private static readonly (string Token, IReadOnlyList<string> Names)[] Families =
    [
        ("ToneCurve", ["ToneCurvePV2012", "ToneCurvePV2012Red", "ToneCurvePV2012Green", "ToneCurvePV2012Blue"]),
        ("Parametric", ToneCurvePanel.ParametricNames),
        ("HSL", HslAdjust.Names),
        ("CropAngle", ["CropAngle"]),
    ];

    // Corrections Mige cannot reproduce at all, so their files say nothing about a slider's accuracy.
    private static readonly string[] LocalAdjustments =
    [
        "MaskGroupBasedCorrections", "GradientBasedCorrections", "CircularGradientBasedCorrections",
        "PaintBasedCorrections", "RetouchAreas", "RemoveAreas", "PointColors", "LensBlur",
    ];

    /// <summary>
    /// Every <c>*.dng</c> in <paramref name="folder"/> (not its subfolders), ordinal by name, optionally
    /// only those whose file name matches <paramref name="fileGlob"/> (<c>*</c> and <c>?</c>, ignoring case).
    /// A file whose XMP cannot be read is still a case, with no settings: rendering it reports why.
    /// </summary>
    public static IReadOnlyList<ReferenceCase> Scan(string folder, string? fileGlob = null) =>
        Files(folder, ".dng")
            .Where(path => fileGlob is null || FileSystemName.MatchesSimpleExpression(fileGlob, Path.GetFileName(path)))
            .Select(Read)
            .OrderBy(c => c.Name, StringComparer.Ordinal)
            .ToList();

    /// <summary>The <c>*.jpg</c> files (test renders aside) with no DNG of the same name, ordinal by name.</summary>
    public static IReadOnlyList<string> Orphans(string folder)
    {
        var dngNames = Files(folder, ".dng").Select(Path.GetFileNameWithoutExtension).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return Files(folder, ".jpg")
            .Where(path => !IsTestJpeg(path) && !dngNames.Contains(Path.GetFileNameWithoutExtension(path)))
            .Order(StringComparer.Ordinal)
            .ToList();
    }

    /// <summary>
    /// The XMP packet (empty when there is none) and profile name of IFD 0, read from the container
    /// without decoding or preparing the raster.
    /// </summary>
    public static (ReadOnlyMemory<byte> Xmp, string? ProfileName) ReadEmbedded(string dngPath)
    {
        using var file = File.OpenRead(dngPath);
        using var stream = new DngStream(file, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
        var ifd0 = DngContainer.Parse(stream).TopLevelIfds[0];
        var xmp = ifd0.Find(DngTagCode.XMP);
        return (xmp is null ? ReadOnlyMemory<byte>.Empty : CameraProfileReader.ReadTagBytes(stream, xmp),
            CameraProfileReader.ReadAsciiTag(stream, ifd0, DngTagCode.ProfileName));
    }

    // dngSharp's own renders, which sit next to the references.
    private static bool IsTestJpeg(string path) =>
        path.EndsWith(".cpu.test.jpg", StringComparison.OrdinalIgnoreCase)
        || path.EndsWith(".gpu.test.jpg", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> Files(string folder, string extension) =>
        Directory.EnumerateFiles(Path.GetFullPath(folder))
            .Where(path => Path.GetExtension(path).Equals(extension, StringComparison.OrdinalIgnoreCase));

    private static ReferenceCase Read(string dngPath)
    {
        string name = Path.GetFileNameWithoutExtension(dngPath);
        string jpeg = Path.ChangeExtension(dngPath, ".jpg");
        var notes = new List<string>();
        var settings = Settings(dngPath, notes.Add);

        var active = GroupNames.Where(n => CameraRawDefaults.IsActive(settings, n)).ToList();
        active.AddRange(Families.Where(f => f.Names.Any(n => CameraRawDefaults.IsActive(settings, n))).Select(f => f.Token));
        // A file Camera Raw never processed renders with its defaults: "Defaults" names that, in place of their
        // Adobe Color look, so these files stay apart from looks the user chose.
        bool defaults = notes.Contains(CameraRawDefaults.UnprocessedNote);
        bool ownLook = (settings.Structured.ContainsKey("Look") || settings.GetString("Look") is not null)
            && !(defaults && CameraRawDefaults.IsUnprocessedPacket(settings.Packet));
        if (ownLook) active.Add("Look");
        if (defaults) active.Add("Defaults");

        var local = LocalAdjustments.Where(n => CameraRawDefaults.IsActive(settings, n)).ToList();

        return new ReferenceCase(
            name,
            dngPath,
            File.Exists(jpeg) && !IsTestJpeg(jpeg) ? jpeg : null,
            active.Count > 0 ? string.Join('+', active) : "none",
            local.Count > 0 ? $"local adjustments: {string.Join(", ", local)}" : null,
            notes.Count > 0 ? string.Join("; ", notes) : null);
    }

    /// <summary>The settings the decoder would use for this file, read without preparing it.</summary>
    internal static DevelopSettings Settings(string dngPath, Action<string> note)
    {
        ReadOnlyMemory<byte> embedded = ReadOnlyMemory<byte>.Empty;
        try
        {
            embedded = ReadEmbedded(dngPath).Xmp;
        }
        catch (Exception ex) when (ex is not (OperationCanceledException or OutOfMemoryException))
        {
            // Unreadable or corrupt: a sidecar still applies.
        }

        return XmpSidecar.ReadSettings(dngPath, embedded, note);
    }
}
