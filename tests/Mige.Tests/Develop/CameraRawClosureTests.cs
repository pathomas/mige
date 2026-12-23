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
/// The plan's catch-all for unrecognised names (<see cref="DevelopPlan.Unrecognised"/>) must report
/// nothing on the set: every name there is known, so a report would be a false positive.
/// </summary>
public class CameraRawClosureTests(ITestOutputHelper output)
{
    // Applied in M2: exposure, the straight crop and the look. The crop names count as applied because
    // with HasCrop=True the plan either crops or emits a crop note, and without it they do nothing (a
    // --set crop value without HasCrop is reported by the plan, but embedded XMP has no --set). The look
    // is resolved and rendered, and its own problems are separate notes. CameraProfile and its LookTable
    // are classified per file below (applied when they name the rendered profile).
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

        var classes = new SortedDictionary<string, int>(StringComparer.Ordinal); // "name<TAB>class" -> files
        var unclassified = new List<string>();
        var unrecognised = new List<string>(); // the plan's catch-all must stay quiet on the reference set
        string[] files = Directory.GetFiles(ReferenceSet.Root!, "*.dng");
        Assert.NotEmpty(files);

        foreach (string path in files)
        {
            var (settings, profileName) = EmbeddedXmp(path);
            var plan = DevelopRenderer.Plan(negative, settings, new(ApplyXmpDevelop: true, LookDirectories: []));
            foreach (string name in plan.Unrecognised) unrecognised.Add($"{Path.GetFileName(path)}: {name}={settings.GetString(name) ?? "(structured)"}");
            foreach (string note in plan.Notes.Where(n => n.StartsWith("process version", StringComparison.Ordinal)))
            {
                unrecognised.Add($"{Path.GetFileName(path)}: {note}");
            }
            foreach (string name in settings.Names.Concat(settings.Structured.Keys).Distinct())
            {
                if (!IsNonDefault(settings, name)) continue;
                string? cls = name is "CameraProfile" or "LookTable"
                        ? (CameraRawDefaults.IsOtherProfile(settings.GetString("CameraProfile"), profileName) ? "reported" : "applied")
                    : Applied.Contains(name) ? "applied"
                    : plan.Unapplied.Contains(name) ? "reported"
                    : CameraRawDefaults.NoEffect.Contains(name) ? "no effect"
                    : null;
                if (cls is null) unclassified.Add($"{Path.GetFileName(path)}: {name}");
                else classes[$"{name}\t{cls}"] = classes.GetValueOrDefault($"{name}\t{cls}") + 1;
            }
        }

        foreach (var (key, count) in classes) output.WriteLine($"{key}\t{count}");
        Assert.True(unrecognised.Count == 0, "the reference set has settings the plan reports as unrecognised:\n" + string.Join("\n", unrecognised.Distinct().Take(50)));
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

        if (s.Structured.TryGetValue(name, out var structured))
        {
            // A one-number list at its recorded default (ColorVariance -50) is default.
            return !(CameraRawDefaults.Defaults.TryGetValue(name, out double d) && structured.Items.All(i =>
                double.TryParse(i, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) && v == d));
        }

        string value = s.GetString(name)!.Trim();
        if (value.Length == 0 || value is "False" or "false") return false;
        return !double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)
            || v != CameraRawDefaults.Defaults.GetValueOrDefault(name, 0);
    }

    // The embedded settings and the IFD 0 ProfileName, read from the container without decoding the raster.
    private static (DevelopSettings Settings, string? ProfileName) EmbeddedXmp(string path)
    {
        using var file = File.OpenRead(path);
        using var stream = new DngStream(file, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
        var ifd0 = DngContainer.Parse(stream).TopLevelIfds[0];
        var xmp = ifd0.Find(DngTagCode.XMP);
        var settings = xmp is null ? DevelopSettings.Empty : DevelopSettings.Parse(CameraProfileReader.ReadTagBytes(stream, xmp).Span);
        return (settings, CameraProfileReader.ReadAsciiTag(stream, ifd0, DngTagCode.ProfileName));
    }

    [ReferenceSetFact]
    public void The_ifd0_profile_name_is_the_name_of_the_rendered_profile()
    {
        // Premise of the per-file CameraProfile class above (one small file: Prepare decodes the raster).
        string path = ReferenceSet.Path("IMG_1471-HDR.dng");
        using var file = File.OpenRead(path);
        using var stream = new DngStream(file, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
        var negative = DngRenderer.Prepare(stream, DngContainer.Parse(stream), DngImageDecoder.CreateCodecRegistry());
        string? name = EmbeddedXmp(path).ProfileName;
        output.WriteLine($"ProfileName '{name}', rendered '{negative.Profile?.Name}', crs:CameraProfile '{EmbeddedXmp(path).Settings.GetString("CameraProfile")}'");
        Assert.Equal(name ?? "", negative.Profile?.Name ?? "");
    }
}
