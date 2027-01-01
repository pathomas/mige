using DngSharp.Dng.Sdk.Container;
using DngSharp.Dng.Sdk.Imaging.Profile;
using DngSharp.Dng.Sdk.IO;
using DngSharp.Dng.Sdk.Imaging;
using DngSharp.Dng.Sdk.Render;
using Mige.Codecs.Dng;
using Mige.Codecs.Dng.Develop;
using Mige.Codecs.Dng.Gpu;
using Mige.Core;
using Mige.Tests.Support;

namespace Mige.Tests.Develop;

public sealed class DevelopDecodeTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("mige-develop-").FullName;
    private int _copies;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    // Copies a golden sample into its own folder under _dir, so a sidecar never lands next to the original.
    private string Copy(string sample)
    {
        string folder = Path.Combine(_dir, (_copies++).ToString(System.Globalization.CultureInfo.InvariantCulture));
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, sample + ".dng");
        File.Copy(GoldenData.SamplePath(sample), path);
        return path;
    }

    private static void Sidecar(string dngPath, string crsAttributes) =>
        File.WriteAllText(Path.ChangeExtension(dngPath, ".xmp"), $"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" crs:ProcessVersion="15.4" {crsAttributes}/>
             </rdf:RDF>
            </x:xmpmeta>
            """);

    // A sidecar holding exactly Camera Raw's defaults for a file it never processed. It has a ProcessVersion, so
    // nothing is added under it: a render with it is what an unprocessed floating-point file should give.
    private static void DefaultsSidecar(string dngPath) =>
        File.WriteAllBytes(Path.ChangeExtension(dngPath, ".xmp"), CameraRawDefaults.Unprocessed.Packet.ToArray());

    private static string DefaultsNote(string dngPath) =>
        $"Dng decoder: {Path.GetFileName(dngPath)}: {CameraRawDefaults.UnprocessedNote}";

    private static DngImageDecoder Dec(DngDecodeOptions options, List<string>? notes = null) =>
        new(acceleratedBackend: null, notes is null ? null : notes.Add, options);

    private static DecodedImage Run(DngImageDecoder decoder, string path)
    {
        using var stream = File.OpenRead(path);
        return decoder.Decode(stream, new DecodeContext(path));
    }

    private static PreparedNegative Prepare(string sampleOrPath)
    {
        using var file = File.OpenRead(File.Exists(sampleOrPath) ? sampleOrPath : GoldenData.SamplePath(sampleOrPath));
        using var stream = new DngStream(file, bigEndian: false, offsetInOriginalFile: 0, leaveOpen: true);
        return DngRenderer.Prepare(stream, DngContainer.Parse(stream), DngImageDecoder.CreateCodecRegistry());
    }

    private static double Mean(DecodedImage image) => image.Pixels.Average(b => (double)b);

    [GoldenFact]
    public void Sidecar_exposure_equals_cli_exposure_exactly()
    {
        string a = Copy("21_orientation_1"), b = Copy("21_orientation_1");
        Sidecar(a, """crs:Exposure2012="+1.00" """);
        Assert.Equal(Run(Dec(new(Exposure: 1.0)), b).Pixels, Run(Dec(new(ApplyXmpDevelop: true)), a).Pixels);
    }

    [GoldenFact]
    public void Positive_exposure_brightens()
    {
        string p = Copy("21_orientation_1");
        Assert.True(Mean(Run(Dec(new(Exposure: 1.0)), p)) > Mean(Run(Dec(DngDecodeOptions.Default), p)) + 5);
    }

    [GoldenFact]
    public void Sidecar_is_ignored_without_xmp_develop()
    {
        string p = Copy("21_orientation_1");
        Sidecar(p, """crs:Exposure2012="+2.00" """);
        Assert.Equal(Run(Dec(DngDecodeOptions.Default), Copy("21_orientation_1")).Pixels, Run(Dec(DngDecodeOptions.Default), p).Pixels);
    }

    [GoldenFact]
    public void Corrupt_sidecar_falls_back_with_one_note()
    {
        string p = Copy("21_orientation_1");
        File.WriteAllText(Path.ChangeExtension(p, ".xmp"), "<x:xmpmeta><rdf:RDF");
        var notes = new List<string>();
        var img = Run(Dec(new(ApplyXmpDevelop: true), notes), p);
        Assert.Equal(Run(Dec(DngDecodeOptions.Default), p).Pixels, img.Pixels);
        Assert.StartsWith("Dng decoder: 21_orientation_1.dng: sidecar '21_orientation_1.xmp' ignored, using the XMP in the file: ", Assert.Single(notes));
    }

    [GoldenFact]
    public void Unreadable_sidecar_falls_back_to_embedded_with_a_note()
    {
        // 01_jxl_linear_raw_integer embeds Exposure2012=+0.50; the sidecar's -2 must not be read.
        string a = Copy("01_jxl_linear_raw_integer"), b = Copy("01_jxl_linear_raw_integer");
        Sidecar(a, """crs:Exposure2012="-2.00" """);
        var notes = new List<string>();
        DecodedImage img;
        using (new FileStream(Path.ChangeExtension(a, ".xmp"), FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            img = Run(Dec(new(ApplyXmpDevelop: true, LookDirectories: []), notes), a);
        var embedded = new List<string>();
        Assert.Equal(Run(Dec(new(ApplyXmpDevelop: true, LookDirectories: []), embedded), b).Pixels, img.Pixels);
        // The embedded settings' own notes (both copies have the same file name), plus one about the sidecar.
        Assert.Equal(embedded.Count + 1, notes.Count);
        string note = Assert.Single(notes.Except(embedded));
        Assert.StartsWith("Dng decoder: 01_jxl_linear_raw_integer.dng: could not read sidecar '", note);
        Assert.Contains("01_jxl_linear_raw_integer.xmp", note);
        Assert.EndsWith("; using the XMP in the file", note);
    }

    [GoldenFact]
    public void Malformed_embedded_xmp_is_a_note_not_a_failure()
    {
        // Break the end tag of the embedded packet without moving any offset in the file.
        string p = Copy("01_jxl_linear_raw_integer");
        byte[] bytes = File.ReadAllBytes(p);
        byte[] end = System.Text.Encoding.ASCII.GetBytes("</x:xmpmeta>");
        int at = bytes.AsSpan().IndexOf(end);
        Assert.True(at >= 0, "the sample has no embedded XMP packet");
        bytes[at + end.Length - 2] = (byte)'X';
        File.WriteAllBytes(p, bytes);

        var notes = new List<string>();
        var img = Run(Dec(new(ApplyXmpDevelop: true, LookDirectories: []), notes), p);
        Assert.Equal(Run(Dec(DngDecodeOptions.Default), p).Pixels, img.Pixels);
        Assert.StartsWith("Dng decoder: 01_jxl_linear_raw_integer.dng: the XMP in the file is not valid, Camera Raw settings ignored: ",
            Assert.Single(notes));
    }

    [GoldenFact]
    public void Overrides_without_xmp_develop_still_apply()
    {
        // DngDecodeOptions.DevelopEnabled: supplying overrides enables develop processing, as --set implies --xmp-develop.
        string a = Copy("21_orientation_1"), b = Copy("21_orientation_1");
        var overrides = new Dictionary<string, string> { ["Exposure2012"] = "0.5" };
        var img = Run(Dec(new(Overrides: overrides)), a);
        Assert.Equal(Run(Dec(new(Exposure: 0.5)), b).Pixels, img.Pixels);
        Assert.NotEqual(Run(Dec(DngDecodeOptions.Default), b).Pixels, img.Pixels);
        Assert.Equal(Run(Dec(DngDecodeOptions.Default), b).Pixels, Run(Dec(new(Overrides: new Dictionary<string, string>())), a).Pixels);
    }

    [GoldenFact]
    public void A_sidecar_without_camera_raw_settings_falls_back_to_the_embedded_xmp()
    {
        // 01_jxl_linear_raw_integer embeds Exposure2012=+0.50 (and a custom white balance).
        string a = Copy("01_jxl_linear_raw_integer"), b = Copy("01_jxl_linear_raw_integer");
        File.WriteAllText(Path.ChangeExtension(a, ".xmp"), """
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:dc="http://purl.org/dc/elements/1.1/" dc:format="image/dng"/>
             </rdf:RDF>
            </x:xmpmeta>
            """);
        var notes = new List<string>();
        var img = Run(Dec(new(ApplyXmpDevelop: true, LookDirectories: []), notes), a);
        Assert.Equal(Run(Dec(new(ApplyXmpDevelop: true, LookDirectories: [])), b).Pixels, img.Pixels);
        Assert.NotEqual(Run(Dec(DngDecodeOptions.Default), b).Pixels, img.Pixels); // the embedded exposure was applied
        Assert.Contains("Dng decoder: 01_jxl_linear_raw_integer.dng: sidecar '01_jxl_linear_raw_integer.xmp' has no Camera Raw settings; using the XMP in the file", notes);
    }

    [GoldenFact]
    public void Gpu_fallback_note_names_the_file_and_is_given_once()
    {
        string p = Copy("21_orientation_1");
        var notes = new List<string>();
        var fake = new ThrowingBackend();
        var img = Run(new DngImageDecoder(fake, notes.Add), p);
        Assert.Equal(Run(Dec(DngDecodeOptions.Default), p).Pixels, img.Pixels);
        Assert.Equal("Dng decoder: 21_orientation_1.dng: Fake render failed, using the CPU: out of memory", Assert.Single(notes));
    }

    private sealed class ThrowingBackend : IRenderBackend
    {
        public string Name => "Fake";
        public bool CanRender(PreparedNegative n, RenderSettings s) => true;
        public byte[] RenderRgb8(PreparedNegative n, RenderSettings s) => throw new InvalidOperationException("out of memory");
        public ushort[] RenderRgb16(PreparedNegative n, RenderSettings s) => throw new InvalidOperationException("out of memory");
        public SimpleImage RenderLinear(PreparedNegative n, RenderSettings s) => throw new InvalidOperationException("out of memory");
    }

    [GoldenFact]
    public void Sample_premises_hold()
    {
        // The sidecar tests use 21_orientation_1 because the file itself carries no XMP to interfere.
        Assert.True(Prepare("21_orientation_1").Xmp.IsEmpty);
        Assert.True(Prepare("16_synthetic_rgbtables_background").Xmp.IsEmpty);
        Assert.False(Prepare("05_PGTM2_unsigned8").Xmp.IsEmpty);
    }

    [GoldenFact]
    public void Embedded_xmp_without_camera_raw_settings_renders_as_without_the_flag()
    {
        // 05_PGTM2_unsigned8 has an XMP packet (cr_validate history) with no crs: settings.
        string p = Copy("05_PGTM2_unsigned8");
        var notes = new List<string>();
        Assert.Equal(Run(Dec(DngDecodeOptions.Default), p).Pixels, Run(Dec(new(ApplyXmpDevelop: true), notes), p).Pixels);
        Assert.Empty(notes);
    }

    [GoldenFact]
    public void No_xmp_at_all_renders_as_without_the_flag()
    {
        // The plan named 05_PGTM2_unsigned8, but it carries an XMP packet; this sample has none.
        string p = Copy("16_synthetic_rgbtables_background");
        var notes = new List<string>();
        Assert.Equal(Run(Dec(DngDecodeOptions.Default), p).Pixels, Run(Dec(new(ApplyXmpDevelop: true), notes), p).Pixels);
        Assert.Empty(notes);
    }

    [GoldenFact]
    public void A_floating_point_dng_without_settings_renders_with_the_defaults()
    {
        // The floating-point sample whose own XMP, if any, has no crs:ProcessVersion (02_jxl_linear_raw_float has one).
        string p = Copy("14_hdr_sdr_profiles"), d = Copy("14_hdr_sdr_profiles");
        DefaultsSidecar(d);
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []);
        var notes = new List<string>();
        var expected = new List<string>();

        var img = Run(Dec(options, notes), p);

        Assert.Equal(Run(Dec(options, expected), d).Pixels, img.Pixels);
        Assert.NotEqual(Run(Dec(DngDecodeOptions.Default), p).Pixels, img.Pixels);
        Assert.Equal(expected.Prepend(DefaultsNote(p)), notes);
    }

    [GoldenFact]
    public void A_floating_point_dng_keeps_its_own_crop_over_the_defaults()
    {
        string p = Copy("02_jxl_linear_raw_float"), d = Copy("02_jxl_linear_raw_float");
        // A sidecar with only a crop and no ProcessVersion, as the unprocessed HDR merges of the reference set hold.
        File.WriteAllText(Path.ChangeExtension(p, ".xmp"), """
            <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
            <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/"
             crs:HasCrop="True" crs:CropTop="0" crs:CropLeft="0" crs:CropBottom="0.5" crs:CropRight="0.5"/>
            </rdf:RDF></x:xmpmeta>
            """);
        var notes = new List<string>();
        var img = Run(Dec(new(ApplyXmpDevelop: true, LookDirectories: []), notes), p);
        Assert.Contains(DefaultsNote(p), notes);
        DefaultsSidecar(d);
        var whole = Run(Dec(new(ApplyXmpDevelop: true, LookDirectories: [])), d);
        // The file's own crop, on top of the defaults (half of each side, give or take the rounding).
        Assert.InRange(img.Width, whole.Width / 2, whole.Width / 2 + 1);
        Assert.InRange(img.Height, whole.Height / 2, whole.Height / 2 + 1);
    }

    [GoldenFact]
    public void Overrides_win_over_the_sidecar()
    {
        string a = Copy("21_orientation_1"), b = Copy("21_orientation_1");
        Sidecar(a, """crs:Exposure2012="+2.00" """);
        var overrides = new Dictionary<string, string> { ["Exposure2012"] = "0.5" };
        Assert.Equal(Run(Dec(new(Exposure: 0.5)), b).Pixels, Run(Dec(new(ApplyXmpDevelop: true, Overrides: overrides)), a).Pixels);
    }

    [GoldenFact]
    public void Sidecar_settings_beat_the_embedded_settings()
    {
        // 01_jxl_linear_raw_integer embeds WhiteBalance=Custom, Temperature, Tint and Exposure2012=+0.50.
        string a = Copy("01_jxl_linear_raw_integer"), b = Copy("01_jxl_linear_raw_integer");
        var embedded = new List<string>();
        Run(Dec(new(ApplyXmpDevelop: true, LookDirectories: []), embedded), b);
        Assert.DoesNotContain(embedded, n => n.Contains("WhiteBalance")); // the embedded Custom is applied

        Sidecar(a, """crs:Exposure2012="-1.00" crs:ShadowTint="+10" """);
        var notes = new List<string>();
        // Share 1: the linear mode in full, which the comparison below renders without develop.
        var img = Run(Dec(new(ApplyXmpDevelop: true, LookDirectories: [],
            Tuning: DevelopTuning.Defaults.With("Tone.NegativeExposureLinearShare", 1)), notes), a);
        // The sidecar's exposure, not the file's +0.50; at share 1 a negative develop exposure renders in both modes.
        Assert.Equal(Run(Dec(new(Exposure: -1.0, LinearNegativeExposure: true, RecoverHighlights: true)), b).Pixels, img.Pixels);
        Assert.Equal("Dng decoder: 01_jxl_linear_raw_integer.dng: Camera Raw settings not applied: ShadowTint", Assert.Single(notes));
    }

    [GoldenFact]
    public void Unapplied_settings_are_reported_once()
    {
        string p = Copy("21_orientation_1");
        Sidecar(p, """crs:ShadowTint="+10" crs:PerspectiveVertical="+20" """);
        var notes = new List<string>();
        Run(Dec(new(ApplyXmpDevelop: true), notes), p);
        Assert.Equal("Dng decoder: 21_orientation_1.dng: Camera Raw settings not applied: PerspectiveVertical, ShadowTint", Assert.Single(notes));
    }

    [GoldenFact]
    public void Sidecar_crop_is_applied_after_orientation_and_unapplied_settings_are_reported()
    {
        string p = Copy("21_orientation_6"); // upright size 64 x 96
        Assert.Equal((64, 96), Size(Run(Dec(DngDecodeOptions.Default), p)));
        Sidecar(p, """crs:HasCrop="True" crs:CropTop="0" crs:CropLeft="0" crs:CropBottom="0.5" crs:CropRight="0.5" crs:PerspectiveVertical="+20" """);
        var notes = new List<string>();
        var img = Run(Dec(new(ApplyXmpDevelop: true), notes), p);
        Assert.Equal((32, 48), Size(img));
        Assert.Equal(Run(Dec(DngDecodeOptions.Default), p).Pixels[..3], img.Pixels[..3]); // same top-left pixel
        Assert.Contains(notes, n => n.Contains("not applied") && n.Contains("PerspectiveVertical"));
    }

    [ReferenceSetTheory] // the user's reference set; sizes are the reference JPEGs'
    [InlineData("IMG_9630-HDR.dng", 3037, 4556)]
    [InlineData("IMG_0983-HDR.dng", 5061, 3374)]
    public void Embedded_crop_gives_the_reference_jpeg_size(string file, int width, int height)
    {
        var img = Run(Dec(new(ApplyXmpDevelop: true)), ReferenceSet.Path(file));
        Assert.InRange(img.Width, width - 1, width + 1);
        Assert.InRange(img.Height, height - 1, height + 1);
    }

    [GpuTheory]
    [InlineData("21_orientation_6", false)]
    [InlineData("21_orientation_6", true)]
    public void Develop_render_on_gpu_equals_cpu_within_2_codes(string name, bool withLook)
    {
        string p = Copy(name);
        string look = withLook ? InlineLook() : "/>";
        File.WriteAllText(Path.ChangeExtension(p, ".xmp"), $"""
            <x:xmpmeta xmlns:x="adobe:ns:meta/">
             <rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
              <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/"
               crs:Exposure2012="+0.75" crs:HasCrop="True" crs:CropTop="0.1" crs:CropLeft="0.2" crs:CropBottom="0.9" crs:CropRight="0.7"{look}
             </rdf:RDF>
            </x:xmpmeta>
            """);
        var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []);
        using var gpu = new GpuDngRenderBackend();
        Assert.True(gpu.IsAvailable, "GPU backend reports no device");

        // The GPU must accept this plan, or the comparison below would be CPU against CPU.
        var prepared = Prepare(p);
        var plan = DevelopRenderer.Plan(prepared, DevelopSettings.Parse(File.ReadAllBytes(Path.ChangeExtension(p, ".xmp"))), options);
        Assert.Empty(plan.Notes);
        Assert.Empty(plan.Unrecognised); // the inline crs:Table_<digest> goes with the look
        Assert.Equal(withLook, plan.Settings.Look?.Table is not null);
        Assert.True(gpu.CanRender(prepared, plan.Settings), "GPU backend declines the develop plan");

        var notes = new List<string>();
        var onGpu = Run(new DngImageDecoder(gpu, notes.Add, options), p);
        var onCpu = Run(Dec(options), p);
        Assert.DoesNotContain(notes, n => n.Contains("using the CPU"));
        var stats = ImageDiff.Compare(onGpu, onCpu);
        Assert.True(stats.Max <= 2, $"{name} (look {withLook}): GPU vs CPU max {stats.Max}, mean {stats.Mean:0.000}");
        if (withLook) Assert.NotEqual(Run(Dec(options), WithoutLook(p)).Pixels, onCpu.Pixels); // the look changed the render
    }

    // Closes the Description start tag with crs:Look naming a small inline look table (crs:Table_<digest>).
    private static string InlineLook()
    {
        var data = new float[4 * 3 * 1 * 3];
        for (int i = 0; i < data.Length; i += 3) { data[i] = 10 * (i % 5); data[i + 1] = 1.2f; data[i + 2] = 0.9f; }
        var table = new XmpLookTable(new HueSatMap(4, 3, 1, data), 1.0, 1.0, 0);
        string digest = XmpBigTable.Digest(table);
        return $"""
             crs:Table_{digest}="{XmpBigTable.EncodeLookTable(table)}">
               <crs:Look><rdf:Description crs:Name="Mige Test Look" crs:Amount="1"><crs:Parameters><rdf:Description crs:LookTable="{digest}"/></crs:Parameters></rdf:Description></crs:Look>
              </rdf:Description>
            """;
    }

    // A copy of the file (in its own folder) with the same sidecar minus the look.
    private string WithoutLook(string path)
    {
        string copy = Copy(Path.GetFileNameWithoutExtension(path));
        Sidecar(copy, """crs:Exposure2012="+0.75" crs:HasCrop="True" crs:CropTop="0.1" crs:CropLeft="0.2" crs:CropBottom="0.9" crs:CropRight="0.7" """);
        return copy;
    }

    private static (int, int) Size(DecodedImage image) => (image.Width, image.Height);
}
