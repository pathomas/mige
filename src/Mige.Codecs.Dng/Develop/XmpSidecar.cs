namespace Mige.Codecs.Dng.Develop;

/// <summary>Finds and reads the <c>&lt;name&gt;.xmp</c> sidecar next to a source file.</summary>
public static class XmpSidecar
{
    /// <summary>
    /// Looks for <c>&lt;dir&gt;/&lt;base&gt;.xmp</c>, then <c>.XMP</c>. Returns false with
    /// <paramref name="problem"/> null when there is none, and false with <paramref name="problem"/> set
    /// when a file exists but cannot be read.
    /// </summary>
    public static bool TryRead(string? sourcePath, out byte[] packet, out string? problem)
    {
        packet = [];
        problem = null;
        if (string.IsNullOrEmpty(sourcePath)) return false;

        string? dir = Path.GetDirectoryName(Path.GetFullPath(sourcePath));
        string baseName = Path.GetFileNameWithoutExtension(sourcePath);
        if (dir is null || baseName.Length == 0) return false;

        foreach (string ext in new[] { ".xmp", ".XMP" })
        {
            string path = Path.Combine(dir, baseName + ext);
            if (!File.Exists(path)) continue;
            try
            {
                using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
                using var ms = new MemoryStream();
                file.CopyTo(ms);
                packet = ms.ToArray();
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                problem = $"could not read sidecar '{path}': {ex.Message}";
                return false;
            }
        }

        return false;
    }
}
