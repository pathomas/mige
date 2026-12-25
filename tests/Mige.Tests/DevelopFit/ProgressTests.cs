using System.Diagnostics;
using Mige.DevelopFit;

namespace Mige.Tests.DevelopFit;

public sealed class ProgressTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("mige-progress-").FullName;

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private static string Page(int version) => $"<!DOCTYPE html><html><body>{version}{new string('x', 200_000)}</body></html>\n";

    // A reader sees the old page or the new one, whole; the temporary file is moved over the old one.
    [Fact]
    public async Task Dashboard_is_replaced_atomically()
    {
        string path = Path.Combine(_root, "dashboard.html");
        Assert.True(Dashboard.Replace(path, Page(0), out _));
        using var stop = new CancellationTokenSource();
        int reads = 0, partial = 0;
        var reader = Task.Run(() =>
        {
            while (!stop.IsCancellationRequested)
            {
                try
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    string text = new StreamReader(stream).ReadToEnd();
                    Interlocked.Increment(ref reads);
                    if (!text.StartsWith("<!DOCTYPE html>", StringComparison.Ordinal) || !text.EndsWith("</html>\n", StringComparison.Ordinal))
                    {
                        partial++;
                    }
                }
                catch (IOException)
                {
                    // Opened while being replaced: try again.
                }
            }
        });

        // Until the reader has read a good number of times while the file was being replaced.
        var deadline = Stopwatch.StartNew();
        for (int version = 1; Volatile.Read(ref reads) < 50 && deadline.Elapsed < TimeSpan.FromSeconds(20); version++)
        {
            Dashboard.Replace(path, Page(version), out _);
        }

        stop.Cancel();
        await reader;

        Assert.True(reads >= 50, $"{reads} reads");
        Assert.Equal(0, partial);
        Assert.True(Dashboard.Replace(path, Page(201), out string? problem), problem);
        Assert.Equal(Page(201), File.ReadAllText(path));
        Assert.Equal([path], Directory.GetFiles(_root));
    }

    [Fact]
    public void Dashboard_that_cannot_be_replaced_leaves_no_temporary_file()
    {
        string path = Path.Combine(_root, "dashboard.html");
        Directory.CreateDirectory(path); // a folder in the way

        Assert.False(Dashboard.Replace(path, Page(1), out string? problem));

        Assert.NotNull(problem);
        Assert.Empty(Directory.GetFiles(_root));
    }

    [Fact]
    public void Dashboard_escapes_names_and_values()
    {
        using var error = new StringWriter();
        using (var progress = new Progress(_root, "fit <Tone>", "set --where \"A=<b>\"", error))
        {
            progress.Duplicate("x<y>", "a&b");
            progress.Scored("pass 1", "N=<1>", 1.5, 2, 0.1, cached: false);
            progress.Failed("bad \"<script>\"");
        }

        string html = File.ReadAllText(Path.Combine(_root, Progress.DashboardName));
        Assert.DoesNotContain("<script>", html);
        Assert.DoesNotContain("<Tone>", html);
        Assert.DoesNotContain("<1>", html);
        Assert.Contains("fit &lt;Tone&gt;", html);
        Assert.Contains("N=&lt;1&gt;", html);
        Assert.Contains("bad &quot;&lt;script&gt;&quot;", html);
        Assert.Contains("prefers-color-scheme: dark", html);
        Assert.Equal("", error.ToString());
    }

    [Fact]
    public void Dashboard_rewrite_is_fast_for_1000_candidates()
    {
        using var progress = new Progress(_root, "fit A", "set --fit A", TextWriter.Null);
        for (int i = 0; i < 40; i++)
        {
            progress.Case("prepared", i + 1, 40, new ResultRow(new ReferenceCase($"case{i}", "x.dng", "x.jpg", "none", null), "Compared"),
                $"[{i + 1}/40] case{i}: Compared");
        }

        for (int i = 0; i < 1000; i++) progress.Scored("pass 1", $"A={i}", 1 + Math.Sin(i) / 10, 1, 1, cached: false);

        // The best of a few, so that a busy machine does not fail it.
        long best = long.MaxValue;
        for (int i = 0; i < 5; i++)
        {
            var clock = Stopwatch.StartNew();
            progress.Phase($"pass {i}");
            best = Math.Min(best, clock.ElapsedMilliseconds);
        }

        Assert.InRange(best, 0, 49);
        Assert.Equal(1000, progress.Html().Split("<circle class=\"dot\"").Length - 1);
    }
}
