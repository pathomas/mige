using Mige.Cli;

namespace Mige.Tests.Cli;

public class JobsOptionTests
{
    [Theory]
    [InlineData(new[] { "*.dng", "--format", "jpg" }, null, new[] { "*.dng", "--format", "jpg" })]
    [InlineData(new[] { "*.dng", "--jobs", "4", "--format", "jpg" }, 4, new[] { "*.dng", "--format", "jpg" })]
    [InlineData(new[] { "--jobs", "1", "*.dng" }, 1, new[] { "*.dng" })]
    [InlineData(new[] { "*.dng", "--jobs", "4", "--jobs", "3" }, 3, new[] { "*.dng" })]
    public void Extracts_count_and_removes_it(string[] args, int? expected, string[] rest)
    {
        Assert.True(JobsOption.TryExtract(ref args, out int? jobs, out string? error));
        Assert.Null(error);
        Assert.Equal(expected, jobs);
        Assert.Equal(rest, args);
    }

    [Theory]
    [InlineData("--jobs")]
    [InlineData("--jobs", "0")]
    [InlineData("--jobs", "-1")]
    [InlineData("--jobs", "two")]
    [InlineData("--jobs", "1.5")]
    [InlineData("--jobs", "")]
    [InlineData("--jobs", "99999999999")]
    public void Rejects_bad_usage(params string[] args)
    {
        Assert.False(JobsOption.TryExtract(ref args, out _, out string? error));
        Assert.Contains("--jobs requires a whole number from 1", error);
    }

    [Fact]
    public void Two_files_at_once_by_default() => Assert.Equal(2, JobsOption.Default);

    [Theory]
    [InlineData("a.dng", "b.jpg")]
    [InlineData("benchmark", "a.dng")]
    [InlineData("Benchmark", "*.dng")]
    public void Is_an_error_outside_wildcard_mode(params string[] rest)
    {
        Assert.Contains("--jobs applies only to wildcard mode", JobsOption.ModeError(2, rest[0]));
        Assert.Null(JobsOption.ModeError(null, rest[0]));
    }

    [Theory]
    [InlineData("*.dng")]
    [InlineData("IMG_000?.dng")]
    public void Is_accepted_in_wildcard_mode(string input) => Assert.Null(JobsOption.ModeError(2, input));
}
