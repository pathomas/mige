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
}
