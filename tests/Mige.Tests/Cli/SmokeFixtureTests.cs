using Mige.Tests.Support;

namespace Mige.Tests.Cli;

/// <summary>The input that build/Test-Release.ps1 converts with a released mige.</summary>
public class SmokeFixtureTests
{
    [Fact]
    public void SmokeFixture_IsTheSyntheticDng()
    {
        ushort[] samples = [.. Enumerable.Range(0, 16 * 16 * 3).Select(i => (ushort)(i * 85))];

        Assert.Equal(SyntheticDng.LinearRaw(16, 16, samples), File.ReadAllBytes(FixturePath()));
    }

    private static string FixturePath()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            string path = Path.Combine(dir.FullName, "build", "smoke", "linear-raw.dng");
            if (File.Exists(path)) return path;
        }

        Assert.Fail($"build/smoke/linear-raw.dng not found in {AppContext.BaseDirectory} or above it");
        return "";
    }
}
