using System.Globalization;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Render;
using DngSharp.Dng.Sdk.Tiff;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Tests.Support;
using Xunit.Abstractions;

namespace Mige.Tests.Develop;

/// <summary>
/// "Never silently ignored", checked against the user's reference set: every <c>crs:</c> name that
/// appears there with a non-default value must be applied, reported by the plan, or listed in
/// <see cref="CameraRawDefaults.NoEffect"/>. A new Camera Raw setting in the set fails this test.
/// </summary>
public class CameraRawClosureTests(ITestOutputHelper output)
{
    // Applied in M2: exposure, the straight crop and the look.
    private static readonly HashSet<string> Applied = new(StringComparer.Ordinal)
    {
        "Exposure2012", "HasCrop", "CropTop", "CropLeft", "CropBottom", "CropRight", "Look",
    };

    [ReferenceSetFact]
    public void Every_non_default_setting_in_the_reference_set_is_applied_reported_or_has_no_effect()
    {
        using var file0 = File.OpenRead(GoldenData.SamplePath("21_orientation_1"));
        using var stream0 = new DngStream(file0, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
        var negative = DngRenderer.Prepare(stream0, DngContainer.Parse(stream0), DngImageDecoder.CreateCodecRegistry());

        var classes = new SortedDictionary<string, (string Class, int Files)>(StringComparer.Ordinal);
        var unclassified = new List<string>();
        string[] files = Directory.GetFiles(ReferenceSet.Root!, "*.dng");
        Assert.NotEmpty(files);

        foreach (string path in files)
        {
            var settings = EmbeddedXmp(path);
            var plan = DevelopRenderer.Plan(negative, settings, new(ApplyXmpDevelop: true, LookDirectories: []));
            foreach (string name in settings.Names.Concat(settings.Structured.Keys).Distinct())
            {
                if (!IsNonDefault(settings, name)) continue;
                string? cls = Applied.Contains(name) ? "applied"
                    : plan.Unapplied.Contains(name) ? "reported"
                    : CameraRawDefaults.NoEffect.Contains(name) ? "no effect"
                    : null;
                if (cls is null) unclassified.Add($"{Path.GetFileName(path)}: {name}");
                else classes[name] = (cls, classes.GetValueOrDefault(name).Files + 1);
            }
        }

        foreach (var (name, (cls, count)) in classes) output.WriteLine($"{name}\t{cls}\t{count}");
        Assert.True(unclassified.Count == 0, "crs: settings neither applied, reported nor listed as no effect:\n" + string.Join("\n", unclassified.Take(50)));
    }

    // Non-default: the rules Plan uses for the names it checks; for any other name, a value that is
    // present and differs from its default (0 for unknown numbers, False for booleans), or a structure
    // with content.
    private static bool IsNonDefault(DevelopSettings s, string name)
    {
        if (CameraRawDefaults.KnownSliders.Contains(name) || CameraRawDefaults.OtherChecks.Contains(name))
        {
            return CameraRawDefaults.IsActive(s, name);
        }

        if (s.Structured.ContainsKey(name)) return true;
        string value = s.GetString(name)!.Trim();
        if (value.Length == 0 || value is "False" or "false") return false;
        return !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
            || v != CameraRawDefaults.Defaults.GetValueOrDefault(name, 0);
    }

    private static DevelopSettings EmbeddedXmp(string path)
    {
        using var file = File.OpenRead(path);
        using var stream = new DngStream(file, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
        var xmp = DngContainer.Parse(stream).TopLevelIfds[0].Find(DngTagCode.XMP);
        return xmp is null ? DevelopSettings.Empty : DevelopSettings.Parse(CameraProfileReader.ReadTagBytes(stream, xmp).Span);
    }
}
