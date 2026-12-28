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
