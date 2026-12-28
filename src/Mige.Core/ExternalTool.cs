using System.ComponentModel;
using System.Diagnostics;

namespace Mige.Core;

/// <summary>Runs the command-line tool of a codec and collects what it prints.</summary>
public static class ExternalTool
{
    /// <summary>
    /// Runs <paramref name="tool"/> to its end and returns its exit code and both outputs, which are read at
    /// the same time: a tool that fills the pipe nobody reads would wait forever.
    /// </summary>
    /// <param name="tool">The program and its arguments. How its outputs are handled is set here.</param>
    /// <param name="notStarted">Makes the codec's own exception from the message, when the program does not start.</param>
    public static (int ExitCode, string Output, string Error) Run(ProcessStartInfo tool, Func<string, Exception> notStarted)
    {
        tool.UseShellExecute = false;
        tool.RedirectStandardError = true;
        tool.RedirectStandardOutput = true;
        tool.CreateNoWindow = true;

        using var process = Start(tool, notStarted);

        // On a thread of its own: in a batch the thread pool may have none free for a while.
        Task<string> error = Task.Factory.StartNew(
            process.StandardError.ReadToEnd, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
        string output = process.StandardOutput.ReadToEnd();
        string errorText = error.GetAwaiter().GetResult();
        process.WaitForExit();

        return (process.ExitCode, output, errorText);
    }

    /// <summary>
    /// The full path of the file <paramref name="stream"/> reads, when a tool can be given that file itself, else
    /// null: the caller then writes the stream to a temporary file.
    /// </summary>
    /// <remarks>
    /// Null when the stream is not at the start of the file <paramref name="sourcePath"/> names, or can write to it.
    /// Null too for a path outside plain ASCII, because the tools take their arguments in the system's code page, and
    /// for one longer than Windows allows a program that does not ask for more.
    /// The tool opens the file by its name: outside Windows, where an open file can be replaced, it can read the new
    /// version of a file that is replaced while it is being converted.
    /// </remarks>
    public static string? SourceFile(Stream stream, string? sourcePath)
    {
        const int MaxPath = 259;
        if (string.IsNullOrEmpty(sourcePath)
            || stream is not FileStream { CanSeek: true, CanWrite: false, Position: 0 } file)
        {
            return null;
        }

        string path = Path.GetFullPath(sourcePath); // also never starts with "-", as an option does
        return path == file.Name && path.Length <= MaxPath && path.All(c => c is >= ' ' and <= '~') ? path : null;
    }

    private static Process Start(ProcessStartInfo tool, Func<string, Exception> notStarted)
    {
        try
        {
            return Process.Start(tool) ?? throw notStarted($"Failed to start '{tool.FileName}'.");
        }
        catch (Win32Exception ex) // not a program, or one for another system, or not allowed
        {
            throw notStarted($"Failed to start '{tool.FileName}': {ex.Message}");
        }
    }
}
