using System.Text.RegularExpressions;
using System.Xml.Linq;
using Mige.Tests.Support;

namespace Mige.Tests;

/// <summary>THIRD-PARTY-NOTICES.md repeats refs and versions by hand: it must name the ones that ship.</summary>
public sealed class ThirdPartyNoticesTests
{
    private static readonly string Root = GoldenData.FindRepoRoot()!;
    private static readonly string[] Notices = File.ReadAllLines(Path.Combine(Root, "THIRD-PARTY-NOTICES.md"));

    [Fact]
    public void Names_every_pinned_ref()
    {
        string pins = File.ReadAllText(Path.Combine(Root, "build", "tool-versions.psd1"));
        string[] refs = [.. Regex.Matches(pins, @"\bRef\s*=\s*'([^']+)'").Select(m => m.Groups[1].Value)];

        Assert.Equal(Regex.Count(pins, @"\bUrl\s*="), refs.Length);
        Assert.NotEmpty(refs);
        Assert.All(refs, r => Assert.Contains(Notices, line => line.Contains($"`{r}`")));
    }

    // ILGPU comes with DngSharp.Dng.Sdk.Gpu and is not in Directory.Packages.props, so its version is not checked.
    [Theory]
    [InlineData("SkiaSharp")]
    [InlineData("DngSharp.Dng.Sdk")]
    [InlineData("DngSharp.Dng.Sdk.Gpu")]
    public void Names_the_shipped_package_version(string package)
    {
        string version = XDocument.Load(Path.Combine(Root, "Directory.Packages.props"))
            .Descendants("PackageVersion").Single(e => (string?)e.Attribute("Include") == package)
            .Attribute("Version")!.Value;

        Assert.Contains(Notices, line => line.StartsWith($"| {package} {version} |"));
    }

    // A new package that ships needs the user's word first, then a row in the notices. LibTiff.NET is for the tests only.
    [Fact]
    public void Only_these_packages_ship()
    {
        IEnumerable<string> projects = Directory.EnumerateFiles(Path.Combine(Root, "src"), "*.csproj", SearchOption.AllDirectories);
        string[] packages = [.. projects.Append(Path.Combine(Root, "Directory.Build.props"))
            .SelectMany(file => XDocument.Load(file).Descendants("PackageReference"))
            .Select(e => (string)e.Attribute("Include")!).Distinct().Order(StringComparer.Ordinal)];

        Assert.Equal(["DngSharp.Dng.Sdk", "DngSharp.Dng.Sdk.Gpu", "SkiaSharp",
            "SkiaSharp.NativeAssets.Linux", "SkiaSharp.NativeAssets.Win32", "SkiaSharp.NativeAssets.macOS"], packages);
    }
}
