using System.Globalization;

namespace Mige.Cli;

internal static class JobsOption
{
    /// <summary>
    /// Files converted at once in wildcard batch mode without <c>--jobs</c>.
    /// Two, whatever the machine: one conversion already spreads its pixel
    /// work over every core, so a second brings most of the gain, and each
    /// more adds little speed but the memory of a whole conversion (four
    /// 61.6 MP files with develop sliders left a 48 GB machine under 6 GB;
    /// see docs/batch-performance-2026-12.md).
    /// </summary>
    internal const int Default = 2;

    /// <summary>
    /// Removes <c>--jobs &lt;n&gt;</c> from <paramref name="args"/>.
    /// <paramref name="jobs"/> is null when it is absent.
    /// </summary>
    internal static bool TryExtract(ref string[] args, out int? jobs, out string? error)
    {
        jobs = null;
        error = null;
        var rest = new List<string>(args.Length);
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] != "--jobs")
            {
                rest.Add(args[i]);
                continue;
            }

            if (i + 1 >= args.Length
                || !int.TryParse(args[++i], NumberStyles.None, CultureInfo.InvariantCulture, out int n)
                || n < 1)
            {
                error = $"--jobs requires a whole number from 1 to {int.MaxValue}, e.g. --jobs 4";
                return false;
            }
            jobs = n;
        }

        args = [.. rest];
        return true;
    }

    /// <summary>
    /// The usage error for a <c>--jobs</c> that would do nothing, else null.
    /// <paramref name="input"/> is the input path or the word <c>benchmark</c>.
    /// </summary>
    internal static string? ModeError(int? jobs, string input) =>
        jobs is null || Program.IsWildcard(input)
            ? null
            : "--jobs applies only to wildcard mode (a single file and benchmark convert one at a time)";
}
