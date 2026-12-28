using Mige.Codecs.Avif;
using Mige.Codecs.Heif;
using Mige.Codecs.LibRaw;

namespace Mige.Tests.Support;

/// <summary>Makes the stand-in work as avifenc, heif-dec and dcraw_emu, and collects how it was called.</summary>
internal sealed class WorkingTool : IDisposable
{
    private const string LogVariable = "MIGE_TEST_TOOL_LOG";
    private const string ModeVariable = "MIGE_TEST_TOOL_MODE";

    /// <summary>The path of the stand-in itself.</summary>
    public static readonly string Program =
        Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "Mige.Tests.NoisyTool.exe" : "Mige.Tests.NoisyTool");

    private readonly string _log = Path.Combine(Path.GetTempPath(), $"mige-test-tool-{Guid.NewGuid():N}.log");

    /// <param name="mode">
    /// "old": refuse options that start with "--", as a heif-dec that does not know them. "images": write the images
    /// of a <see cref="HeifBoxes"/> file that are not hidden, as heif-dec does, up to the first it cannot decode.
    /// "old-images": both. "main-is-thumbnail": as "images", but an image alone does not count. "several": always write two images, whatever the file says. "fail": exit code 1.
    /// </param>
    public WorkingTool(string? mode = null)
    {
        Environment.SetEnvironmentVariable(ModeVariable, mode);
        Environment.SetEnvironmentVariable(LogVariable, _log);
        AvifEncLocator.ExplicitPath = HeifDecLocator.ExplicitPath = DcrawEmuLocator.ExplicitPath = Program;
    }

    /// <summary>The arguments of each run so far.</summary>
    public string[][] Runs => [.. File.ReadAllLines(_log).Select(line => line.Split('|'))];

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ModeVariable, null);
        AvifEncLocator.ExplicitPath = HeifDecLocator.ExplicitPath = DcrawEmuLocator.ExplicitPath = null;
        Environment.SetEnvironmentVariable(LogVariable, null);
        File.Delete(_log);
    }
}
