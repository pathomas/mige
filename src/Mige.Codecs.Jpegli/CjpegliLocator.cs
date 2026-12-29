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
    /// environment variable, <c>tools\jpegli\&lt;rid&gt;\</c> beside the
    /// application (where a release carries it), <c>PATH</c>, and finally
    /// <c>tools\jpegli\&lt;rid&gt;\</c> in a folder above it. Throws
    /// <see cref="JpegliNotAvailableException"/> with build/install
    /// instructions if none resolve to an existing file.
    /// </summary>
    public static string Resolve() =>
        Resolve(AppContext.BaseDirectory, Environment.GetEnvironmentVariable("PATH"));

    /// <summary><see cref="Resolve()"/> with the application folder and <c>PATH</c> given.</summary>
    internal static string Resolve(string baseDirectory, string? pathVariable)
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
        string bundled = Path.Combine(baseDirectory, "tools", "jpegli", CurrentRid(), exeName);
        if (File.Exists(bundled)) return bundled;

        string? onPath = FindOnPath(exeName, pathVariable);
        if (onPath is not null) return onPath;

        string? fromRepoTools = FindInRepoTools(baseDirectory, exeName);
        if (fromRepoTools is not null) return fromRepoTools;

        throw new JpegliNotAvailableException(
            $"Could not find a '{exeName}' executable. mige encodes 'jpegli' output by shelling out to " +
            "cjpegli from https://github.com/google/jpegli — either run build\\Get-Jpegli.ps1 (or " +
            "`dotnet build src\\Mige.Codecs.Jpegli -p:FetchJpegli=true`) to fetch and build it, or build " +
            "it yourself (see that repo's doc/building_and_testing.md) and either put it on PATH or in " +
            $"{Path.Combine("tools", "jpegli", CurrentRid())} beside mige, or point mige at it via the " +
            $"{EnvVarName} environment variable.");
    }

    /// <summary>
    /// Searches for a <c>cjpegli</c> built by <c>build\Get-Jpegli.ps1</c> at
    /// <c>&lt;repoRoot&gt;\tools\jpegli\&lt;rid&gt;\cjpegli(.exe)</c>, walking
    /// upward from the running assembly's directory to find the repo root
    /// (works for both `dotnet run` from a project's bin\ output and the
    /// checked-out repo layout in general).
    /// </summary>
    private static string? FindInRepoTools(string baseDirectory, string exeName)
    {
        string rid = CurrentRid();
        var dir = new DirectoryInfo(baseDirectory);
        for (int i = 0; dir is not null && i < 8; i++, dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "tools", "jpegli", rid, exeName);
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }

    private static string CurrentRid()
    {
        string archTag = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.X86 => "x86",
            Architecture.Arm64 => "arm64",
            Architecture.Arm => "arm",
            var other => other.ToString().ToLowerInvariant(),
        };

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows)) return $"win-{archTag}";
        if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX)) return $"osx-{archTag}";
        return $"linux-{archTag}";
    }

    private static string? FindOnPath(string exeName, string? pathVar)
    {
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
