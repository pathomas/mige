using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;

namespace Mige.Core;

/// <summary>Runs the command-line tool of a codec and collects what it prints.</summary>
public static class ExternalTool
{
    private const string TimeoutVariable = "MIGE_TOOL_TIMEOUT";
    private const int DefaultLimitSeconds = 600;
    private const int MaxLimitSeconds = int.MaxValue / 1000; // a wait takes its milliseconds as an int

    // How long to wait for a tool that was killed to end, and then for its pipes to close.
    private static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan PipeWait = TimeSpan.FromSeconds(1);

    /// <summary>
    /// Runs <paramref name="tool"/> to its end and returns its exit code and both outputs, which are read at
    /// the same time: a tool that fills the pipe nobody reads would wait forever.
    /// A run has a time limit, 10 minutes unless the environment variable <c>MIGE_TOOL_TIMEOUT</c> gives another in
    /// seconds (0 for none). A tool still running at the limit, or when reading from it fails, is killed with the
    /// processes it started. Of a tool that has itself already ended, those it left behind are found on Windows only.
    /// </summary>
    /// <param name="tool">The program and its arguments. How its outputs are handled is set here.</param>
    /// <param name="notStarted">Makes the codec's own exception from the message, when the program does not start.</param>
    /// <exception cref="MigeConversionException">
    /// The tool did not finish in time (with a <see cref="TimeoutException"/> inside), or <c>MIGE_TOOL_TIMEOUT</c>
    /// is not a limit.
    /// </exception>
    public static (int ExitCode, string Output, string Error) Run(ProcessStartInfo tool, Func<string, Exception> notStarted) =>
        Run(tool, notStarted, Read);

    /// <param name="read">Starts the reading of one pipe; a test gives one that cannot.</param>
    internal static (int ExitCode, string Output, string Error) Run(
        ProcessStartInfo tool, Func<string, Exception> notStarted, Func<StreamReader, Task<string>> read)
    {
        tool.UseShellExecute = false;
        tool.RedirectStandardError = true;
        tool.RedirectStandardOutput = true;
        tool.CreateNoWindow = true;

        int limit = LimitSeconds();
        using var process = Start(tool, notStarted);
        var time = Stopwatch.StartNew();

        Task<string>? output = null, error = null;
        try
        {
            // In here: the system can refuse the thread a read needs, and the tool is already running.
            output = read(process.StandardOutput);
            error = read(process.StandardError);

            // One at a time, so that a read that fails is seen while the tool still holds the other pipe.
            List<Task<string>> reading = [output, error];
            while (reading.Count > 0)
            {
                int done = Task.WaitAny([.. reading], Remaining());
                if (done < 0) throw TimedOut();
                reading[done].GetAwaiter().GetResult(); // throws what the read threw
                reading.RemoveAt(done);
            }

            if (!process.WaitForExit(Remaining())) throw TimedOut();
        }
        catch (Exception ex)
        {
            Stop(process, output, error);
            // No memory for a read's thread is told as any other lack of memory is.
            if (ex is TaskSchedulerException { InnerException: OutOfMemoryException memory }) ExceptionDispatchInfo.Throw(memory);
            throw;
        }

        return (process.ExitCode, output.Result, error.Result);

        // In milliseconds, as the waits take it.
        int Remaining() => limit == 0 ? Timeout.Infinite : (int)Math.Max(0, limit * 1000L - time.ElapsedMilliseconds);

        MigeConversionException TimedOut()
        {
            string message = $"{Path.GetFileName(tool.FileName)} did not finish within {limit} s and was stopped. " +
                $"{TimeoutVariable} (in seconds, 0 for no limit) changes the limit.";
            return new MigeConversionException(message, new TimeoutException(message));
        }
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

    /// <summary>The time limit of a run, 0 for none. Read every time.</summary>
    private static int LimitSeconds()
    {
        string? value = Environment.GetEnvironmentVariable(TimeoutVariable);
        if (string.IsNullOrWhiteSpace(value)) return DefaultLimitSeconds;
        if (int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out int seconds)
            && seconds is >= 0 and <= MaxLimitSeconds)
        {
            return seconds;
        }

        throw new MigeConversionException(
            $"{TimeoutVariable} is '{value}', but it must be a whole number of seconds from 0 (no limit) to {MaxLimitSeconds}.");
    }

    // On a thread of its own: in a batch the thread pool may have none free for a while.
    private static Task<string> Read(StreamReader pipe) => Task.Factory.StartNew(
        pipe.ReadToEnd, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);

    /// <summary>
    /// Kills the tool and the processes it started (see <see cref="Run(ProcessStartInfo, Func{string, Exception})"/>),
    /// and waits a while for it to end, so that its files can be deleted.
    /// Never waits without bound, and never throws: an error is already on its way.
    /// </summary>
    private static void Stop(Process process, params Task<string>?[] reading)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // Ended already, or not allowed.
        }

        try
        {
            process.WaitForExit(ExitWait);
            Task.WaitAll([.. reading.OfType<Task<string>>()], PipeWait); // a child that was not reached can hold them open for longer
        }
        catch (Exception)
        {
            // A read that failed.
        }

        // A read still under way can fail later, when nobody waits for it.
        foreach (Task<string>? read in reading)
        {
            read?.ContinueWith(failed => _ = failed.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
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
