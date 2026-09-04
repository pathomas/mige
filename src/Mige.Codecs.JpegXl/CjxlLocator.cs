using System.Runtime.InteropServices;

namespace Mige.Codecs.JpegXl;

/// <summary>Locates the libjxl <c>cjxl</c> command-line encoder.</summary>
public static class CjxlLocator
{
    public static string? ExplicitPath { get; set; }

    private const string EnvVarName = "MIGE_CJXL_PATH";

    public static string Resolve()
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
        string? onPath = FindOnPath(exeName);
        if (onPath is not null) return onPath;

        string? fromRepoTools = FindInRepoTools(exeName);
        if (fromRepoTools is not null) return fromRepoTools;

        throw new JpegXlNotAvailableException(
            $"Could not find '{exeName}'. Run build\\Get-JpegXl.ps1 (or " +
            "`dotnet build src\\Mige.Codecs.JpegXl -p:FetchJpegXl=true`), put cjxl on PATH, " +
            $"or set {EnvVarName}.");
    }

    private static string? FindInRepoTools(string exeName)
    {
        string rid = CurrentRid();
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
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

    private static string? FindOnPath(string exeName)
    {
        string? pathVar = Environment.GetEnvironmentVariable("PATH");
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
