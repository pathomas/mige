using System.Globalization;
using Mige.Codecs.Dng.Develop;

namespace Mige.DevelopFit;

/// <summary>
/// <c>DevelopFit shape</c>: the measures of <see cref="SliderShape"/> over an export-kit folder, at the default
/// coefficients or at each value of a sweep. It is how a coefficient is set against single-slider Camera Raw
/// exports, where the mean ΔE2000 of a plain run is ruled by how the two renders of the base differ.
/// </summary>
internal static class ShapeSweep
{
    /// <summary>The first argument that makes <see cref="Runner.Run"/> pass the rest on to <see cref="Run"/>.</summary>
    public const string Command = "shape";

    public const string Usage = """
        usage: DevelopFit shape <export-kit folder> [--only <text>] [--tune Name=value]...
                   [--sweep Name=value,value,...]
        """;

    /// <param name="args">The arguments after <c>shape</c>.</param>
    /// <returns>0 when done (a case that could not be measured is a line), 2 for a usage error.</returns>
    public static int Run(string[] args, TextWriter output, TextWriter error)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        try
        {
            string? folder = null, only = null, sweepName = null;
            var tuning = DevelopTuning.Defaults;
            double[] values = [];
            for (int i = 0; i < args.Length; i++)
            {
                string arg = args[i];
                string Value() => i + 1 < args.Length ? args[++i] : throw new UsageException($"{arg} requires a value");
                switch (arg)
                {
                    case "--only": only = Value(); break;
                    case "--tune":
                    {
                        var (name, text) = Assignment(arg, Value());
                        tuning = tuning.With(name, Number(arg, text));
                        break;
                    }
                    case "--sweep":
                    {
                        (sweepName, string list) = Assignment(arg, Value());
                        Known(sweepName);
                        values = [.. list.Split(',', StringSplitOptions.RemoveEmptyEntries).Select(text => Number(arg, text))];
                        if (values.Length == 0) throw new UsageException("--sweep requires at least one value");
                        break;
                    }
                    default:
                        if (arg.StartsWith('-')) throw new UsageException($"unknown option '{arg}'");
                        folder = folder is null ? arg : throw new UsageException("only one folder is expected");
                        break;
                }
            }

            if (folder is null) throw new UsageException("an export-kit folder is required");
            if (!Directory.Exists(folder)) throw new UsageException($"folder not found: {folder}");

            if (sweepName is null)
            {
                Write(output, SliderShape.Check(folder, tuning, only));
                return 0;
            }

            foreach (double value in values)
            {
                output.WriteLine(string.Create(CultureInfo.InvariantCulture, $"{sweepName} = {value}"));
                Write(output, SliderShape.Check(folder, tuning.With(sweepName, value), only));
            }

            return 0;
        }
        catch (UsageException ex)
        {
            error.WriteLine($"error: {ex.Message}");
            error.WriteLine(Usage);
            return 2;
        }
    }

    private static void Write(TextWriter output, IReadOnlyList<ShapeResult> results)
    {
        foreach (var result in results) output.WriteLine($"  {result}");
        if (results.Count == 0) output.WriteLine("  no export-kit case with its JPEG");
        output.Flush();
    }

    private static (string Name, string Value) Assignment(string option, string text)
    {
        int at = text.IndexOf('=');
        if (at <= 0) throw new UsageException($"{option} expects Name=value, not '{text}'");
        string name = text[..at];
        Known(name);
        return (name, text[(at + 1)..]);
    }

    private static void Known(string name)
    {
        if (!DevelopTuning.Known.Any(p => p.Name == name)) throw new UsageException($"unknown tuning parameter '{name}'");
    }

    private static double Number(string option, string text) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) && double.IsFinite(value)
            ? value
            : throw new UsageException($"{option}: '{text}' is not a number");
}
