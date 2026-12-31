using Mige.DevelopFit;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.DevelopFit;

/// <summary>
/// The shapes of Vibrance, sharpening edge masking, grain, Texture, Dehaze and the crop angle against the user's
/// Camera Raw exports of a <c>DevelopFit export-kit</c> folder (<c>MIGE_DEVELOP_EXPORTS</c>).
/// </summary>
public sealed class SliderShapeExportTests(ITestOutputHelper output)
{
    [DevelopExportsFact]
    public void Every_export_is_closer_to_the_render_with_its_slider_than_without()
    {
        string folder = DevelopExports.RequireRoot();

        var results = SliderShape.Check(folder);
        foreach (var result in results) output.WriteLine(result.ToString());

        Assert.True(results.Count > 0, $"no export-kit case with its JPEG in {folder}");
        var failed = results.Where(r => !r.Passed).Select(r => r.ToString()).ToList();
        Assert.True(failed.Count == 0, $"{failed.Count} of {results.Count} exports:{Environment.NewLine}{string.Join(Environment.NewLine, failed)}");
    }
}
