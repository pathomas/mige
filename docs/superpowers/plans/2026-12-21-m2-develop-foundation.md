# M2 — Develop Foundation Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** `mige photo.dng out.jpg --xmp-develop` applies the Camera Raw settings Mige supports so far (exposure, look, straight crop), reports the ones it does not, and exposes dngSharp's render options on the command line.

**Architecture:** The decoder learns the source path through a new `DecodeContext`, so it can find a sidecar. Camera Raw XMP is parsed into a `DevelopSettings` value. `DevelopRenderer.Plan` turns settings plus options into a `DevelopPlan`: the (possibly gain-adjusted) negative, dngSharp `RenderSettings`, a list of post-render pixel steps, and the settings left unapplied. `DngImageDecoder` executes the plan on the GPU or CPU backend. Later milestones add sliders by extending `Plan`, without touching the decoder or CLI.

**Tech Stack:** .NET 10, `DngSharp.Dng.Sdk` 0.2.2 (`DngRenderer`, `RenderSettings`, `CreativeLook`, `XmpLook`), `System.Xml.Linq` for XMP, xUnit.

**Spec:** `TODO.md` (Focus B: "Where each slider plugs in", steps "XMP model", "Develop pipeline", "CLI", order item 1; P2) and `docs/superpowers/plans/2026-12-21-roadmap.md` (reference set survey).

## Global Constraints

- Default output must not change: without `--xmp-develop` or a render flag, every golden test from M1 still passes unchanged.
- Never modify or write into `H:\git\dngSharp` (including `tests\testdata`).
- `Mige.Core` stays format-agnostic: no DNG or Camera Raw types in it.
- Everything `Plan` produces through `RenderSettings`, a profile override or gains must work on both backends; only `IPostRenderStep`s are CPU-only.
- Settings source order: CLI `--set` > sidecar `<name>.xmp` > XMP embedded in the DNG.
- A setting that is present, non-default and not applied is always reported; never silently ignored.
- `dotnet build Mige.slnx`: 0 warnings. `dotnet test Mige.slnx`: all pass.
- Commit at each task's Commit step (approved by the user 2026-12-21) on branch `pathomas-DNGSharp`. Never push.

## Review Focus

1. A sidecar that is not valid XML (truncated, or a different file that happens to be named `.xmp`) must not fail the conversion: use the embedded XMP and emit one note. → Task 2.
2. A DNG with no XMP at all under `--xmp-develop` renders exactly as without the flag. → Task 4.
3. Numeric values written with a leading `+` (`crs:Exposure2012="+0.50"`, how Camera Raw writes them) and values in element form (`<crs:Exposure2012>0.5</crs:Exposure2012>`) must parse the same as `0.50` in attribute form. → Task 2.
4. Crop rectangles that are degenerate or out of range (right ≤ left, values outside 0–1, a crop smaller than one pixel) must be ignored with a note, not crash or produce an empty image. → Task 3.
5. `--set` with an unknown name or a non-numeric value, and `--exposure` without a number, must be usage errors (exit code 2), not silently dropped. → Task 5.

---

### Task 1: Decode context in Mige.Core

**Files:**
- Create: `src/Mige.Core/DecodeContext.cs`
- Modify: `src/Mige.Core/IImageDecoder.cs`, `ImageConverter.cs`, `BatchConverter.cs`, `BenchmarkRunner.cs`
- Test: `tests/Mige.Tests/Core/DecodeContextTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record DecodeContext(string? SourcePath = null)`
  - On `IImageDecoder`: `DecodedImage Decode(Stream stream, DecodeContext context) => Decode(stream);` (default interface method, so existing decoders need no change).
  - All three converters call `decoder.Decode(input, new DecodeContext(Path.GetFullPath(inputPath)))`.

- [ ] **Step 1: Write the failing test**

```csharp
private sealed class RecordingDecoder : IImageDecoder
{
    public DecodeContext? Seen;
    public string Name => "Rec";
    public bool CanDecode(string path) => path.EndsWith(".rec");
    public bool CanDecode(ReadOnlySpan<byte> header) => false;
    public DecodedImage Decode(Stream stream) => new(1, 1, new byte[3]);
    public DecodedImage Decode(Stream stream, DecodeContext context) { Seen = context; return Decode(stream); }
}

[Fact]
public void Converter_passes_the_full_source_path()
{
    string dir = Directory.CreateTempSubdirectory().FullName, input = Path.Combine(dir, "a.rec");
    File.WriteAllBytes(input, [1]);
    var decoders = new DecoderRegistry(); var rec = new RecordingDecoder(); decoders.Register(rec);
    var encoders = new EncoderRegistry(); encoders.Register(new PngImageEncoder());
    new ImageConverter(decoders, encoders).Convert(input, Path.Combine(dir, "a.png"));
    Assert.Equal(input, rec.Seen!.SourcePath);
}
```

Add the same assertion for `BatchConverter.ConvertBatchAsync` and `BenchmarkRunner.Run` (one test each, same decoder).

- [ ] **Step 2: Run to verify it fails** — `dotnet test tests/Mige.Tests --filter DecodeContextTests` → build error.
- [ ] **Step 3: Implement** the record, the default method and the three call sites.
- [ ] **Step 4: Run to verify it passes** — 3 passed; full suite still green.
- [ ] **Step 5: Commit** — `core: pass a DecodeContext with the source path to decoders`

---

### Task 2: Camera Raw settings model and sources

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/DevelopSettings.cs`
- Create: `src/Mige.Codecs.Dng/Develop/CameraRawDefaults.cs`
- Create: `src/Mige.Codecs.Dng/Develop/XmpSidecar.cs`
- Create: `tests/Mige.Tests/Support/ReferenceSet.cs`
- Test: `tests/Mige.Tests/Develop/DevelopSettingsTests.cs`, `XmpSidecarTests.cs`

**Interfaces:**
- Produces:
  - `public sealed class DevelopSettings` — an immutable, case-sensitive map of `crs:` property local names to their string values (scalar properties only), plus the raw packet:
    - `static DevelopSettings Empty`
    - `static DevelopSettings Parse(ReadOnlySpan<byte> xmpPacket)` — empty span or a packet without `crs:` properties gives `Empty`; malformed XML throws `FormatException`.
    - `ReadOnlyMemory<byte> Packet` — the packet parsed (what `CreativeLook.FromXmp` needs).
    - `bool TryGetDouble(string name, out double value)`, `double GetDouble(string name, double fallback)`, `bool GetBool(string name)` (`"True"`/`"true"`), `string? GetString(string name)`.
    - `DevelopSettings With(IReadOnlyDictionary<string, string> overrides)` — overrides win; `Packet` is kept.
    - `IReadOnlyCollection<string> Names`.
  - `static class CameraRawDefaults`:
    - `static IReadOnlyDictionary<string, double> Defaults` — the value at which each known setting does nothing. Everything is `0` except: `Sharpness` 40, `SharpenRadius` 1, `SharpenDetail` 25, `SharpenEdgeMasking` 0, `ColorNoiseReduction` 25, `ColorNoiseReductionDetail` 50, `ColorNoiseReductionSmoothness` 50, `LuminanceNoiseReductionDetail` 50, `LuminanceNoiseReductionContrast` 0, `ParametricShadowSplit` 25, `ParametricMidtoneSplit` 50, `ParametricHighlightSplit` 75, `ColorGradeBlending` 50, `GrainSize` 25, `GrainFrequency` 50, `PostCropVignetteMidpoint` 50, `PostCropVignetteFeather` 50.
    - `static IReadOnlyList<string> KnownSliders` — the names `IsActive` reports on: `Exposure2012`, `Contrast2012`, `Highlights2012`, `Shadows2012`, `Whites2012`, `Blacks2012`, `Texture`, `Clarity2012`, `Dehaze`, `Vibrance`, `Saturation`, `Temperature`, `Tint`, the eight-colour `HueAdjustment*` / `SaturationAdjustment*` / `LuminanceAdjustment*` sets (`Red`, `Orange`, `Yellow`, `Green`, `Aqua`, `Blue`, `Purple`, `Magenta`), `ParametricShadows`, `ParametricDarks`, `ParametricLights`, `ParametricHighlights`, `Sharpness`, `LuminanceSmoothing`, `ColorNoiseReduction`, `PostCropVignetteAmount`, `GrainAmount`, `SplitToningShadowSaturation`, `SplitToningHighlightSaturation`, `ColorGradeMidtoneSat`, `CropAngle`, `LensProfileEnable`, `PerspectiveRotate`.
    - `static bool IsActive(DevelopSettings s, string name)` — present, numeric (or `LensProfileEnable` = 1), and different from its default. Special cases: `Temperature` and `Tint` are active only when `WhiteBalance` is present and not `"As Shot"`; `Sharpness` and `ColorNoiseReduction` are active whenever non-zero (their Camera Raw defaults are real processing Mige does not do yet).
  - Test support: `static class ReferenceSet { static string? Root; static string Path(string fileName); }` — `<GoldenData.Root>/tests/testdata` when it exists, else null; plus `ReferenceSetFactAttribute` / `ReferenceSetTheoryAttribute`, skipped when `Root` is null (never required: the set is a local, 13 GB folder).
  - `static class XmpSidecar { static bool TryRead(string? sourcePath, out byte[] packet, out string? problem); }` — looks for `<dir>/<base>.xmp`, then `<dir>/<base>.XMP`; `problem` is set (and `false` returned) when a file exists but cannot be read.

XMP parsing: load with `XDocument`, take every `rdf:Description` under `rdf:RDF`; a `crs:` attribute and a `crs:` child element with only text content both count as scalar properties; structured children (`rdf:Seq`, `rdf:Description`, `rdf:parseType`) are skipped. Namespace URI `http://ns.adobe.com/camera-raw-settings/1.0/`. Numbers parse with `CultureInfo.InvariantCulture` and `NumberStyles.Float` (accepts a leading `+`). Trailing bytes after `</x:xmpmeta>` (the `<?xpacket end?>` padding) are trimmed before parsing.

- [ ] **Step 1: Write the failing tests**

```csharp
private static DevelopSettings P(string crsAttributes, string children = "") => DevelopSettings.Parse(Encoding.UTF8.GetBytes($"""
    <x:xmpmeta xmlns:x="adobe:ns:meta/"><rdf:RDF xmlns:rdf="http://www.w3.org/1999/02/22-rdf-syntax-ns#">
    <rdf:Description rdf:about="" xmlns:crs="http://ns.adobe.com/camera-raw-settings/1.0/" {crsAttributes}>{children}</rdf:Description>
    </rdf:RDF></x:xmpmeta>
    """));

[Fact] public void Reads_attribute_form_with_leading_plus() =>
    Assert.Equal(0.5, P("""crs:Exposure2012="+0.50" """).GetDouble("Exposure2012", 0));

[Fact] public void Reads_element_form() =>
    Assert.Equal(-1.25, P("", "<crs:Exposure2012>-1.25</crs:Exposure2012>").GetDouble("Exposure2012", 0));

[Fact] public void Skips_structured_children() =>
    Assert.DoesNotContain("ToneCurvePV2012", P("", "<crs:ToneCurvePV2012><rdf:Seq><rdf:li>0, 0</rdf:li></rdf:Seq></crs:ToneCurvePV2012>").Names);

[Fact] public void Empty_packet_is_Empty() => Assert.Same(DevelopSettings.Empty, DevelopSettings.Parse(default));

[Fact] public void Malformed_xml_throws_FormatException() =>
    Assert.Throws<FormatException>(() => DevelopSettings.Parse("<x:xmpmeta><rdf:RDF"u8));

[Fact] public void Overrides_win_and_keep_the_packet()
{
    var s = P("""crs:Contrast2012="+5" """);
    var o = s.With(new Dictionary<string, string> { ["Contrast2012"] = "20", ["Vibrance"] = "10" });
    Assert.Equal(20, o.GetDouble("Contrast2012", 0)); Assert.Equal(10, o.GetDouble("Vibrance", 0));
    Assert.True(o.Packet.Span.SequenceEqual(s.Packet.Span));
}

[Theory]
[InlineData("""crs:Contrast2012="+5" """, "Contrast2012", true)]
[InlineData("""crs:Contrast2012="0" """, "Contrast2012", false)]
[InlineData("""crs:SharpenRadius="+1.0" """, "SharpenRadius", false)]
[InlineData("""crs:Sharpness="40" """, "Sharpness", true)]
[InlineData("""crs:Temperature="5200" crs:WhiteBalance="As Shot" """, "Temperature", false)]
[InlineData("""crs:Temperature="5200" crs:WhiteBalance="Custom" """, "Temperature", true)]
[InlineData("", "Vibrance", false)]
public void IsActive(string attrs, string name, bool expected) =>
    Assert.Equal(expected, CameraRawDefaults.IsActive(P(attrs), name));
```

`XmpSidecarTests`: in a temp folder, `photo.dng` + `photo.xmp` → `TryRead` true with the file's bytes; no sidecar → false with `problem` null; `sourcePath` null → false; `photo.xmp` locked for exclusive access → false with `problem` naming the file.

Golden-dependent test (uses the user's reference set when present; skip otherwise via a `ReferenceSetFact` attribute keyed on `<dngSharp root>/tests/testdata`):

```csharp
[ReferenceSetFact]
public void Parses_a_real_camera_raw_packet()
{
    var s = EmbeddedXmp("IMG_9630-HDR.dng"); // helper: DngRenderer.Prepare(...).Xmp → DevelopSettings.Parse
    Assert.True(s.GetBool("HasCrop"));
    Assert.Equal(0.229861, s.GetDouble("CropTop", 0), 6);
    Assert.Equal("As Shot", s.GetString("WhiteBalance"));
}
```

- [ ] **Step 2: Run to verify they fail** — build error.
- [ ] **Step 3: Implement** the three types.
- [ ] **Step 4: Run to verify they pass.**
- [ ] **Step 5: Commit** — `dng: Camera Raw settings model, defaults table and sidecar reader`

---

### Task 3: Develop plan and post-render crop

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/DngDecodeOptions.cs`
- Create: `src/Mige.Codecs.Dng/Develop/DevelopPlan.cs`
- Create: `src/Mige.Codecs.Dng/Develop/DevelopRenderer.cs`
- Create: `src/Mige.Codecs.Dng/Develop/IPostRenderStep.cs`
- Create: `src/Mige.Codecs.Dng/Develop/CropStep.cs`
- Test: `tests/Mige.Tests/Develop/DevelopRendererTests.cs`, `CropStepTests.cs`

**Interfaces:**
- Consumes: `DevelopSettings`, `CameraRawDefaults` (Task 2); dngSharp `PreparedNegative`, `RenderSettings(ColorSpace, ToneMapToSdr, ProfileOverride, Exposure, Look, LinearNegativeExposure, RecoverHighlights)`, `CreativeLook.FromXmp(ReadOnlySpan<byte>, IEnumerable<string>)`, `XmpLook.DefaultSearchDirectories`.
- Produces:
  - `public sealed record DngDecodeOptions(bool ApplyXmpDevelop = false, double Exposure = 0.0, bool RecoverHighlights = false, bool LinearNegativeExposure = false, IReadOnlyDictionary<string, string>? Overrides = null, IReadOnlyList<string>? LookDirectories = null)` with `static DngDecodeOptions Default`.
  - `public interface IPostRenderStep { string Name { get; } DecodedImage Apply(DecodedImage image); }` — runs on the upright RGB24 image.
  - `public sealed record DevelopPlan(PreparedNegative Negative, RenderSettings Settings, IReadOnlyList<IPostRenderStep> PostSteps, IReadOnlyList<string> Unapplied, IReadOnlyList<string> Notes)`.
  - `public static class DevelopRenderer { public static DevelopPlan Plan(PreparedNegative negative, DevelopSettings settings, DngDecodeOptions options); }`
  - `public sealed class CropStep(double top, double left, double bottom, double right) : IPostRenderStep` with `static CropStep? TryCreate(DevelopSettings s, out string? problem)`.

Rules for `Plan`:
- `Settings.Exposure` = `options.Exposure` + (`ApplyXmpDevelop` ? `settings.GetDouble("Exposure2012", 0)` : 0). `RecoverHighlights` and `LinearNegativeExposure` come from `options` only.
- When `ApplyXmpDevelop` and `settings.Packet` is not empty: `Settings.Look = CreativeLook.FromXmp(packet, options.LookDirectories ?? XmpLook.DefaultSearchDirectories)`. Add to `Notes`: `"look '<name>': table not found (digest <d>); install Camera Raw profiles or pass --look-dir"` when `MissingTableDigest` is set, and one note listing `Look.Unsupported` when not empty.
- When `ApplyXmpDevelop` and `HasCrop` is true: add `CropStep.TryCreate(...)`; a `problem` goes to `Notes` and no step is added. `CropAngle` ≠ 0 → crop is applied without the rotation and `CropAngle` is listed in `Unapplied`.
- `Unapplied` = every name in `CameraRawDefaults.KnownSliders` for which `IsActive` is true, except `Exposure2012`, in `KnownSliders` order. Empty when `ApplyXmpDevelop` is false.
- When `ApplyXmpDevelop` is false and `Overrides` is null, `Plan` returns `Settings == new RenderSettings() with { Exposure, RecoverHighlights, LinearNegativeExposure }`, no steps, no notes.
- `Negative` is returned unchanged in M2 (white-balance gains arrive in M7).

Crop geometry (decision, to be confirmed by the Task 4 size assertions): Camera Raw's `CropTop/Left/Bottom/Right` are fractions of the **upright** image (after orientation), measured from its top-left. Pixel rectangle: `x0 = round(left × W)`, `x1 = round(right × W)`, `y0 = round(top × H)`, `y1 = round(bottom × H)`, rounding half away from zero. `TryCreate` returns null with a `problem` when any value is outside [0, 1], or `right ≤ left`, or `bottom ≤ top`; `Apply` returns the input unchanged if the pixel rectangle is empty.

- [ ] **Step 1: Write the failing tests**

```csharp
// CropStepTests
[Fact]
public void Crops_by_fractions_of_the_image()
{
    var img = Gradient(width: 100, height: 50);               // pixel (x, y) = (x, y, 0)
    var o = new CropStep(top: 0.2, left: 0.1, bottom: 0.8, right: 0.6).Apply(img);
    Assert.Equal((50, 30), (o.Width, o.Height));
    Assert.Equal(new byte[] { 10, 10, 0 }, o.Pixels[..3]);    // source pixel (10, 10)
}

[Theory]
[InlineData(0.5, 0.0, 0.5, 1.0)] [InlineData(0.0, 0.7, 1.0, 0.2)] [InlineData(-0.1, 0.0, 1.0, 1.0)] [InlineData(0.0, 0.0, 1.0, 1.5)]
public void Rejects_degenerate_or_out_of_range_rectangles(double t, double l, double b, double r)
{
    var s = Settings(("HasCrop", "True"), ("CropTop", t), ("CropLeft", l), ("CropBottom", b), ("CropRight", r));
    Assert.Null(CropStep.TryCreate(s, out var problem)); Assert.NotNull(problem);
}

[Fact]
public void A_crop_smaller_than_a_pixel_leaves_the_image_alone() =>
    Assert.Equal((4, 4), Size(new CropStep(0.5, 0.5, 0.5001, 0.5001).Apply(Gradient(4, 4))));

// DevelopRendererTests (N = a PreparedNegative from GoldenData sample "21_orientation_1"; [GoldenFact])
[GoldenFact] public void Off_by_default() {
    var p = DevelopRenderer.Plan(N, Settings(("Exposure2012", 1.0), ("Contrast2012", 20)), DngDecodeOptions.Default);
    Assert.Equal(new RenderSettings(), p.Settings); Assert.Empty(p.PostSteps); Assert.Empty(p.Unapplied); Assert.Empty(p.Notes); }

[GoldenFact] public void Xmp_exposure_adds_to_cli_exposure() =>
    Assert.Equal(1.5, DevelopRenderer.Plan(N, Settings(("Exposure2012", 1.0)), new(ApplyXmpDevelop: true, Exposure: 0.5)).Settings.Exposure);

[GoldenFact] public void Cli_exposure_applies_without_xmp_develop() =>
    Assert.Equal(0.5, DevelopRenderer.Plan(N, Settings(("Exposure2012", 1.0)), new(Exposure: 0.5)).Settings.Exposure);

[GoldenFact] public void Lists_active_sliders_it_does_not_apply_in_known_order() =>
    Assert.Equal(["Contrast2012", "Highlights2012", "Vibrance", "Sharpness"],
        DevelopRenderer.Plan(N, Settings(("Vibrance", 10), ("Sharpness", 40), ("Highlights2012", -50), ("Contrast2012", 5), ("Exposure2012", 1), ("Saturation", 0)),
            new(ApplyXmpDevelop: true)).Unapplied);

[GoldenFact] public void Crop_with_angle_is_applied_straight_and_reported() {
    var p = DevelopRenderer.Plan(N, Settings(("HasCrop", "True"), ("CropTop", 0.1), ("CropLeft", 0.1), ("CropBottom", 0.9), ("CropRight", 0.9), ("CropAngle", 2.5)), new(ApplyXmpDevelop: true));
    Assert.IsType<CropStep>(Assert.Single(p.PostSteps)); Assert.Contains("CropAngle", p.Unapplied); }

[GoldenFact] public void Bad_crop_becomes_a_note_not_a_step() {
    var p = DevelopRenderer.Plan(N, Settings(("HasCrop", "True"), ("CropTop", 0.9), ("CropLeft", 0), ("CropBottom", 0.1), ("CropRight", 1)), new(ApplyXmpDevelop: true));
    Assert.Empty(p.PostSteps); Assert.Single(p.Notes); }
```

- [ ] **Step 2: Run to verify they fail** — build error.
- [ ] **Step 3: Implement** the five files.
- [ ] **Step 4: Run to verify they pass.**
- [ ] **Step 5: Commit** — `dng: DevelopRenderer plan (exposure, look, crop) and unapplied-settings report`

---

### Task 4: Decoder executes the plan

**Files:**
- Modify: `src/Mige.Codecs.Dng/DngImageDecoder.cs`
- Test: `tests/Mige.Tests/Develop/DevelopDecodeTests.cs`

**Interfaces:**
- Consumes: Tasks 1–3.
- Produces: constructor `DngImageDecoder(IRenderBackend? acceleratedBackend, Action<string>? diagnostics, DngDecodeOptions? options = null)`; `Decode(Stream, DecodeContext)` overridden. `Decode(Stream)` delegates with `new DecodeContext()`.

Decode flow: `Prepare` → settings = sidecar packet if `XmpSidecar.TryRead(context.SourcePath)` else `prepared.Xmp`, parsed with `DevelopSettings.Parse` (settings are read only when `options.ApplyXmpDevelop` or `options.Overrides` is set) → `.With(options.Overrides)` → `DevelopRenderer.Plan` → render `plan.Negative` with `plan.Settings` on the accelerated backend or CPU (existing fallback logic) → orientation → each `plan.PostSteps` in order → diagnostics. Failure handling: a sidecar `problem`, or a `FormatException` from parsing a sidecar, emits one note and falls back to the embedded XMP; a `FormatException` from the embedded XMP emits one note and continues with `DevelopSettings.Empty`. Diagnostics, each at most once per file: every `plan.Notes` entry, and `"Camera Raw settings not applied: <comma-separated Unapplied>"` when not empty.

- [ ] **Step 1: Write the failing tests**

```csharp
// helpers: Copy(sample) copies a golden sample DNG into a fresh temp folder and returns its path;
// Sidecar(path, crsAttributes) writes <base>.xmp next to it; Dec(options, notes) builds a CPU decoder;
// Run(decoder, path) = decoder.Decode(File.OpenRead(path), new DecodeContext(path)).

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
    string p = Copy("21_orientation_1"); Sidecar(p, """crs:Exposure2012="+2.00" """);
    Assert.Equal(Run(Dec(DngDecodeOptions.Default), Copy("21_orientation_1")).Pixels, Run(Dec(DngDecodeOptions.Default), p).Pixels);
}

[GoldenFact]
public void Corrupt_sidecar_falls_back_with_one_note()
{
    string p = Copy("21_orientation_1"); File.WriteAllText(Path.ChangeExtension(p, ".xmp"), "<x:xmpmeta><rdf:RDF");
    var notes = new List<string>();
    var img = Run(Dec(new(ApplyXmpDevelop: true), notes), p);
    Assert.Equal(Run(Dec(DngDecodeOptions.Default), p).Pixels, img.Pixels);
    Assert.Single(notes); Assert.Contains(".xmp", notes[0]);
}

[GoldenFact]
public void No_xmp_at_all_renders_as_without_the_flag()
{
    string p = Copy("05_PGTM2_unsigned8"); var notes = new List<string>();
    Assert.Equal(Run(Dec(DngDecodeOptions.Default), p).Pixels, Run(Dec(new(ApplyXmpDevelop: true), notes), p).Pixels);
    Assert.Empty(notes);
}

[GoldenFact]
public void Sidecar_crop_is_applied_after_orientation_and_unapplied_settings_are_reported()
{
    string p = Copy("21_orientation_6");                      // upright size 64 x 96
    Sidecar(p, """crs:HasCrop="True" crs:CropTop="0" crs:CropLeft="0" crs:CropBottom="0.5" crs:CropRight="0.5" crs:Contrast2012="+20" """);
    var notes = new List<string>();
    var img = Run(Dec(new(ApplyXmpDevelop: true), notes), p);
    Assert.Equal((32, 48), (img.Width, img.Height));
    Assert.Equal(Run(Dec(DngDecodeOptions.Default), p).Pixels[..3], img.Pixels[..3]);   // same top-left pixel
    Assert.Contains(notes, n => n.Contains("not applied") && n.Contains("Contrast2012"));
}

[ReferenceSetTheory]                                          // user's reference set; sizes are the reference JPEGs'
[InlineData("IMG_9630-HDR.dng", 3037, 4556)]
[InlineData("IMG_0983-HDR.dng", 5061, 3374)]
public void Embedded_crop_gives_the_reference_jpeg_size(string file, int width, int height)
{
    var img = Run(Dec(new(ApplyXmpDevelop: true)), ReferenceSet.Path(file));
    Assert.InRange(img.Width, width - 1, width + 1); Assert.InRange(img.Height, height - 1, height + 1);
}

[GpuTheory, InlineData("21_orientation_6")]
public void Develop_render_on_gpu_equals_cpu_within_2_codes(string name) { /* sidecar Exposure2012=+0.75 + crop; GPU decoder vs CPU decoder, ImageDiff.Max <= 2 */ }
```

- [ ] **Step 2: Run to verify they fail** — build error (constructor overload).
- [ ] **Step 3: Implement** the decoder changes.
- [ ] **Step 4: Run to verify they pass.** If `Embedded_crop_gives_the_reference_jpeg_size` fails by more than 1 pixel, the crop-space decision in Task 3 is wrong: test the alternative (fractions of the image **before** orientation, i.e. apply `CropStep` before `OrientedImage.Rotate`), keep whichever matches both files, and update Task 3's geometry note and `Sidecar_crop_is_applied_after_orientation…` to match. Do not widen the tolerance.
- [ ] **Step 5: Run the M1 golden suite** — `dotnet test tests/Mige.Tests --filter GoldenRenderTests` → unchanged, all pass (default output did not move).
- [ ] **Step 6: Commit** — `dng: decoder applies Camera Raw exposure, look and crop from XMP or sidecar`

---

### Task 5: CLI options

**Files:**
- Create: `src/Mige.Cli/RenderOptions.cs`
- Modify: `src/Mige.Cli/Program.cs` (extract options next to `GpuOption.TryExtract`, pass `DngDecodeOptions` to `DngImageDecoder`, usage text)
- Test: `tests/Mige.Tests/Cli/RenderOptionsTests.cs`

**Interfaces:**
- Consumes: `DngDecodeOptions` (Task 3), `CameraRawDefaults.KnownSliders` (Task 2), `GpuOption` pattern (M1 Task 4).
- Produces: `internal static class RenderOptions { internal static bool TryExtract(ref string[] args, out DngDecodeOptions options, out string? error); }`

Options (all global, valid in single, batch and benchmark mode; removed from `args`):

| Option | Effect |
|---|---|
| `--xmp-develop` | `ApplyXmpDevelop = true` |
| `--exposure <stops>` | `Exposure`; invariant-culture number, leading `+` allowed, range −10…+10 |
| `--recover-highlights` | `RecoverHighlights = true` |
| `--linear-negative-exposure` | `LinearNegativeExposure = true` |
| `--set <Name>=<value>` | repeatable; adds to `Overrides` and implies `--xmp-develop`. `Name` must be in `KnownSliders` or one of `HasCrop`, `CropTop`, `CropLeft`, `CropBottom`, `CropRight`, `WhiteBalance`; value numeric except for `HasCrop` (`True`/`False`) and `WhiteBalance` |
| `--look-dir <dir>` | repeatable; must exist; `LookDirectories` = these followed by `XmpLook.DefaultSearchDirectories` |

Errors (return false, exit code 2 via the existing usage path): missing value; non-numeric or out-of-range `--exposure`; `--set` without `=`; unknown `--set` name (message lists nothing longer than `unknown setting '<name>'; see README for supported names`); non-numeric `--set` value; `--look-dir` that does not exist.

- [ ] **Step 1: Write the failing tests** — a theory of valid inputs asserting the resulting `DngDecodeOptions` and the remaining `args` (one row per option, plus all options together, plus `--set` twice for the same name: last wins), and a theory of each error above asserting `false` and a message fragment (`"--exposure requires a number"`, `"unknown setting 'Contrast'"`, `"--set expects Name=value"`, `"between -10 and 10"`, `"look directory not found"`).
- [ ] **Step 2: Run to verify they fail** — build error.
- [ ] **Step 3: Implement** `RenderOptions.TryExtract`, wire it in `Program.Main`, extend `PrintUsage`.
- [ ] **Step 4: Run to verify they pass**, then check end to end:

Run: `dotnet run --project src\Mige.Cli -- H:\git\dngSharp\tests\testdata\IMG_9630-HDR.dng <scratch>\9630.jpg --xmp-develop`
Expected: `note: Camera Raw settings not applied: …` listing at least `Sharpness`; output 3037 × 4556; exit code 0.

Run: `dotnet run --project src\Mige.Cli -- a.dng b.jpg --set Contrast=5`
Expected: `error: unknown setting 'Contrast'…`, usage, exit code 2.

- [ ] **Step 5: Commit** — `cli: --xmp-develop, --exposure, --recover-highlights, --linear-negative-exposure, --set, --look-dir`

---

### Task 6: Baseline measurement and docs

**Files:**
- Create: `docs/develop-baseline-2026-12.md`
- Modify: `README.md` (new section "Camera Raw settings": what is applied, what is reported, option table, sidecar rule), `.github/copilot-instructions.md` (the four hooks, "never silently ignore a setting", reference set location and read-only rule), `TODO.md` (tick Focus B "Prereq", "XMP model", "Develop pipeline", "CLI" and P2 exposure / recover-highlights / linear-negative-exposure; point the rest at the roadmap)

- [ ] **Step 1: Measure.** Convert the reference set twice to a scratch folder as PNG, once plain and once with `--xmp-develop` (`mige "H:\git\dngSharp\tests\testdata\*.dng" <scratch>\plain --format png`, then again with the flag into `<scratch>\develop`). For each file with a reference JPEG whose size matches within 1 pixel, compute mean absolute difference in 8-bit codes with `ImageDiff.Compare` (a throwaway test or script; M3 builds the proper ΔE harness).
- [ ] **Step 2: Record** in `docs/develop-baseline-2026-12.md`: number of files compared; number skipped for a size mismatch (and why, if a pattern shows); mean difference plain vs develop for (a) the files with no tone sliders and (b) the files with tone sliders; the five worst files in each group. This is the number M4 must beat.
- [ ] **Step 3: Docs** as listed above.
- [ ] **Step 4: Verify.** `dotnet build Mige.slnx` → 0 warnings; `dotnet test Mige.slnx` → all pass.
- [ ] **Step 5: Commit** — `docs: Camera Raw develop options and baseline measurement`
