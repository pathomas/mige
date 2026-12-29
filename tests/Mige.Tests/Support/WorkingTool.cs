using System.Diagnostics;
using Mige.Codecs.Avif;
using Mige.Codecs.Heif;
using Mige.Codecs.Jpegli;
using Mige.Codecs.JpegXl;
using Mige.Codecs.LibRaw;

namespace Mige.Tests.Support;

/// <summary>Makes the stand-in work as the five tools, and collects how it was called.</summary>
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
    /// "old-images": both. "main-is-thumbnail": as "images", but an image alone does not count.
    /// "cut-off-image": as "images", but the second file lacks its end, with a message and exit code 0.
    /// "lost-image": as "images", but the second file is missing, with exit code 0 and no message. "several": always write two images, whatever the file says. "fail": exit code 1.
    /// "hang": do not end. "hang-with-child": the same, with a child that holds the pipes. "leave-child": end, and leave
    /// that child. "hang-second": "images", then "hang" from the second run on. "bad-output", "bad-error": write a byte
    /// that is not UTF-8 to that pipe, and hang.
    /// </param>
    public WorkingTool(string? mode = null)
    {
        Environment.SetEnvironmentVariable(ModeVariable, mode);
        Environment.SetEnvironmentVariable(LogVariable, _log);
        SetPaths(Program);
    }

    /// <summary>The arguments of each run so far.</summary>
    public string[][] Runs => [.. ReadLines(_log).Select(line => line.Split('|'))];

    /// <summary>The process ids of the runs of modes that hang: each tool's, then its child's.</summary>
    public int[] ProcessIds => [.. ReadLines(Ids).Select(int.Parse)];

    private string Ids => _log + ".ids";

    // Empty without the file. The stand-in opens it for itself alone while it adds a line, so a read then is refused.
    private static string[] ReadLines(string path)
    {
        var waited = Stopwatch.StartNew();
        while (File.Exists(path))
        {
            try
            {
                return File.ReadAllLines(path);
            }
            catch (IOException) when (waited.Elapsed < TimeSpan.FromSeconds(10))
            {
                Thread.Sleep(5);
            }
        }

        return [];
    }

    /// <summary>The stand-in with that id, or null when it has ended.</summary>
    public static Process? Running(int id)
    {
        try
        {
            var process = Process.GetProcessById(id);
            // Linux keeps only 15 characters of the name.
            if (!process.HasExited && process.ProcessName.StartsWith("Mige.Tests.Nois", StringComparison.Ordinal)) return process;
            process.Dispose();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
        }

        return null;
    }

    public void Dispose()
    {
        Environment.SetEnvironmentVariable(ModeVariable, null);
        SetPaths(null);
        Environment.SetEnvironmentVariable(LogVariable, null);
        foreach (int id in ProcessIds)
        {
            using var left = Running(id);
            left?.Kill();
        }

        File.Delete(_log);
        File.Delete(Ids);
    }

    private static void SetPaths(string? path) =>
        AvifEncLocator.ExplicitPath = HeifDecLocator.ExplicitPath = DcrawEmuLocator.ExplicitPath =
            CjpegliLocator.ExplicitPath = CjxlLocator.ExplicitPath = path;
}
