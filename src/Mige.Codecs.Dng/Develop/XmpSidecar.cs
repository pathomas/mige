namespace Mige.Codecs.Dng.Develop;

/// <summary>Finds and reads the <c>&lt;name&gt;.xmp</c> sidecar next to a source file.</summary>
public static class XmpSidecar
{
    /// <summary>Sidecars larger than this are refused unread (4 MB; Camera Raw's are a few kilobytes).</summary>
    public const long MaxBytes = 4 * 1024 * 1024;

    /// <summary>
    /// Looks for <c>&lt;dir&gt;/&lt;base&gt;.xmp</c>, then <c>.XMP</c>. Returns false with
    /// <paramref name="path"/> and <paramref name="problem"/> null when there is none, and false with
    /// both set when a file exists but cannot be read or is larger than <see cref="MaxBytes"/>.
    /// </summary>
    /// <param name="path">The sidecar found (read or not), so notes can name the file actually used.</param>
    public static bool TryRead(string? sourcePath, out byte[] packet, out string? path, out string? problem)
    {
        packet = [];
        path = null;
        problem = null;
        if (string.IsNullOrEmpty(sourcePath)) return false;

        string? dir = Path.GetDirectoryName(Path.GetFullPath(sourcePath));
        string baseName = Path.GetFileNameWithoutExtension(sourcePath);
        if (dir is null || baseName.Length == 0) return false;

        foreach (string ext in new[] { ".xmp", ".XMP" })
        {
            string candidate = Path.Combine(dir, baseName + ext);
            if (!File.Exists(candidate)) continue;
            path = candidate;
            try
            {
                using var file = new FileStream(candidate, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                if (file.Length > MaxBytes)
                {
                    problem = $"sidecar '{candidate}' is larger than 4 MB";
                    return false;
                }

                using var ms = new MemoryStream();
                file.CopyTo(ms);
                packet = ms.ToArray();
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem = $"could not read sidecar '{candidate}': {ex.Message}";
                return false;
            }
        }

        return false;
    }

    /// <summary>
    /// The settings of a source file, in source order: the sidecar next to <paramref name="sourcePath"/>,
    /// then <paramref name="embeddedXmp"/>. A sidecar that cannot be read or parsed, or that has no
    /// <c>crs:</c> content at all, falls back to the embedded XMP with one note; embedded XMP that cannot
    /// be parsed gives no settings with one note. Last, a floating-point DNG whose settings have no
    /// <c>crs:ProcessVersion</c> (a file Camera Raw never processed, or no settings at all) gets
    /// <see cref="CameraRawDefaults.Unprocessed"/> underneath, and one note; an integer DNG keeps its settings as
    /// read. Neither throws. Overrides are not applied here (<see cref="DngDevelop.Render"/> applies them on top).
    /// This overload reads whether the DNG is floating point from <paramref name="sourcePath"/>
    /// (<see cref="DngSource.IsFloatingPoint(string?)"/>), only when there is no <c>crs:ProcessVersion</c>; without a
    /// readable path it takes the file as not floating point. A caller that has parsed the file already passes the
    /// flag instead.
    /// </summary>
    public static DevelopSettings ReadSettings(string? sourcePath, ReadOnlyMemory<byte> embeddedXmp, Action<string> note) =>
        ReadSettings(sourcePath, embeddedXmp, () => DngSource.IsFloatingPoint(sourcePath), note);

    /// <summary>
    /// <see cref="ReadSettings(string?, ReadOnlyMemory{byte}, Action{string})"/> with whether the DNG is floating point
    /// given (<see cref="DngDevelop.Prepare(Stream, out bool)"/> gives it), so the file is not opened again and a
    /// stream with no path gets the defaults too. <paramref name="sourcePath"/> is used only to find the sidecar.
    /// </summary>
    public static DevelopSettings ReadSettings(string? sourcePath, ReadOnlyMemory<byte> embeddedXmp, bool floatingPoint, Action<string> note) =>
        ReadSettings(sourcePath, embeddedXmp, () => floatingPoint, note);

    private static DevelopSettings ReadSettings(string? sourcePath, ReadOnlyMemory<byte> embeddedXmp, Func<bool> floatingPoint, Action<string> note)
    {
        ArgumentNullException.ThrowIfNull(note);
        var settings = ReadFileSettings(sourcePath, embeddedXmp, note);
        if (settings.GetString("ProcessVersion") is not null || !floatingPoint()) return settings;

        // Camera Raw never processed this file, so it renders it with its defaults; so does Mige, for floating-point
        // files only: the reference set has no unprocessed integer DNG to check the defaults on.
        note(CameraRawDefaults.UnprocessedNote);
        return settings.Under(CameraRawDefaults.Unprocessed);
    }

    private static DevelopSettings ReadFileSettings(string? sourcePath, ReadOnlyMemory<byte> embeddedXmp, Action<string> note)
    {
        if (TryRead(sourcePath, out byte[] sidecar, out string? sidecarPath, out string? problem))
        {
            string name = Path.GetFileName(sidecarPath)!;
            try
            {
                var parsed = DevelopSettings.Parse(sidecar);
                if (parsed.HasCameraRawContent) return parsed;
                note($"sidecar '{name}' has no Camera Raw settings; using the XMP in the file");
            }
            catch (FormatException ex)
            {
                note($"sidecar '{name}' ignored, using the XMP in the file: {ex.Message}");
            }
        }
        else if (problem is not null)
        {
            note($"{problem}; using the XMP in the file");
        }

        try
        {
            return DevelopSettings.Parse(embeddedXmp.Span);
        }
        catch (FormatException ex)
        {
            note($"the XMP in the file is not valid, Camera Raw settings ignored: {ex.Message}");
            return DevelopSettings.Empty;
        }
    }
}
