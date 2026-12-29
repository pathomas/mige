using System.Runtime.InteropServices;

namespace Mige.Codecs.JpegXl;

/// <summary>Locates the libjxl <c>cjxl</c> command-line encoder.</summary>
public static class CjxlLocator
{
    public static string? ExplicitPath { get; set; }

    private const string EnvVarName = "MIGE_CJXL_PATH";

    /// <summary>
    /// Resolves the full path to <c>cjxl</c>, checking (in order)
    /// <see cref="ExplicitPath"/>, the <c>MIGE_CJXL_PATH</c> environment
    /// variable, <c>tools\jpegxl\&lt;rid&gt;\</c> beside the application
    /// (where a release carries it), <c>PATH</c>, and finally
    /// <c>tools\jpegxl\&lt;rid&gt;\</c> in a folder above it. Throws
    /// <see cref="JpegXlNotAvailableException"/> if none resolve to an existing file.
    /// </summary>
    public static string Resolve() =>
        Resolve(AppContext.BaseDirectory, Environment.GetEnvironmentVariable("PATH"));

    /// <summary><see cref="Resolve()"/> with the application folder and <c>PATH</c> given.</summary>
    internal static string Resolve(string baseDirectory, string? pathVariable)
    {
        if (!string.IsNullOrWhiteSpace(ExplicitPath))
        {
            if (File.Exists(ExplicitPath)) return ExplicitPath;
            throw new JpegXlNotAvailableException(
                $"CjxlLocator.ExplicitPath is set to '{ExplicitPath}', but no file exists there.");
        }

        string? envPath = Environment.GetEnvironmentVariable(EnvVarName);
        if (!string.IsNullOrWhiteSpace(envPath))
        {
            if (File.Exists(envPath)) return envPath;
            throw new JpegXlNotAvailableException(
                $"{EnvVarName} is set to '{envPath}', but no file exists there.");
        }

        string exeName = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "cjxl.exe" : "cjxl";
        string bundled = Path.Combine(baseDirectory, "tools", "jpegxl", CurrentRid(), exeName);
        if (File.Exists(bundled)) return bundled;

        string? onPath = FindOnPath(exeName, pathVariable);
        if (onPath is not null) return onPath;

        string? fromRepoTools = FindInRepoTools(baseDirectory, exeName);
        if (fromRepoTools is not null) return fromRepoTools;

        throw new JpegXlNotAvailableException(
            $"Could not find '{exeName}'. Run build\\Get-JpegXl.ps1 (or " +
            "`dotnet build src\\Mige.Codecs.JpegXl -p:FetchJpegXl=true`), put cjxl on PATH or in " +
            $"{Path.Combine("tools", "jpegxl", CurrentRid())} beside mige, or set {EnvVarName}.");
    }

    private static string? FindInRepoTools(string baseDirectory, string exeName)
    {
        string rid = CurrentRid();
        var dir = new DirectoryInfo(baseDirectory);
        for (int i = 0; dir is not null && i < 8; i++, dir = dir.Parent)
        {
            string candidate = Path.Combine(dir.FullName, "tools", "jpegxl", rid, exeName);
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
            try { candidate = Path.Combine(dir.Trim(), exeName); }
            catch (ArgumentException) { continue; }
            if (File.Exists(candidate)) return candidate;
        }

        return null;
    }
}
