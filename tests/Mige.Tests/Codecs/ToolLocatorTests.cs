using System.Runtime.InteropServices;
using Mige.Codecs.Avif;
using Mige.Codecs.Heif;
using Mige.Codecs.Jpegli;
using Mige.Codecs.JpegXl;
using Mige.Codecs.LibRaw;

namespace Mige.Tests.Codecs;

/// <summary>Which of two copies of a tool the five locators take.</summary>
public sealed class ToolLocatorTests : IDisposable
{
    // Siblings, so the walk upwards from the base folder never passes through the PATH folder.
    private readonly string _base = Directory.CreateTempSubdirectory("mige-test-locator-base-").FullName;
    private readonly string _onPath = Directory.CreateTempSubdirectory("mige-test-locator-path-").FullName;

    public void Dispose()
    {
        Directory.Delete(_base, recursive: true);
        Directory.Delete(_onPath, recursive: true);
    }

    [Theory]
    [InlineData("avif", "avifenc")]
    [InlineData("heif", "heif-dec")]
    [InlineData("jpegxl", "cjxl")]
    [InlineData("jpegli", "cjpegli")]
    [InlineData("libraw", "dcraw_emu")]
    public void Bundled_WinsOverPath(string codec, string tool)
    {
        string bundled = CreateTool(Path.Combine(_base, "tools", codec, Rid()), tool);
        CreateTool(_onPath, tool);

        Assert.Equal(bundled, Resolve(codec, _base, _onPath));
    }

    [Theory]
    [InlineData("avif", "avifenc")]
    [InlineData("heif", "heif-dec")]
    [InlineData("jpegxl", "cjxl")]
    [InlineData("jpegli", "cjpegli")]
    [InlineData("libraw", "dcraw_emu")]
    public void Path_UsedWithoutBundled(string codec, string tool)
    {
        string onPath = CreateTool(_onPath, tool);

        Assert.Equal(onPath, Resolve(codec, _base, _onPath));
    }

    [Theory]
    [InlineData("avif", "avifenc")]
    [InlineData("heif", "heif-dec")]
    [InlineData("jpegxl", "cjxl")]
    [InlineData("jpegli", "cjpegli")]
    [InlineData("libraw", "dcraw_emu")]
    public void Path_WinsOverFolderAbove(string codec, string tool)
    {
        CreateTool(Path.Combine(_base, "tools", codec, Rid()), tool);
        string onPath = CreateTool(_onPath, tool);

        Assert.Equal(onPath, Resolve(codec, Path.Combine(_base, "app"), _onPath));
    }

    private static string Resolve(string codec, string baseDirectory, string? pathVariable) => codec switch
    {
        "avif" => AvifEncLocator.Resolve(baseDirectory, pathVariable),
        "heif" => HeifDecLocator.Resolve(baseDirectory, pathVariable),
        "jpegxl" => CjxlLocator.Resolve(baseDirectory, pathVariable),
        "jpegli" => CjpegliLocator.Resolve(baseDirectory, pathVariable),
        "libraw" => DcrawEmuLocator.Resolve(baseDirectory, pathVariable),
        _ => throw new ArgumentOutOfRangeException(nameof(codec), codec, null),
    };

    private static string CreateTool(string folder, string tool)
    {
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, OperatingSystem.IsWindows() ? tool + ".exe" : tool);
        File.WriteAllBytes(path, []);
        return path;
    }

    // As the locators name the platform.
    private static string Rid()
    {
        string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        return $"{os}-{RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant()}";
    }
}
