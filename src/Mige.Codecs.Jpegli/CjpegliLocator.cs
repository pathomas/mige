using System.Runtime.InteropServices;

namespace Mige.Codecs.Jpegli;

/// <summary>
/// Locates the <c>cjpegli</c> executable built from
/// <see href="https://github.com/google/jpegli">google/jpegli</see>. mige
/// never bundles or builds jpegli itself — it only shells out to a binary
/// the caller has already built/installed, the same way the rest of the
/// codec projects only ever reference sibling codec libraries read-only.
/// </summary>
public static class CjpegliLocator
{
    /// <summary>
    /// Overrides discovery with an explicit path to the <c>cjpegli</c>
    /// binary. Takes precedence over the <c>MIGE_CJPEGLI_PATH</c>
    /// environment variable and <c>PATH</c> search.
    /// </summary>
    public static string? ExplicitPath { get; set; }

    private const string EnvVarName = "MIGE_CJPEGLI_PATH";

    /// <summary>
    /// Resolves the full path to the <c>cjpegli</c> executable, checking
    /// (in order) <see cref="ExplicitPath"/>, the <c>MIGE_CJPEGLI_PATH</c>
    /// environment variable, and finally <c>PATH</c>. Throws
    /// <see cref="JpegliNotAvailableException"/> with build/install
    /// instructions if none resolve to an existing file.
    /// </summary>
    public static string Resolve()
    {
        if (!string.IsNullOrWhiteSpace(ExplicitPath))
        {
            if (File.Exists(ExplicitPath)) return ExplicitPath;
            throw new JpegliNotAvailableException(
                $"CjpegliLocator.ExplicitPath is set to '{ExplicitPath}', but no file exists there.");
        }

        string? envPath = Environment.GetEnvironmentVariable(EnvVarName);
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            if (File.Exists(envPath)) return envPath;
            throw new JpegliNotAvailableException(
                $"{EnvVarName} is set to '{envPath}', but no file exists there.");
        }

        string exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "cjpegli.exe" : "cjpegli";
        string? onPath = FindOnPath(exeName);
        if (onPath is not null) return onPath;

        throw new JpegliNotAvailableException(
            $"Could not find a '{exeName}' executable. mige encodes 'jpegli' output by shelling out to " +
            "cjpegli from https://github.com/google/jpegli — build it (see that repo's " +
            "doc/building_and_testing.md) and either put it on PATH, or point mige at it via the " +
            $"{EnvVarName} environment variable.");
    }

    private static string? FindOnPath(string exeName)
    {
        string? pathVar = Environment.GetEnvironmentVariable("PATH");
        if (string.IsNullOrEmpty(pathVar)) return null;

        foreach (string dir in pathVar.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            string candidate;
            try
            {
                candidate = Path.Combine(dir.Trim(), exeName);
            }
            catch (ArgumentException)
            {
                continue; // malformed PATH entry
            }

            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }
}
