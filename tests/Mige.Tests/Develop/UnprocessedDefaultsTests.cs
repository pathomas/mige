using System.Text;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Tests.Support;

namespace Mige.Tests.Develop;

/// <summary>Camera Raw's defaults for a file whose settings have no <c>crs:ProcessVersion</c> (M11 Part D): floating-point DNGs only.</summary>
public sealed class UnprocessedDefaultsTests : IDisposable
{
    private const string HdrNote = "no Camera Raw settings: Camera Raw defaults applied (Adobe Color, Sharpness 40, Colour NR 25, HDR editing)";
    private const string CropOnly = """
        crs:CropTop="0.1" crs:CropLeft="0.2" crs:CropBottom="0.9" crs:CropRight="0.8" crs:CropAngle="0"
        crs:HasCrop="True" crs:AlreadyApplied="False" crs:RawFileName="photo.dng"
        """;

    private readonly string _dir = Directory.CreateTempSubdirectory("mige-unprocessed-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static byte[] Packet(string crsAttributes, string children = "") => Encoding.UTF8.GetBytes($"""
        <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
        <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {crsAttributes}>{children}</rdf:Description>
        </rdf:RDF></x:xmpmeta>
        """);

    private static void AssertAdobeColorLook(DevelopSettings s)
    {
        var look = CreativeLook.FromXmp(s.Packet.Span, []);
        Assert.NotNull(look);
        Assert.Equal("Adobe Color", look.Name);
        Assert.Equal("E1095149FDB39D7A057BAB208837E2E1", look.MissingTableDigest);
    }

    private static void AssertDefaults(DevelopSettings s)
    {
        Assert.True(s.HasCameraRawContent);
        Assert.Equal("15.4", s.GetString("ProcessVersion"));
        Assert.Equal("As Shot", s.GetString("WhiteBalance"));
        Assert.Null(s.GetString("CameraProfile")); // the file's own profile renders
        Assert.Equal(40, s.GetDouble("Sharpness", 0));
        Assert.Equal(1, s.GetDouble("SharpenRadius", 0));
        Assert.Equal(25, s.GetDouble("SharpenDetail", 0));
        Assert.Equal(0, s.GetDouble("SharpenEdgeMasking", -1));
        Assert.Equal(25, s.GetDouble("ColorNoiseReduction", 0));
        Assert.Equal(50, s.GetDouble("ColorNoiseReductionDetail", 0));
        Assert.Equal(50, s.GetDouble("ColorNoiseReductionSmoothness", 0));
        Assert.Equal("Linear", s.GetString("ToneCurveName2012"));
        Assert.Equal(0, s.GetDouble("Exposure2012", -1));
        Assert.True(s.Structured.ContainsKey("Look"));
        AssertAdobeColorLook(s);
        // Every other slider does nothing.
        Assert.DoesNotContain(CameraRawDefaults.KnownSliders,
            n => n is not ("Sharpness" or "ColorNoiseReduction" or "HDREditMode") && CameraRawDefaults.IsActive(s, n));
    }

    // The settings are those of the packet and nothing else.
    private static void AssertAsRead(DevelopSettings s, byte[] packet)
    {
        var read = DevelopSettings.Parse(packet);
        Assert.Equal(packet, s.Packet.ToArray());
        Assert.Equal(read.Names.Order(StringComparer.Ordinal), s.Names.Order(StringComparer.Ordinal));
        Assert.Equal(read.Structured.Keys.Order(StringComparer.Ordinal), s.Structured.Keys.Order(StringComparer.Ordinal));
    }

    // A golden sample copied into the test's folder, so a sidecar never lands next to the original.
    private string Copy(string sample, string name)
    {
        string path = Path.Combine(_dir, name + ".dng");
        File.Copy(GoldenData.SamplePath(sample), path);
        return path;
    }

    private static byte[] Decode(string path, DngDecodeOptions options, List<string>? notes = null)
    {
        var decoder = new DngImageDecoder(acceleratedBackend: null, notes is null ? null : notes.Add, options);
        using var stream = File.OpenRead(path);
        return decoder.Decode(stream, new Mige.Core.DecodeContext(path)).Pixels;
    }

    [GoldenTheory]
    [InlineData("21_orientation_1")] // no XMP at all
    [InlineData("05_PGTM2_unsigned8")] // XMP without crs:
    public void An_integer_file_without_settings_gets_no_defaults(string sample)
    {
        var readNotes = new List<string>();
        var s = XmpSidecar.ReadSettings(GoldenData.SamplePath(sample), ReadOnlyMemory<byte>.Empty, readNotes.Add);
        Assert.Empty(s.Names);
        Assert.Empty(s.Structured);
        Assert.Empty(readNotes);

        string path = Copy(sample, "photo");
        var notes = new List<string>();
        Assert.Equal(Decode(path, DngDecodeOptions.Default), Decode(path, new(ApplyXmpDevelop: true, LookDirectories: []), notes));
        Assert.Empty(notes);
    }

    [GoldenFact] public void An_integer_file_with_a_sidecar_without_a_process_version_gets_only_the_sidecar()
    {
        byte[] sidecar = Packet("""crs:Exposure2012="+0.50" """);
        string path = Copy("21_orientation_1", "photo");
        File.WriteAllBytes(Path.ChangeExtension(path, ".xmp"), sidecar);

        var readNotes = new List<string>();
        AssertAsRead(XmpSidecar.ReadSettings(path, ReadOnlyMemory<byte>.Empty, readNotes.Add), sidecar);
        Assert.Empty(readNotes);

        var notes = new List<string>();
        Assert.Equal(Decode(path, new(Exposure: 0.5)), Decode(path, new(ApplyXmpDevelop: true, LookDirectories: []), notes));
        Assert.Empty(notes);
    }

    [GoldenFact] public void An_integer_file_with_only_overrides_gets_only_the_overrides()
    {
        string path = Copy("21_orientation_1", "photo");
        var notes = new List<string>();
        var overrides = new Dictionary<string, string> { ["Exposure2012"] = "0.5" };

        Assert.Equal(Decode(path, new(Exposure: 0.5)), Decode(path, new(Overrides: overrides, LookDirectories: []), notes));
        Assert.Empty(notes);
    }

    [Fact] public void A_float_file_without_a_process_version_gets_the_defaults()
    {
        var notes = new List<string>();
        var s = XmpSidecar.ReadSettings(Path.Combine(_dir, "photo.dng"), Packet(CropOnly), floatingPoint: true, notes.Add);

        AssertDefaults(s);
        Assert.Equal(0.1, s.GetDouble("CropTop", 0));
        Assert.Equal(0.2, s.GetDouble("CropLeft", 0));
        Assert.Equal(0.9, s.GetDouble("CropBottom", 0));
        Assert.Equal(0.8, s.GetDouble("CropRight", 0));
        Assert.True(s.GetBool("HasCrop"));
        Assert.Equal("photo.dng", s.GetString("RawFileName"));
        Assert.Equal(1, s.GetDouble("HDREditMode", 0));
        Assert.Equal([HdrNote], notes);
    }

    [Fact] public void The_defaults_include_hdr_editing()
    {
        var s = DevelopSettings.Parse(Packet(CropOnly)).Under(CameraRawDefaults.Unprocessed);

        AssertDefaults(s);
        Assert.Equal(1, s.GetDouble("HDREditMode", 0));
        Assert.Equal(4, s.GetDouble("HDRMaxValue", 0));
        Assert.Equal(0.1, s.GetDouble("CropTop", 0));
        Assert.Equal(HdrNote, CameraRawDefaults.UnprocessedNote);
    }

    [GoldenFact] public void A_float_file_is_recognised_from_its_path()
    {
        // A floating-point sample; only read (its embedded XMP is replaced by the crop-only packet here).
        var notes = new List<string>();
        var s = XmpSidecar.ReadSettings(GoldenData.SamplePath("02_jxl_linear_raw_float"), Packet(CropOnly), notes.Add);

        AssertDefaults(s);
        Assert.Equal(1, s.GetDouble("HDREditMode", 0));
        Assert.Equal(4, s.GetDouble("HDRMaxValue", 0));
        Assert.Equal(0.1, s.GetDouble("CropTop", 0));
        Assert.Equal([HdrNote], notes);
    }

    [Fact] public void The_defaults_packet_is_recognised_by_its_bytes()
    {
        Assert.True(CameraRawDefaults.IsUnprocessedPacket(CameraRawDefaults.Unprocessed.Packet));
        Assert.True(CameraRawDefaults.IsUnprocessedPacket(CameraRawDefaults.Unprocessed.Packet.ToArray()));
        Assert.False(CameraRawDefaults.IsUnprocessedPacket(Packet(CropOnly)));
        Assert.False(CameraRawDefaults.IsUnprocessedPacket(ReadOnlyMemory<byte>.Empty));
    }

    [Fact] public void The_defaults_are_built_once()
    {
        Assert.Same(CameraRawDefaults.Unprocessed, CameraRawDefaults.Unprocessed);
    }

    [Fact] public void A_float_file_with_no_xmp_at_all_gets_the_defaults()
    {
        var notes = new List<string>();
        var s = XmpSidecar.ReadSettings(Path.Combine(_dir, "photo.dng"), ReadOnlyMemory<byte>.Empty, floatingPoint: true, notes.Add);

        AssertDefaults(s);
        Assert.Equal([HdrNote], notes);
    }

    // Only the path overload, which reads the flag from the file, has nothing to read it from here.
    [Fact] public void A_null_source_with_the_flag_unknown_gets_no_defaults()
    {
        var notes = new List<string>();
        var s = XmpSidecar.ReadSettings(null, Packet(CropOnly), notes.Add);

        AssertAsRead(s, Packet(CropOnly));
        Assert.Empty(notes);
    }

    [Fact] public void An_unreadable_source_gets_no_defaults()
    {
        string junk = Path.Combine(_dir, "junk.dng");
        File.WriteAllBytes(junk, [1, 2, 3]);
        foreach (string path in new[] { junk, Path.Combine(_dir, "missing.dng") })
        {
            var notes = new List<string>();
            var s = XmpSidecar.ReadSettings(path, ReadOnlyMemory<byte>.Empty, notes.Add);

            Assert.Empty(s.Names);
            Assert.Empty(s.Structured);
            Assert.Empty(notes);
        }
    }

    [Fact] public void The_given_flag_decides_without_a_source()
    {
        var notes = new List<string>();
        var hdr = XmpSidecar.ReadSettings(null, ReadOnlyMemory<byte>.Empty, floatingPoint: true, notes.Add);
        var sdr = XmpSidecar.ReadSettings(null, ReadOnlyMemory<byte>.Empty, floatingPoint: false, notes.Add);

        AssertDefaults(hdr);
        Assert.Equal(1, hdr.GetDouble("HDREditMode", 0));
        Assert.Empty(sdr.Names);
        Assert.Empty(sdr.Structured);
        Assert.Equal([HdrNote], notes);
    }

    // The given flag wins over the file: the decoder passes what it parsed and the file is not opened again.
    [GoldenFact] public void The_given_flag_is_used_instead_of_the_file()
    {
        var s = XmpSidecar.ReadSettings(GoldenData.SamplePath("02_jxl_linear_raw_float"), Packet(CropOnly), floatingPoint: false, _ => { });
        AssertAsRead(s, Packet(CropOnly));
    }

    [GoldenFact] public void Prepare_reports_the_floating_point_flag()
    {
        foreach (var (sample, expected) in new[] { ("02_jxl_linear_raw_float", true), ("01_jxl_linear_raw_integer", false) })
        {
            using var file = File.OpenRead(GoldenData.SamplePath(sample));
            DngDevelop.Prepare(file, out bool floatingPoint);
            Assert.Equal(expected, floatingPoint);
        }
    }

    // A stream decode has no path to reopen; the decoder's own parse still gives HDR editing.
    [GoldenFact] public void A_float_dng_decoded_from_a_stream_gets_hdr_editing()
    {
        var notes = new List<string>();
        var decoder = new DngImageDecoder(acceleratedBackend: null, notes.Add,
            new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []));
        // A floating-point sample with no Camera Raw settings, copied into memory so that only the stream reaches the
        // decoder.
        using var stream = new MemoryStream(File.ReadAllBytes(GoldenData.SamplePath("14_hdr_sdr_profiles")));
        decoder.Decode(stream, new Mige.Core.DecodeContext());

        Assert.Contains("Dng decoder: " + HdrNote, notes);
    }

    // The defaults themselves report nothing as not applied or unrecognised. No look directories, so
    // the result does not depend on the presets installed here: only the defaults' note and the Adobe Color look's
    // missing table and curve may be noted.
    [GoldenTheory]
    [InlineData("02_jxl_linear_raw_float")]
    [InlineData("14_hdr_sdr_profiles")]
    public void The_defaults_leave_nothing_unapplied(string sample)
    {
        using var file = File.OpenRead(GoldenData.SamplePath(sample));
        var negative = DngDevelop.Prepare(file);
        var notes = new List<string>();
        var settings = XmpSidecar.ReadSettings(null, ReadOnlyMemory<byte>.Empty, floatingPoint: true, notes.Add);
        DngDevelop.Render(negative, settings, new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []), backend: null, notes.Add);

        string[] allowed =
        [
            HdrNote,
            "look 'Adobe Color': tone curve not found; install Camera Raw profiles or pass --look-dir",
            "look 'Adobe Color': table not found (digest E1095149FDB39D7A057BAB208837E2E1); install Camera Raw profiles or pass --look-dir",
        ];
        Assert.DoesNotContain(notes, n => n.StartsWith("Camera Raw settings not applied", StringComparison.Ordinal));
        Assert.DoesNotContain(notes, n => n.StartsWith("unrecognised Camera Raw settings", StringComparison.Ordinal));
        // On a small sample the default colour noise radius rounds to 0, which is a note of its own (not a setting
        // left out).
        Assert.All(notes.Where(n => !n.StartsWith("colour noise reduction: radius rounds to 0", StringComparison.Ordinal)),
            n => Assert.Contains(n, allowed));
    }

    [Fact] public void A_processed_file_is_unchanged()
    {
        byte[] packet = Packet("""crs:ProcessVersion="15.4" crs:Sharpness="10" crs:HasCrop="False" """);
        var notes = new List<string>();
        var s = XmpSidecar.ReadSettings(Path.Combine(_dir, "photo.dng"), packet, notes.Add);

        Assert.Equal(packet, s.Packet.ToArray());
        Assert.Equal(["HasCrop", "ProcessVersion", "Sharpness"], s.Names.Order(StringComparer.Ordinal));
        Assert.Equal(10, s.GetDouble("Sharpness", 0));
        Assert.Empty(s.Structured);
        Assert.Empty(notes);
    }

    [Fact] public void A_processed_sidecar_is_unchanged()
    {
        byte[] sidecar = Packet("""crs:ProcessVersion="11.0" crs:Exposure2012="+0.50" """);
        File.WriteAllBytes(Path.Combine(_dir, "photo.xmp"), sidecar);
        var notes = new List<string>();
        var s = XmpSidecar.ReadSettings(Path.Combine(_dir, "photo.dng"), Packet(CropOnly), notes.Add);

        Assert.Equal(sidecar, s.Packet.ToArray());
        Assert.Equal(["Exposure2012", "ProcessVersion"], s.Names.Order(StringComparer.Ordinal));
        Assert.Empty(notes);
    }

    [Fact] public void A_broken_sidecar_falls_back_then_defaults()
    {
        File.WriteAllText(Path.Combine(_dir, "photo.xmp"), "<x:xmpmeta");
        var notes = new List<string>();
        var s = XmpSidecar.ReadSettings(Path.Combine(_dir, "photo.dng"), Packet(CropOnly), floatingPoint: true, notes.Add);

        AssertDefaults(s);
        Assert.Equal(0.1, s.GetDouble("CropTop", 0));
        Assert.Equal(2, notes.Count);
        Assert.StartsWith("sidecar 'photo.xmp' ignored, using the XMP in the file: ", notes[0]);
        Assert.Equal(HdrNote, notes[1]);
    }

    [Fact] public void Broken_embedded_xmp_falls_back_to_the_defaults()
    {
        var notes = new List<string>();
        var s = XmpSidecar.ReadSettings(
            Path.Combine(_dir, "photo.dng"), Encoding.UTF8.GetBytes("<x:xmpmeta"), floatingPoint: true, notes.Add);

        AssertDefaults(s);
        Assert.Equal(1, s.GetDouble("HDREditMode", 0));
        Assert.Equal(2, notes.Count);
        Assert.StartsWith("the XMP in the file is not valid, Camera Raw settings ignored: ", notes[0]);
        Assert.Equal(HdrNote, notes[1]);
    }

    [Fact] public void A_sidecar_without_a_process_version_gets_the_defaults_under_it()
    {
        File.WriteAllBytes(Path.Combine(_dir, "photo.xmp"), Packet("""crs:Sharpness="10" crs:Exposure2012="-1" """));
        var notes = new List<string>();
        var s = XmpSidecar.ReadSettings(Path.Combine(_dir, "photo.dng"), Packet(CropOnly), floatingPoint: true, notes.Add);

        Assert.Equal(10, s.GetDouble("Sharpness", 0));
        Assert.Equal(-1, s.GetDouble("Exposure2012", 0));
        Assert.Equal(25, s.GetDouble("ColorNoiseReduction", 0));
        Assert.False(s.GetBool("HasCrop")); // the sidecar replaces the embedded XMP, crop included
        AssertAdobeColorLook(s);
        Assert.Equal([HdrNote], notes);
    }

    [Fact] public void Overrides_beat_the_file_and_the_defaults()
    {
        var s = XmpSidecar.ReadSettings(Path.Combine(_dir, "photo.dng"), Packet(CropOnly), floatingPoint: true, _ => { })
            .With(new Dictionary<string, string> { ["Sharpness"] = "0", ["CropTop"] = "0.3" });

        Assert.Equal(0, s.GetDouble("Sharpness", -1));
        Assert.Equal(0.3, s.GetDouble("CropTop", 0));
        Assert.Equal(25, s.GetDouble("ColorNoiseReduction", 0));
    }

    [Fact] public void Under_keeps_this_packet_when_it_has_a_look()
    {
        byte[] packet = Packet(CropOnly, """
            <crs:Look><rdf:Description crs:Name="Other" crs:Amount="1"><crs:Parameters><rdf:Description crs:LookTable="00000000000000000000000000000000"/></crs:Parameters></rdf:Description></crs:Look>
            """);
        var s = DevelopSettings.Parse(packet).Under(CameraRawDefaults.Unprocessed);

        Assert.Equal(packet, s.Packet.ToArray());
        Assert.Equal("Other", CreativeLook.FromXmp(s.Packet.Span, [])!.Name);
        Assert.Equal(40, s.GetDouble("Sharpness", 0));
    }

    [Fact] public void Under_merges_structured_settings_with_this_ones_on_top()
    {
        var s = DevelopSettings.Parse(Packet(CropOnly,
                "<crs:ToneCurvePV2012><rdf:Seq><rdf:li>0, 10</rdf:li><rdf:li>255, 255</rdf:li></rdf:Seq></crs:ToneCurvePV2012>"))
            .Under(CameraRawDefaults.Unprocessed);

        Assert.Equal(["0, 10", "255, 255"], s.Structured["ToneCurvePV2012"].Items);
        Assert.True(s.Structured.ContainsKey("Look"));
    }

    [GoldenFact] public void IsFloatingPoint_reads_the_main_ifd_sample_format()
    {
        Assert.True(DngSource.IsFloatingPoint(GoldenData.SamplePath("02_jxl_linear_raw_float")));
        Assert.False(DngSource.IsFloatingPoint(GoldenData.SamplePath("01_jxl_linear_raw_integer")));
    }

    [Fact] public void IsFloatingPoint_is_false_when_unreadable()
    {
        string junk = Path.Combine(_dir, "junk.dng");
        File.WriteAllBytes(junk, [1, 2, 3]);
        Assert.False(DngSource.IsFloatingPoint(junk));
        Assert.False(DngSource.IsFloatingPoint(Path.Combine(_dir, "missing.dng")));
        Assert.False(DngSource.IsFloatingPoint(null));
    }
}
