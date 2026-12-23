# M3 Reference set and fitting harness Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A `tools/DevelopFit` console tool that renders a folder of DNG + Camera Raw JPEG pairs with `--xmp-develop`, reports mean and p99 ΔE2000 per file and per slider group, and sweeps or fits the tunable coefficients that M4–M9's sliders read.

**Architecture:** The decoder's develop path becomes a small public API (`DngDevelop.Prepare` / `DngDevelop.Render`) that both `DngImageDecoder` and the tool call, so the tool can prepare a file once and render it many times. Slider coefficients live in one named, defaulted registry (`DevelopTuning`) that `DngDecodeOptions` carries; with no tuning given, every slider uses its built-in defaults, so the CLI never changes. Fitting runs on downscaled "proxy" negatives held in memory; final numbers are always full size.

**Tech Stack:** .NET 10, dngSharp 0.2.2 (`DngRenderer`, `PreparedNegative.WithStage3`), SkiaSharp 4.148.0 (JPEG decode), xUnit.

**Spec:** `docs/superpowers/plans/2026-12-21-roadmap.md` (row M3, "Reference set"), `TODO.md` Focus B "Reference set and fitting harness", `docs/develop-baseline-2026-12.md` (the method this replaces).

## Global Constraints

- Default output must not change: without `--xmp-develop` or a render flag, every M1 golden test passes unchanged, and with `--xmp-develop` but no tuning the output is byte-identical to before this milestone.
- Never modify or write into `H:\git\dngSharp` (including `tests\testdata`), and never run git there. Tool output goes to the `--out` folder, which must not be inside the set folder.
- `Mige.Core` stays format-agnostic.
- `IsAotCompatible`: the tool references ILGPU (`Mige.Codecs.Dng.Gpu`), so `PublishAot=false`.
- `dotnet build Mige.slnx`: 0 warnings. `dotnet test Mige.slnx`: all pass. New projects get a `<Project Path=.../>` in `Mige.slnx`.
- Metric names are fixed: `MeanDeltaE` (mean CIEDE2000 over pixels), `P99DeltaE` (99th percentile), `MeanAbs` (mean absolute 8-bit code difference over pixels and channels, the M2 baseline metric), `DetailRatio` (render ÷ reference Laplacian energy on luminance).
- Commit trailer on every commit: `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never push.

## Review Focus

- A reference JPEG one pixel larger or smaller than the render (rounding of the crop): compared on the overlap, as the M2 baseline did; larger mismatches (Super Resolution exports at 2×) are `Skipped` with the reason, never a crash.
- A DNG with no reference JPEG, or a JPEG with no DNG: listed in `summary.md` under "not compared", not an error.
- A file that fails to decode (corrupt, unsupported): one row with `Status=Failed` and the message; the run continues and exits 0 unless `--strict`.
- Ctrl+C during a long run: `results.csv` written so far stays valid (one flushed row per file).
- An unknown `--tune`/`--sweep`/`--fit` name: usage error listing the known names, exit 2, before any rendering.

---

## File Structure

- `src/Mige.Codecs.Dng/DngDevelop.cs` — public `Prepare` / `Render`; the decoder's develop path moved here.
- `src/Mige.Codecs.Dng/Develop/DevelopTuning.cs` — the coefficient registry.
- `src/Mige.Codecs.Dng/Develop/DngDecodeOptions.cs` — gains `Tuning`.
- `src/Mige.Codecs.Dng/DngImageDecoder.cs` — calls `DngDevelop`.
- `tools/DevelopFit/DevelopFit.csproj`, `Program.cs` — CLI.
- `tools/DevelopFit/ColorMetrics.cs` — sRGB → Lab, CIEDE2000, image comparison.
- `tools/DevelopFit/ReferenceSet.cs` — pairs, groups, exclusions.
- `tools/DevelopFit/ProxyNegative.cs` — downscaled negatives for fitting.
- `tools/DevelopFit/Runner.cs` — run, sweep, fit; CSV and summary writers.
- `tests/Mige.Tests/DevelopFit/*` — tests (the test project references the tool project).
- `docs/develop-fit.md` — how to run it; `docs/develop-baseline-2026-12.md` gains the M3 ΔE baseline.

### Task 1: `DngDevelop` — prepare once, render many

**Files:**
- Create: `src/Mige.Codecs.Dng/DngDevelop.cs`
- Modify: `src/Mige.Codecs.Dng/DngImageDecoder.cs`
- Test: `tests/Mige.Tests/Develop/DngDevelopTests.cs`

**Interfaces:**
- Consumes: `DevelopRenderer.Plan(PreparedNegative, DevelopSettings, DngDecodeOptions) -> DevelopPlan`; the decoder's existing render-with-GPU-fallback, orientation and post-step code.
- Produces:
  - `public static PreparedNegative DngDevelop.Prepare(Stream dng)` — container parse + `DngRenderer.Prepare` with the decoder's codec registry. Throws `MigeConversionException` as the decoder does.
  - `public static DecodedImage DngDevelop.Render(PreparedNegative negative, DevelopSettings settings, DngDecodeOptions options, IRenderBackend? backend, Action<string> note)` — plan, render (GPU when `backend` accepts, else CPU, with the decoder's fallback note), orientation, post steps, and the plan's notes, in that order. `note` receives unprefixed text; the decoder adds the file prefix.
  - `DngImageDecoder.Decode(Stream, DecodeContext)` keeps its signature and behaviour, and is now settings-reading + `Prepare` + `Render`.

- [ ] **Step 1: Write the failing tests**

```csharp
[GoldenTheory]
[InlineData("21_orientation_6")]
[InlineData("16_synthetic_rgbtables_background")]
public void Render_equals_the_decoder(string sample)
{
    var options = new DngDecodeOptions(ApplyXmpDevelop: true, LookDirectories: []);
    var viaDecoder = DecodeWith(new DngImageDecoder(null, _ => { }, options), sample);
    using var s = File.OpenRead(GoldenData.SamplePath(sample));
    var n = DngDevelop.Prepare(s);
    var viaApi = DngDevelop.Render(n, DevelopSettings.Parse(n.Xmp.Span), options, null, _ => { });
    Assert.Equal(viaDecoder.Width, viaApi.Width);
    Assert.Equal(viaDecoder.Pixels, viaApi.Pixels);
}

[GoldenFact]
public void One_prepared_negative_renders_twice_identically() { /* Render twice from the same n; pixels equal; n.Stage3 unchanged */ }
```

- [ ] **Step 2: Run them to verify they fail** — `dotnet test tests/Mige.Tests --filter DngDevelopTests` → FAIL (`DngDevelop` not defined).
- [ ] **Step 3: Move the code.** Move, don't copy: after this step `DngImageDecoder` holds only source selection (sidecar > embedded, overrides), the note prefix/dedup and the calls. Keep `IsUnreadableFile`/`ToConversionException` where they are and call them from `Prepare`.
- [ ] **Step 4: Run the full suite** — `dotnet test Mige.slnx` → all pass (the golden suite pins "no change").
- [ ] **Step 5: Commit** — `dng: DngDevelop.Prepare/Render, the decoder's develop path as an API`.

### Task 2: `DevelopTuning` — named coefficients with defaults

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/DevelopTuning.cs`
- Modify: `src/Mige.Codecs.Dng/Develop/DngDecodeOptions.cs`
- Test: `tests/Mige.Tests/Develop/DevelopTuningTests.cs`

**Interfaces:**
- Produces:
  - `public sealed record TuningParameter(string Name, double Default, double Min, double Max, string Description)`.
  - `public sealed class DevelopTuning` with `public static IReadOnlyList<TuningParameter> Known`, `public static DevelopTuning Defaults`, `public double this[string name]` (the set value, else the default; throws `KeyNotFoundException` for a name not in `Known`), `public DevelopTuning With(string name, double value)` (throws `ArgumentOutOfRangeException` outside `[Min, Max]`, `KeyNotFoundException` for an unknown name), `public IReadOnlyDictionary<string,double> Overrides`.
  - `Known` is one static list in `DevelopTuning.cs` that later milestones extend in place (M4 adds `Tone.*`, M5 `Color.*`, …). Names are `<Family>.<Coefficient>`, PascalCase both sides.
  - `DngDecodeOptions` gains `DevelopTuning? Tuning = null`; null means `DevelopTuning.Defaults`.
- M3 adds one parameter so the mechanism is exercised: `new("Fit.Probe", 0, -1, 1, "No effect. Lets the harness test sweeps and fits.")`. M4 removes it when it adds real ones.

- [ ] **Step 1: Write the failing tests** — `Defaults_return_each_default`, `With_overrides_one_value_and_keeps_the_rest`, `Unknown_names_throw` (`Assert.Throws<KeyNotFoundException>(() => DevelopTuning.Defaults["Nope.X"])`), `Out_of_range_throws`, `Names_are_unique_and_family_dot_name` (regex `^[A-Z][A-Za-z0-9]*\.[A-Z][A-Za-z0-9]*$` on every `Known` name).
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.** Immutable; `With` returns a new instance.
- [ ] **Step 4: Run to verify they pass**, then `dotnet test Mige.slnx`.
- [ ] **Step 5: Commit** — `dng: DevelopTuning, named slider coefficients with defaults`.

### Task 3: The tool project and colour metrics

**Files:**
- Create: `tools/DevelopFit/DevelopFit.csproj`, `tools/DevelopFit/ColorMetrics.cs`, `tools/DevelopFit/Program.cs` (stub returning 0)
- Modify: `Mige.slnx` (a `/tools/` folder with the project), `tests/Mige.Tests/Mige.Tests.csproj` (ProjectReference to the tool)
- Test: `tests/Mige.Tests/DevelopFit/ColorMetricsTests.cs`

**Interfaces:**
- Produces:
  - `public readonly record struct Lab(double L, double A, double B)`.
  - `public static Lab ColorMetrics.SrgbToLab(byte r, byte g, byte b)` — sRGB (IEC 61966-2-1) → linear → XYZ (D65) → CIELAB with the D65 white (0.95047, 1.0, 1.08883). Use a 256-entry linearisation table.
  - `public static double ColorMetrics.DeltaE2000(Lab x, Lab y)` — CIEDE2000 with kL = kC = kH = 1.
  - `public sealed record ImageComparison(string Status, double MeanDeltaE, double P99DeltaE, double MeanAbs, double DetailRatio, int Width, int Height, string? Reason)`; `Status` is `"Compared"` or `"Skipped"`.
  - `public static ImageComparison ColorMetrics.Compare(DecodedImage render, DecodedImage reference)` — sizes equal or within 1 px per axis: compare the top-left overlap; otherwise `Skipped` with reason `"size WxH vs WxH"`. P99 from a 1000-bin histogram over [0, 100] ΔE (values above 100 go in the last bin). `DetailRatio` = Σ(Laplacian of Y)² over the overlap for render ÷ the same for reference, Y = 0.2126R + 0.7152G + 0.0722B on 8-bit values, 4-neighbour Laplacian, borders excluded; NaN when the reference sum is 0.
  - `public static DecodedImage ColorMetrics.LoadJpeg(string path, out string colorSpace)` — SkiaSharp decode to RGB24; `colorSpace` is `"sRGB"` when the image has no ICC profile or an sRGB one, else the profile's description (reported, not converted).
- The csproj: `OutputType Exe`, `RootNamespace Mige.DevelopFit`, `AssemblyName DevelopFit`, `PublishAot false`, references `Mige.Codecs.Dng`, `Mige.Codecs.Dng.Gpu`, `Mige.Codecs.Common` (SkiaSharp). `InternalsVisibleTo Mige.Tests` is not needed: everything tested is public.

- [ ] **Step 1: Write the failing tests** (Sharma, Wu & Dalal 2005 test data, pairs 1, 17 and 25):

```csharp
[Theory]
[InlineData(50.0000, 2.6772, -79.7751, 50.0000, 0.0000, -82.7485, 2.0425)]
[InlineData(50.0000, 2.5000, 0.0000, 73.0000, 25.0000, -18.0000, 27.1492)]
[InlineData(60.2574, -34.0099, 36.2677, 60.4626, -34.1751, 39.4387, 1.2644)]
public void DeltaE2000_matches_the_published_pairs(double l1, double a1, double b1, double l2, double a2, double b2, double expected) =>
    Assert.Equal(expected, ColorMetrics.DeltaE2000(new(l1, a1, b1), new(l2, a2, b2)), 4);

[Fact] public void White_is_L100_and_black_L0() { /* SrgbToLab(255,255,255).L within 0.01 of 100, a,b within 0.01 of 0; black L 0 */ }
[Fact] public void Identical_images_compare_to_zero() { /* MeanDeltaE 0, P99 0, MeanAbs 0, DetailRatio 1 on a random 64×48 image */ }
[Fact] public void One_pixel_size_difference_compares_the_overlap() { /* 64×48 vs 65×48 → Compared, Width 64 */ }
[Fact] public void Two_pixel_size_difference_is_skipped() { /* 64×48 vs 66×48 → Skipped, Reason "size 64x48 vs 66x48" */ }
[Fact] public void A_blurred_render_has_a_detail_ratio_below_one() { /* 3×3 box-blurred copy of a noise image → DetailRatio < 0.5 */ }
```

- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement**, parallelising `Compare` by rows (`Parallel.For`) with per-thread histograms.
- [ ] **Step 4: Run to verify they pass**; `dotnet build Mige.slnx` 0 warnings.
- [ ] **Step 5: Commit** — `tools: DevelopFit project, sRGB Lab and CIEDE2000 metrics`.

### Task 4: Reference set scan, groups and exclusions

**Files:**
- Create: `tools/DevelopFit/ReferenceSet.cs`
- Test: `tests/Mige.Tests/DevelopFit/ReferenceSetScanTests.cs`

**Interfaces:**
- Consumes: `DevelopSettings.Parse`, `CameraRawDefaults.IsActive`, `CameraRawDefaults.KnownSliders`, `CameraRawDefaults.OtherChecks`, `XmpSidecar.TryRead`.
- Produces:
  - `public sealed record ReferenceCase(string Name, string DngPath, string? JpegPath, string Group, string? ExcludeReason)`.
  - `public static IReadOnlyList<ReferenceCase> ReferenceSet.Scan(string folder, string? fileGlob = null)` — every `*.dng` in `folder` (not recursive), ordinal by name. `JpegPath` is `<name>.jpg` when it exists; files named `*.cpu.test.jpg` / `*.gpu.test.jpg` are never references. Settings come from the sidecar if present, else the embedded XMP (the decoder's order); reading the embedded XMP must not prepare the negative (read the XMP tag only: `DngContainer` + the XMP IFD entry).
  - `public static readonly IReadOnlyList<string> ReferenceSet.GroupNames = ["Exposure2012", "Contrast2012", "Highlights2012", "Shadows2012", "Whites2012", "Blacks2012", "Vibrance", "Saturation", "Temperature", "Tint"]`.
  - `Group` = the `GroupNames` that are active (`IsActive`), joined with `+` in that order, plus `+Look` when `crs:Look` is present; `"none"` when there are none.
  - `ExcludeReason` = `"local adjustments: <names>"` when any of `MaskGroupBasedCorrections`, `GradientBasedCorrections`, `CircularGradientBasedCorrections`, `PaintBasedCorrections`, `RetouchAreas`, `PointColors`, `LensBlur` is active; else null. Excluded cases are rendered and listed but left out of every aggregate and every fit.
  - `public static IReadOnlyList<string> ReferenceSet.Orphans(string folder)` — `*.jpg` (not test JPEGs) with no matching DNG.

- [ ] **Step 1: Write the failing tests** — on a temp folder built from copies of golden samples with crafted sidecars: `Pairs_and_orphans_are_found`, `Test_jpegs_are_not_references`, `Group_names_follow_the_fixed_order` (a sidecar with Shadows2012=+20, Exposure2012=+1, crs:Look → `"Exposure2012+Shadows2012+Look"`), `No_sliders_is_group_none`, `Masks_exclude_the_case`, `Sidecar_beats_embedded_for_grouping`. Plus `[ReferenceSetFact] Reference_set_scans_in_under_ten_seconds` asserting 266 cases, 248 with a JPEG, and no exception.
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass.**
- [ ] **Step 5: Commit** — `tools: DevelopFit reference set scan, slider groups, exclusions`.

### Task 5: Proxy negatives

**Files:**
- Create: `tools/DevelopFit/ProxyNegative.cs`
- Test: `tests/Mige.Tests/DevelopFit/ProxyNegativeTests.cs`

**Interfaces:**
- Produces: `public static PreparedNegative ProxyNegative.Downscale(PreparedNegative n, int factor)` — box-average `n.Stage3` by `factor` (1 returns `n`) into a new Float32 `SimpleImage` with bounds `(0, 0, H/factor, W/factor)` (integer division, the remainder dropped), via `n.WithStage3`. `public static DecodedImage ProxyNegative.DownscaleReference(DecodedImage jpeg, int factor)` — the same box average on 8-bit RGB, rounding half up.
- Constraint: a negative with a gain map (`n.Profile?.GainMap` or a gain-table source other than none) is downscaled anyway; its row gets `Proxy=approx` in the CSV. Crop fractions and orientation need no change (they are relative).

- [ ] **Step 1: Write the failing tests** — `Factor_one_is_the_same_negative`, `Proxy_render_matches_the_downscaled_full_render` (golden sample `21_orientation_1`, factor 4: `ColorMetrics.Compare(Render(proxy), DownscaleReference(Render(full), 4)).MeanDeltaE < 1.0`), `Odd_sizes_drop_the_remainder` (a 9×7 Stage3, factor 2 → 4×3).
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement** (parallel over rows; respect a non-zero `Bounds.T/L` of the source).
- [ ] **Step 4: Run to verify they pass.**
- [ ] **Step 5: Commit** — `tools: DevelopFit proxy negatives for fitting`.

### Task 6: Runner — run, sweep, fit, reports

**Files:**
- Create: `tools/DevelopFit/Runner.cs`; Modify: `tools/DevelopFit/Program.cs`
- Test: `tests/Mige.Tests/DevelopFit/RunnerTests.cs`

**Interfaces:**
- Consumes: Tasks 1–5.
- Produces the CLI:

```
DevelopFit <set-folder> --out <folder> [--files <glob>] [--limit N] [--group <name>]
           [--gpu auto|on|off] [--tune Name=value]... [--look-dir <dir>]...
           [--sweep Name=from:to:step] [--fit Name[,Name...] [--iterations N] [--proxy F]]
           [--save-renders] [--strict]
```

  - Plain run (no `--sweep`/`--fit`): full size, one row per case.
  - `--sweep`: for each value, render the selected cases (proxy factor `--proxy`, default 4) and aggregate; `--fit`: coordinate descent over the named parameters, each by golden-section search on `[Min, Max]` to a tolerance of 1% of the range, `--iterations` passes (default 2), objective = mean of `MeanDeltaE` over the selected, non-excluded, compared cases. Prepared proxies are held in memory for the whole sweep/fit (refuse with a usage error when the estimate `Σ W×H×3×4 / F²` exceeds 8 GB; suggest `--limit` or a larger `--proxy`). After a fit, one full-size plain run with the fitted values.
  - `--limit N` selects N cases spread evenly over the ordinal list within each group (deterministic).
  - Output (all UTF-8, invariant culture):
    - `results.csv` — header `Name,Group,Status,MeanDeltaE,P99DeltaE,MeanAbs,DetailRatio,Width,Height,Hdr,RefColorSpace,Proxy,Tuning,Reason`; `Hdr` is `DngRenderer.IsHdrOutput(n, plan.Settings)`; `Tuning` is `Name=value;...` of the overrides or empty; flushed after each row.
    - `summary.md` — the command line, code commit (`git rev-parse --short HEAD` if available, else "unknown"), date, then a table per group and "all": files, mean `MeanDeltaE`, mean `P99DeltaE`, mean `MeanAbs`, mean `DetailRatio`; then "Skipped", "Failed", "Excluded" and "Not compared (no reference / orphan JPEG)" lists.
    - `sweep-<Name>.csv` — `Value,Files,MeanDeltaE,P99DeltaE,MeanAbs,DetailRatio`.
    - `fit.md` — each pass's values and objective, and the final `--tune` line to reproduce.
    - `--save-renders` writes `<out>/renders/<name>.png`.
  - Exit codes: 0 done (failures listed), 1 any `Failed` row with `--strict`, 2 usage error.
- Tests use a temp set of three copied golden samples, using each sample's own plain render (no develop) as its "reference JPEG" (written as quality-100 JPEG by `Mige.Codecs.Common`), so the expected errors are small and known.

- [ ] **Step 1: Write the failing tests** — `Plain_run_writes_one_row_per_case_and_a_summary`, `Unknown_tune_name_is_a_usage_error` (exit 2, message lists `Fit.Probe`), `Failed_file_is_a_row_not_a_crash` (a truncated copy), `Sweep_writes_one_row_per_value` (`--sweep Fit.Probe=-1:1:0.5` → 5 rows), `Fit_reports_a_reproducible_tune_line` (`--fit Fit.Probe`: `fit.md` contains `--tune Fit.Probe=`), `Limit_is_deterministic`, `Out_inside_set_is_refused`.
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.** Render cases sequentially (the GPU backend serialises anyway); within a case the render and compare already run in parallel.
- [ ] **Step 4: Run to verify they pass**; `dotnet test Mige.slnx`.
- [ ] **Step 5: Commit** — `tools: DevelopFit run, sweep and fit with CSV and markdown reports`.

### Task 7: Baseline and docs

**Files:**
- Create: `docs/develop-fit.md`
- Modify: `docs/develop-baseline-2026-12.md`, `README.md` (one "Tools" line), `.github/copilot-instructions.md` (Camera Raw develop section: the harness, `DevelopTuning`, and "a new slider's coefficients go in `DevelopTuning.Known` and are fitted with DevelopFit"), `TODO.md` (tick the harness item), `docs/superpowers/plans/2026-12-21-roadmap.md` (M3 plan file).

- [ ] **Step 1: Run the baseline** — Release build, then
  `tools\DevelopFit\bin\Release\net10.0\DevelopFit.exe H:\git\dngSharp\tests\testdata --out <scratch>\m3-baseline --gpu auto`
  Expected: exit 0; 266 rows; Compared ≈ 247, Skipped 1 (`IMG_0931-HDR-Enhanced-SR`), no reference 18.
- [ ] **Step 2: Record it** — add an "M3: ΔE2000 baseline" section to `docs/develop-baseline-2026-12.md`: the command, commit, per-group table copied from `summary.md` (the five largest groups and "all"), the count of `Hdr=True` rows, and any `RefColorSpace` other than sRGB. Check that "all" `MeanAbs` is within 0.5 of the M2 figure 22.81; if not, say why in the doc (expected cause: none; investigate before going on).
- [ ] **Step 3: Write `docs/develop-fit.md`** — purpose, the CLI with one example each for run, sweep and fit, the output files, the proxy caveat, the memory limit, and "fitted values become the `Default` in `DevelopTuning.Known`; the fit's `fit.md` goes into the commit message".
- [ ] **Step 4: `dotnet build Mige.slnx` and `dotnet test Mige.slnx`.**
- [ ] **Step 5: Commit** — `docs: DevelopFit usage and the M3 ΔE baseline`.
