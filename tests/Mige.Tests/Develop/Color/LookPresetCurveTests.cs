using System.Text;
using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Develop.Color;
using Mige.Tests.Support;

namespace Mige.Tests.Develop.Color;

/// <summary>A look's point curve from an installed look preset. All presets here are invented.</summary>
public sealed class LookPresetCurveTests : IDisposable
{
    private const string Uuid = "0123456789ABCDEF0123456789ABCDEF";
    private const string Table = "FEDCBA9876543210FEDCBA9876543210";
    private static readonly string[] Points = ["0, 0", "64, 40", "192, 210", "255, 255"];
    private static readonly (double, double)[] Expected = [(0, 0), (64 / 255.0, 40 / 255.0), (192 / 255.0, 210 / 255.0), (1, 1)];

    private readonly string _dir = Directory.CreateTempSubdirectory("mige-lookpreset-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static string Curve(string[] points) =>
        $"<crs:ToneCurvePV2012><rdf:Seq>{string.Concat(points.Select(p => $"<rdf:li>{p}</rdf:li>"))}</rdf:Seq></crs:ToneCurvePV2012>";

    // A flat look preset, as Camera Raw installs its profiles.
    private string Preset(string file, string attributes, string[]? points, string? folder = null)
    {
        string dir = folder is null ? _dir : Path.Combine(_dir, folder);
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, file);
        File.WriteAllText(path, $"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {attributes}>
            {(points is null ? "" : Curve(points))}
            </rdf:Description></rdf:RDF></x:xmpmeta>
            """);
        return path;
    }

    // A packet whose look names a UUID and a table but holds no curve.
    private static DevelopSettings LookPacket(string uuid, string table) => DevelopSettings.Parse(Encoding.UTF8.GetBytes($"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:ProcessVersion="15.4">
         <crs:Look><rdf:Description crs:Name="Invented" crs:Amount="1" crs:UUID="{uuid}">
          <crs:Parameters><rdf:Description crs:LookTable="{table}"/></crs:Parameters>
         </rdf:Description></crs:Look>
        </rdf:Description></rdf:RDF></x:xmpmeta>
        """));

    [Fact] public void Finds_the_curve_by_uuid_in_a_subfolder()
    {
        Preset("Invented.xmp", $"""crs:PresetType="Look" crs:UUID="{Uuid}" crs:LookTable="{Table}" """, Points, "Profiles/Raw");
        Assert.Equal(Expected, LookPresetCurve.Find(Uuid.ToLowerInvariant(), null, [_dir]));
    }

    [Fact] public void Falls_back_to_the_table_digest()
    {
        Preset("Invented.xmp", $"""crs:PresetType="Look" crs:UUID="{Uuid}" crs:LookTable="{Table}" """, Points);
        Assert.Equal(Expected, LookPresetCurve.Find("00000000000000000000000000000000", Table, [_dir]));
    }

    [Fact] public void Only_look_presets_count()
    {
        Preset("Other.xmp", $"""crs:PresetType="Normal" crs:UUID="{Uuid}" """, Points);
        Preset("Broken.xmp", "", null);
        File.WriteAllText(Path.Combine(_dir, "Junk.xmp"), "PresetType <not xml");
        Assert.Null(LookPresetCurve.Find(Uuid, Table, [_dir]));
    }

    [Fact] public void An_identity_or_invalid_curve_is_none()
    {
        Preset("A.xmp", """crs:PresetType="Look" crs:UUID="AA" """, ["0, 0", "255, 255"]);
        Preset("B.xmp", """crs:PresetType="Look" crs:UUID="BB" """, ["0, 0", "128, 100", "100, 200", "255, 255"]);
        Preset("C.xmp", """crs:PresetType="Look" crs:UUID="CC" """, null);
        Assert.Null(LookPresetCurve.Find("AA", null, [_dir]));
        Assert.Null(LookPresetCurve.Find("BB", null, [_dir]));
        Assert.Null(LookPresetCurve.Find("CC", null, [_dir]));
    }

    [Fact] public void A_point_that_is_not_a_finite_number_makes_the_curve_none()
    {
        Preset("N.xmp", """crs:PresetType="Look" crs:UUID="DD" """, ["0, 0", "NaN, 100", "255, 255"]);
        Preset("M.xmp", """crs:PresetType="Look" crs:UUID="EE" """, ["0, 0", "128, NaN", "255, 255"]);
        Assert.Null(LookPresetCurve.Find("DD", null, [_dir]));
        Assert.Null(LookPresetCurve.Find("EE", null, [_dir]));
    }

    [Fact] public void A_missing_directory_finds_nothing() =>
        Assert.Null(LookPresetCurve.Find(Uuid, Table, [Path.Combine(_dir, "missing")]));

    [Fact] public void The_scan_is_cached_per_directory_set()
    {
        Assert.Null(LookPresetCurve.Find(Uuid, null, [_dir]));
        Preset("Late.xmp", $"""crs:PresetType="Look" crs:UUID="{Uuid}" """, Points);
        Assert.Null(LookPresetCurve.Find(Uuid, null, [_dir])); // scanned once, before the preset was there
        Assert.Equal(Expected, LookPresetCurve.Find(Uuid, null, [_dir, Path.Combine(_dir, "other")]));
    }

    private static readonly Lazy<PreparedNegative> Negative = new(() =>
    {
        using var file = File.OpenRead(GoldenData.SamplePath("21_orientation_1"));
        using var stream = new DngStream(file, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
        return DngRenderer.Prepare(stream, DngContainer.Parse(stream), DngImageDecoder.CreateCodecRegistry());
    });

    [GoldenFact] public void The_plan_gives_a_curveless_look_the_presets_curve()
    {
        Preset("Invented.xmp", $"""crs:PresetType="Look" crs:UUID="{Uuid}" crs:LookTable="{Table}" """, Points);
        var plan = DevelopRenderer.Plan(Negative.Value, LookPacket(Uuid, Table), new(ApplyXmpDevelop: true, LookDirectories: [_dir]));

        Assert.Equal(Expected, plan.Settings.Look!.ToneCurve);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("tone curve", StringComparison.Ordinal));
    }

    [GoldenFact] public void A_curveless_look_of_the_files_own_without_a_preset_is_left_alone()
    {
        var plan = DevelopRenderer.Plan(Negative.Value, LookPacket(Uuid, Table), new(ApplyXmpDevelop: true, LookDirectories: [_dir]));

        Assert.Null(plan.Settings.Look!.ToneCurve);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("tone curve", StringComparison.Ordinal));
    }

    [GoldenFact] public void The_defaults_look_without_a_preset_is_a_note()
    {
        var settings = XmpSidecar.ReadSettings(null, ReadOnlyMemory<byte>.Empty, floatingPoint: true, _ => { });
        var plan = DevelopRenderer.Plan(Negative.Value, settings, new(ApplyXmpDevelop: true, LookDirectories: [_dir]));

        Assert.Null(plan.Settings.Look!.ToneCurve);
        Assert.Contains("look 'Adobe Color': tone curve not found; install Camera Raw profiles or pass --look-dir", plan.Notes);
    }

    // Makes reading any preset under this test's folder fail with an error the scan does not expect, for the
    // duration of the scope.
    private IDisposable FailingReads()
    {
        var original = LookPresetCurve.ReadAllBytes;
        LookPresetCurve.ReadAllBytes = file =>
            file.StartsWith(_dir, StringComparison.OrdinalIgnoreCase) ? throw new InvalidOperationException("scan failed") : original(file);
        return new Restore(() => LookPresetCurve.ReadAllBytes = original);
    }

    private sealed class Restore(Action action) : IDisposable
    {
        public void Dispose() => action();
    }

    [Fact] public void A_failed_scan_is_not_cached()
    {
        Preset("Invented.xmp", $"""crs:PresetType="Look" crs:UUID="{Uuid}" """, Points);
        using (FailingReads())
        {
            Assert.Throws<InvalidOperationException>(() => LookPresetCurve.Find(Uuid, null, [_dir]));
        }

        // Scanned again, now that it can be read.
        Assert.Equal(Expected, LookPresetCurve.Find(Uuid, null, [_dir]));
    }

    // Concurrent first callers for one directory set share one scan: the first read waits (up to a second) for a
    // second scan to start, which with a scan per caller it would, and the preset is read once.
    [Fact] public async Task Concurrent_first_callers_scan_once()
    {
        Preset("Invented.xmp", $"""crs:PresetType="Look" crs:UUID="{Uuid}" """, Points);
        string[] dirs = [_dir, Path.Combine(_dir, "concurrent")]; // a set of its own, scanned only here
        int reads = 0;
        using var second = new ManualResetEventSlim();
        var original = LookPresetCurve.ReadAllBytes;
        LookPresetCurve.ReadAllBytes = file =>
        {
            if (!file.StartsWith(_dir, StringComparison.OrdinalIgnoreCase)) return original(file);
            if (Interlocked.Increment(ref reads) > 1) second.Set();
            else second.Wait(TimeSpan.FromSeconds(1));
            return original(file);
        };
        try
        {
            using var start = new Barrier(4);
            var callers = Enumerable.Range(0, 4).Select(_ => Task.Factory.StartNew(() =>
            {
                start.SignalAndWait();
                return LookPresetCurve.Find(Uuid, null, dirs);
            }, TaskCreationOptions.LongRunning)).ToArray();
            var results = await Task.WhenAll(callers);

            Assert.All(results, r => Assert.Equal(Expected, r));
            Assert.Equal(1, reads);
        }
        finally
        {
            LookPresetCurve.ReadAllBytes = original;
        }
    }

    [GoldenFact] public void A_failing_preset_scan_is_a_note_and_not_a_failure()
    {
        Preset("Invented.xmp", $"""crs:PresetType="Look" crs:UUID="{Uuid}" crs:LookTable="{Table}" """, Points);
        string[] dirs = [_dir, Path.Combine(_dir, "note")]; // a set of its own, scanned only here
        DevelopPlan plan;
        using (FailingReads())
        {
            plan = DevelopRenderer.Plan(Negative.Value, LookPacket(Uuid, Table), new(ApplyXmpDevelop: true, LookDirectories: dirs));
        }

        Assert.Null(plan.Settings.Look!.ToneCurve);
        Assert.Contains("look 'Invented': installed look presets could not be read: scan failed", plan.Notes);
        Assert.DoesNotContain(plan.Notes, n => n.Contains("tone curve not found", StringComparison.Ordinal));
    }
}
