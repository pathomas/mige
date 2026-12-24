# M10 Review Clean-up Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Close the items that the M1–M9 reviews left open and that need no new Camera Raw exports: the "never silently ignore" gaps, missing tests, code and docs tidy-up, DevelopFit hygiene, and a refit of local Highlights/Shadows with a wider radius.

**Architecture:** No new pipeline stage. Clamp notes and report rules go through `DevelopRenderer.Plan` (the one place the applied set is built); a shared slider reader replaces two copies; tests are added beside the code they pin. The only task that may change rendered output is Task 7, and only if its fit is accepted.

**Tech Stack:** .NET 10, xUnit (`tests/Mige.Tests`), `tools/DevelopFit`.

**Spec:** `TODO.md`, section "Deferred from the milestone reviews (M1–M9)", and `.github/copilot-instructions.md` ("Camera Raw develop", "Never silently ignore a setting").

## Global Constraints

- Default output must not change: M1 golden tests pass unchanged, and with `--xmp-develop` every reference file renders byte-identically to main `340c38b` (Tasks 1–6). Task 7 may change tone files only if its acceptance rule passes.
- Never silently ignore a setting: a present, non-default setting that is not applied is noted; a clamped value is noted as `<Name> <value> clamped to <limit>` (the wording of `DetailSettings.Clamp`).
- Coefficients live only in `DevelopTuning.Known`; a fitted value becomes the parameter's `Default` and the fit's `fit.md` goes into the commit message.
- `H:\git\dngSharp` (including `tests\testdata`) is read only: never write there, never run git there. DevelopFit output goes to `<scratch>`.
- `dotnet build Mige.slnx`: 0 warnings. `$env:MIGE_GOLDEN_REQUIRED='1'; dotnet test Mige.slnx`: all pass, none skipped, including `CameraRawClosureTests`.
- The README `--set` list stays in sync with `CameraRawDefaults.KnownSliders` and `CameraRawSet.cs`.
- Each task ticks or removes its own items in `TODO.md` in the same commit.
- Commit trailer: `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never push.

## Review Focus

- A file whose XMP holds an out-of-range tone value (e.g. `Contrast2012="150"` from another tool) renders clamped with exactly one clamp note, not one per read (Task 1 test `Out_of_range_tone_value_is_noted_once`).
- A non-numeric tone value (`Contrast2012="abc"`) keeps today's behaviour (read as 0) and gets no clamp note and no exception (Task 1 test `Non_numeric_tone_value_gets_no_clamp_note`).
- `--set Saturation=150` is a usage error worded like the M9 ranges, not a silent clamp (Task 1 test in `RenderOptionsTests`).
- The vignette's sRGB encoder gives 0 for NaN, negative and 0 input, and 255 for 1 and above (Task 3 test `Encode_handles_the_ends`).
- A DevelopFit `--exclude-name` that removes every case stops with a usage error, not an empty fit (Task 6 test `Exclude_name_that_leaves_no_case_is_a_usage_error`).

---

### Task 1: Shared slider reader; clamp notes and `--set` ranges for tone and colour sliders

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/DevelopSliders.cs`
- Modify: `src/Mige.Codecs.Dng/Develop/Tone/ToneSliders.cs` (drop `Slider`, call `DevelopSliders.Unit`), `src/Mige.Codecs.Dng/Develop/Color/ColorSliders.cs` (same), `src/Mige.Codecs.Dng/Develop/Local/LocalToneStep.cs` (line 45 calls `ToneSliders.Slider`), `src/Mige.Codecs.Dng/Develop/DevelopRenderer.cs`, `src/Mige.Codecs.Dng/Develop/CameraRawSet.cs`, `README.md`
- Test: `tests/Mige.Tests/Develop/DevelopSlidersTests.cs` (new), `tests/Mige.Tests/Develop/Tone/ToneDevelopTests.cs`, `tests/Mige.Tests/Cli/RenderOptionsTests.cs`

**Interfaces:**
- Produces: `internal static class DevelopSliders` with `internal static double Unit(DevelopSettings s, string name)` (the value / 100, clamped to [-1, 1]; 0 when absent or not a number, as today) and `internal static void NoteClamped(DevelopSettings s, IEnumerable<string> names, Action<string> note)` (for each name whose value is a number outside [-100, 100], one note `"<name> <value:G> clamped to <±100>"`, invariant culture).
- `CameraRawSet.TryGetRange` gains (-100, 100) for `Contrast2012`, `Highlights2012`, `Shadows2012`, `Whites2012`, `Blacks2012`, `Saturation`, `Vibrance`.

- [ ] **Step 1: Write the failing tests**

`DevelopSlidersTests`: `Unit_clamps_to_one` (`Contrast2012="250"` → 1.0; `"-250"` → -1.0; absent → 0; `"abc"` → 0); `NoteClamped_names_value_and_limit` (`Shadows2012="150"` → exactly one note `"Shadows2012 150 clamped to 100"`; `"-120"` → `"Shadows2012 -120 clamped to -100"`; `"80"` → no note).

`ToneDevelopTests`: `Out_of_range_tone_value_is_noted_once` (Plan with `Contrast2012="150"` and a camera profile: `plan.Notes` contains `"Contrast2012 150 clamped to 100"` exactly once, and the curve equals the one for `"100"`); `Non_numeric_tone_value_gets_no_clamp_note` (`"abc"`: no note containing `"clamped"`, no exception); `Clamp_note_is_not_given_when_tone_is_declined` (HDR or no-profile fixture with `Contrast2012="150"`: the "tone sliders not applied" note, no clamp note).

`RenderOptionsTests`: `--set Saturation=150` and `--set Contrast2012=-101` fail with `"--set <name> expects a number from -100 to 100, got '<value>'"`; `--set Vibrance=100` is accepted.

- [ ] **Step 2: Run them to verify they fail**

Run: `dotnet test Mige.slnx --filter "FullyQualifiedName~DevelopSliders|FullyQualifiedName~ToneDevelopTests|FullyQualifiedName~RenderOptionsTests"`
Expected: FAIL (`DevelopSliders` does not exist; no clamp note; `--set Saturation=150` accepted).

- [ ] **Step 3: Implement**

`ToneSliders` and `ColorSliders` read through `DevelopSliders.Unit`. In `Plan`, after the tone and colour branches, call `DevelopSliders.NoteClamped(settings, ToneSliders.Names.Concat(ColorSliders.Names).Where(applied.Contains), notes.Add)`, so a declined slider gets only its declined note. Add the seven ranges to `CameraRawSet.BuildRanges` and update the README `--set` paragraph that lists the range-checked names.

- [ ] **Step 4: Run the tests and the full suite**

Run: `$env:MIGE_GOLDEN_REQUIRED='1'; dotnet test Mige.slnx`
Expected: all pass, including `CameraRawClosureTests` (no reference file is out of range).

- [ ] **Step 5: Commit** — `dng: shared slider reader; out-of-range tone and colour values are noted`, ticking the TODO item "Out-of-range tone values ...".

### Task 2: Report rules — detail modifiers, colour-grade hues, Temperature under an implied Custom

**Files:**
- Modify: `src/Mige.Codecs.Dng/Develop/DevelopRenderer.cs`, `src/Mige.Codecs.Dng/Develop/CameraRawDefaults.cs`
- Test: `tests/Mige.Tests/Develop/Detail/DetailDevelopTests.cs`, `tests/Mige.Tests/Develop/Color/ColorGradeStepTests.cs` (or `EffectsDevelopTests.cs`, beside the existing colour-grade plan tests), `tests/Mige.Tests/Develop/Balance/WhiteBalanceDevelopTests.cs`

**Interfaces:**
- Produces: `internal static bool CameraRawDefaults.IsHueWithoutSaturation(DevelopSettings s, string name)` — true when `name` is a key of the existing `HueSaturation` map and its saturation is not active in `s`.
- The applied set starts with `Sharpness`, `ColorNoiseReduction`, `Exposure2012` and `CameraProfile` only. `SharpenRadius`, `SharpenDetail`, `SharpenEdgeMasking` join it when the sharpening step is created; `ColorNoiseReductionDetail`, `ColorNoiseReductionSmoothness` when the colour noise step is created. `DetailNames` stays in `AppliedElsewhere`, so the catch-all is unchanged.

- [ ] **Step 1: Write the failing tests**

- `Set_SharpenRadius_without_sharpening_is_reported`: settings `Sharpness="0"`, overrides `SharpenRadius=2` → `plan.Unapplied` contains `"SharpenRadius"`.
- `Set_SharpenRadius_with_sharpening_is_applied`: `Sharpness="40"`, overrides `SharpenRadius=2` → not in `Unapplied`.
- `File_SharpenRadius_without_sharpening_is_not_reported`: `Sharpness="0"`, `SharpenRadius="2"` in the file, no overrides → not in `Unapplied`.
- `Set_ColorNoiseReductionDetail_without_the_step_is_reported`: `ColorNoiseReduction="0"`, overrides `ColorNoiseReductionDetail=80` → in `Unapplied`.
- `Set_hue_on_a_zero_saturation_wheel_is_not_reported` (theory over two cases: no other wheel active; the midtone wheel active so a step exists): overrides `ColorGradeShadowHue=40` with shadow saturation 0 → not in `Unapplied` in either case.
- `Stored_text_temperature_under_an_implied_Custom_is_reported`: file `WhiteBalance="As Shot"`, `Temperature="warm"`, overrides `Tint=10` → `Unapplied` contains both `"Temperature"` and `"Tint"`. If this one already passes, keep it as a regression test and say so in the report (the TODO item is then closed by the test).

- [ ] **Step 2: Run them to verify they fail**

Run: `dotnet test Mige.slnx --filter "FullyQualifiedName~DetailDevelopTests|FullyQualifiedName~ColorGrade|FullyQualifiedName~WhiteBalanceDevelopTests"`
Expected: the sharpen/CNR "reported" tests and the hue test FAIL.

- [ ] **Step 3: Implement**

Move the five modifier names out of the applied set's start and add them where each step is created. In `Unapplied`'s `Overridden`, a name for which `IsHueWithoutSaturation(settings, name)` holds does nothing and is not listed. If the Temperature test failed, add the stored non-numeric `Temperature`/`Tint` to `balanceMissed` under an implied Custom.

- [ ] **Step 4: Run the full suite**

Run: `$env:MIGE_GOLDEN_REQUIRED='1'; dotnet test Mige.slnx`
Expected: all pass, including `CameraRawClosureTests`.

- [ ] **Step 5: Commit** — `dng: report --set detail modifiers without their step; a hue on a grey wheel does nothing`. In `TODO.md` tick the four items, and close the two that need no code with their reason: `--set ConvertToGrayscale=True` on a B&W look uses the file's `GrayMixer*` first, then the look's, as Camera Raw stores a look's mixer in the look; grayscale marking the HSL names applied for a non-numeric override cannot happen, because `--set` rejects non-numbers.

### Task 3: Vignette encoder checks its own thresholds

**Files:**
- Modify: `src/Mige.Codecs.Dng/Develop/Effects/VignetteStep.cs`
- Test: `tests/Mige.Tests/Develop/Effects/VignetteStepTests.cs`

**Interfaces:**
- `VignetteStep.EncodeThresholds` becomes `float[]?`: null when the built table fails its check, and `Encode` then returns `EncodeDirect`.

- [ ] **Step 1: Write the failing tests**

- `Encode_matches_EncodeDirect_on_a_dense_sample`: for 2²⁰ evenly spaced floats in [0, 1], plus each threshold and the floats one ulp each side of it, `Encode(f) == EncodeDirect(f)`.
- `Thresholds_pass_their_check`: `EncodeThresholds` is not null on this machine.
- `Encode_handles_the_ends`: `Encode(double.NaN) == 0`, `Encode(-1) == 0`, `Encode(0) == 0`, `Encode(1) == 255`, `Encode(2) == 255`.

- [ ] **Step 2: Run them** — Run: `dotnet test Mige.slnx --filter FullyQualifiedName~VignetteStepTests`. Expected: `Thresholds_pass_their_check` does not compile (no nullable table yet); fix the NaN case if it fails.

- [ ] **Step 3: Implement** — after building, check every k = 1..255: `EncodeDirect(t[k-1]) == k` and `EncodeDirect(MathF.BitDecrement(t[k-1])) == k - 1`; on any failure the table is null. Output is unchanged where the check passes.

- [ ] **Step 4: Run the full suite** — Expected: all pass.

- [ ] **Step 5: Commit** — `dng: the vignette encoder falls back to the direct encoding if its thresholds fail a check`; tick the TODO item.

### Task 4: Missing tests

Test-only, except where a test exposes a bug: then fix it in the same commit and say so in the report.

**Files (tests only):** `tests/Mige.Tests/Support/ReferenceImage.cs` and a new `tests/Mige.Tests/Support/ReferenceImageTests.cs`; `Develop/XmpSidecarTests.cs`, `Develop/DevelopSettingsTests.cs`, `Develop/DevelopDecodeTests.cs`; `Cli/RenderOptionsTests.cs`; `Develop/Tone/ToneSlidersTests.cs`, `Develop/CameraRawClosureTests.cs`, `Develop/Tone/ToneDevelopTests.cs`; `Develop/Color/LookTableBuilderTests.cs`, `LookAmountTests.cs`, `ColorDevelopTests.cs`, `HslDevelopTests.cs`; `Support/GpuTheoryAttribute.cs`; `Develop/Balance/WhiteBalanceGainsTests.cs`, `WhiteBalanceResolverTests.cs`; `Develop/Tone/ToneCurvePanelTests.cs`; `Develop/Color/GrayscaleMixTests.cs`, `Develop/Local/LocalToneStepTests.cs`, `Develop/Post/PostStepContractTests.cs`.

- [ ] **Step 1: Golden support**
  - `ReferenceImageTests`: write a small 8-bit RGB TIFF in memory (SkiaSharp or bytes) and read it back exactly. A planar file, a 16-bit file, a float `SAMPLEFORMAT` file and a tiled file each throw `NotSupportedException` naming the problem. Add the float and tiled rejections to `ReferenceImage` if they are missing.
  - The corruption test's failure message names the case index.

- [ ] **Step 2: XMP and options**
  - `DevelopDecodeTests`: `Unreadable_sidecar_falls_back_to_embedded_with_a_note`; `Malformed_embedded_xmp_is_a_note_not_a_failure`; `Overrides_without_xmp_develop_change_nothing` (output equals the plain render).
  - `DevelopSettingsTests`: `Several_descriptions_are_merged` (two top-level `rdf:Description` elements with different `crs:` names → both read).
  - `RenderOptionsTests`: `--exposure NaN` and `--exposure Infinity` are usage errors.

- [ ] **Step 3: Tone**
  - `ToneDevelopTests.Look_and_tone_together` (plan with a look and `Contrast2012="50"`: one profile override carrying both the look and the curve; GPU `CanRender` true, `[GpuFact]`).
  - `CameraRawClosureTests` reads the tone names from `ToneSliders.Names` instead of literals.
  - `Whites_and_blacks_move_the_ends` passes an explicit tuning for its Whites half (`Tone.WhitesStrength` 0.5).

- [ ] **Step 4: Colour, HSL and GPU support**
  - `LookTableBuilderTests`: the node check compares HueShift, SatScale and ValScale; add `One_saturation_division_table_keeps_its_values` (S₀ = 1).
  - `LookAmountTests.NaN_amount_reaches_the_guard`: call Mige's guard directly (make the amount helper `internal` if needed).
  - `ColorDevelopTests.Override_to_zero_wins_over_xmp` goes through `DngDevelop.Render`.
  - `HslDevelopTests`: `Hsl_on_an_hdr_profile_is_declined_with_a_note` (or, if HSL on HDR is applied, `..._is_applied_on_the_cpu`, whichever the code does; the test pins it); `Hsl_composes_with_saturation_and_vibrance` (`Saturation="20"` and `HueAdjustmentRed="30"`: the table equals building the two edits in plan order).
  - `GpuFactAttribute` and `GpuTheoryAttribute` share one static skip reason (one device probe per run).

- [ ] **Step 5: White balance, curves, M9**
  - `WhiteBalanceGainsTests.Green_is_normalised_to_one`; the implied-Custom test asserts the other slider's as-shot value; `Range_ends_apply` asserts the target white.
  - `ToneCurvePanelTests.Decreases_allows_one_code_of_dip` (a dip of 1/255 is accepted, 2/255 is not; an S-shaped dip of 2/255 is rejected).
  - `GrayscaleMixTests.One_value_division_srgb_table_uses_half` (sRGB-encoded table with one value division: the edit is evaluated at `v_c = 0.5`).
  - The tiny-image NaN test also checks the float output of one step on a flat image for `double.IsNaN`.
  - `LocalToneStepTests`: the detail test compares a 64×64 window around an edge, not the whole image's std.

- [ ] **Step 6: Run the full suite** — Expected: all pass, 0 warnings.

- [ ] **Step 7: Commit** — `tests: the tests the M1–M9 reviews asked for` (split into a few commits by area if that reads better); tick the "Tests to add" items, and drop the `Plain_tiff` remark (the test is now `Plain_tiff_that_is_not_a_dng_is_a_conversion_error`, which says what it checks).

### Task 5: Code and docs tidy-up

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/XmpXml.cs`
- Modify: `src/Mige.Codecs.Dng/Develop/DevelopSettings.cs`, `src/Mige.Codecs.Dng/Develop/Color/LookParameters.cs`, `src/Mige.Codecs.Dng/Develop/DevelopTuning.cs`, `src/Mige.Codecs.Dng/Develop/Detail/GuidedFilter.cs`, `src/Mige.Codecs.Dng/Develop/DevelopRenderer.cs`, `src/Mige.Codecs.Dng/Develop/Color/LookTableBuilder.cs`, the long-line files below, `docs/develop-baseline-2026-12.md`, `.github/copilot-instructions.md`, `TODO.md`
- Test: existing tests (no behaviour change); `DevelopTuningTests` for the new minimum

**Interfaces:**
- Produces: `internal static class XmpXml { internal static XDocument Load(ReadOnlySpan<byte> xml); }`: DTDs prohibited, no resolver, a leading BOM dropped; throws `FormatException` wrapping the `XmlException`. Both readers use it. `LookParameters` keeps its own catch and its result on a bad packet.

- [ ] **Step 1:** Extract `XmpXml.Load`; run `DevelopSettingsTests`, `GrayscaleMixTests`, `XmpSidecarTests`: all pass.
- [ ] **Step 2:** `Hsl.LumSatPower` minimum 0 → 0.1 (the default stays 1); add `DevelopTuningTests.LumSatPower_has_a_positive_minimum`.
- [ ] **Step 3:** Wording:
  - `Detail.ChromaEpsilon` and every `*Epsilon` description, plus the `GuidedFilter` comment: "regulariser (a luma variance); larger smooths more edges".
  - Move `OneValueDivision` next to its only use, and correct the `Compose` doc (the value coordinate is 0.5, not 1).
  - Wrap the lines over 150 characters: `CameraRawDefaults.cs:41,110`, `DevelopRenderer.cs:321,441`, `Balance/WhiteBalanceResolver.cs:98`, `tools/DevelopFit/ReferenceSet.cs:14`, `Reports.cs:153`, `Runner.cs:420,590`.
- [ ] **Step 4:** Docs:
  - `docs/develop-baseline-2026-12.md:582` says R/B is monotone over both Temperature and Tint, and G/(R+B) over Tint only.
  - copilot-instructions "Never silently ignore" gains: "a Temperature or Tint that is present under a Custom white balance that is not applied is listed, whatever its value".
- [ ] **Step 5:** Run the full suite. Expected: all pass, 0 warnings, and no line over 150 characters in `src/Mige.Codecs.Dng/Develop` or `tools/DevelopFit` (check with `awk 'length>150'`).
- [ ] **Step 6: Commit** — `dng: one hardened XMP loader; tidy-up from the M1–M9 reviews`. Tick the items and remove `Unapplied takes 10 positional parameters`, which M9 already fixed (it now takes four).

### Task 6: DevelopFit: exclude cases by name; test the detail guard's failing start

**Files:**
- Modify: `tools/DevelopFit/RunnerOptions.cs`, `tools/DevelopFit/Runner.cs`, `docs/develop-fit.md`
- Test: `tests/Mige.Tests/DevelopFit/RunnerTests.cs`

**Interfaces:**
- `--exclude-name <text>`, repeatable: leaves out every case whose name contains `text` (ordinal, ignoring case). It is applied after `--group-contains` and before `--exclude-setting`, and prints `--exclude-name left out <n> of <m> cases`.

- [ ] **Step 1: Write the failing tests**
  - `Exclude_name_leaves_out_matching_cases` (a fake set with `A`, `B-Enhanced-NR`: `--exclude-name enhanced-nr` keeps `A`).
  - `Exclude_name_that_leaves_no_case_is_a_usage_error` (message `--exclude-name left no case`).
  - `Detail_fit_with_a_failing_start_is_a_usage_error` (a case that fails at the start values: `UsageException` whose message starts `cannot fit: a case failed at the starting values`).
- [ ] **Step 2: Run** — Run: `dotnet test Mige.slnx --filter FullyQualifiedName~DevelopFit`. Expected: the two `--exclude-name` tests FAIL (unknown option).
- [ ] **Step 3: Implement** the option, and add it to the usage text.
- [ ] **Step 4: Docs** — `docs/develop-fit.md` documents `--exclude-name`. Its detail-fit example gains `--exclude-name -Enhanced-NR`, with one sentence on why: those files have denoising baked into the reference.
- [ ] **Step 5: Run the full suite; commit** — `devfit: --exclude-name; pin the detail guard's failing start`. Tick the detail-fit item. Keep "drop inert duplicate files from detail-fit selection" open (not in this plan), and remove "make the fit's start score explicit" (already explicit: `Runner.cs` computes `startDeltaE` before the fit).

### Task 7: Refit local Highlights/Shadows with a wider radius

Long-running (expect 3–6 h). Run DevelopFit in the background and do not poll it.

**Files:**
- Modify: `src/Mige.Codecs.Dng/Develop/DevelopTuning.cs`, `docs/develop-baseline-2026-12.md` (new "M10" section), `TODO.md`
- Test: any test that reads the `Local.Tone*` defaults as literals (update to the new values only if the fit is accepted)

- [ ] **Step 1:** Raise `Local.ToneRadius` Max 300 → 600 (Default unchanged). Run the full suite: all pass, output unchanged.
- [ ] **Step 2:** Fit, from the repo root, with `$env:DOTNET_GCHeapHardLimit='0x280000000'` (10 GB):
  `dotnet run -c Release --project tools/DevelopFit -- H:\git\dngSharp\tests\testdata --limit 16 --proxy 4 --group-contains Highlights2012 --sdr-only --fit Local.ToneRadius,Local.ToneEpsilon,Local.ToneBlend --iterations 2 --out <scratchpad>\m10-tone`.
  If it runs out of memory after a pass, resume the next pass from that pass's values. This is what M9 did, and it is recorded in fit.md.
- [ ] **Step 3: Acceptance.** Re-run the whole set at full size with the fitted values (`--tune` each), and once with the current defaults. Accept only if the mean `MeanDeltaE` of the files with tone sliders falls by at least 0.02. Files without tone sliders must stay byte-identical.
- [ ] **Step 4:** If accepted:
  - the fitted values become the `Default`s;
  - the baseline doc's "M10" section gives before and after, for the tone files and for all files;
  - `fit.md` goes into the commit message.

  If rejected: keep the defaults and the wider Max, and record the result in the baseline doc.
- [ ] **Step 5: Commit** — `dng: refit local Highlights/Shadows with a radius up to 600` (or `... (refit rejected)`). Update the TODO item with the outcome. The 48-file fit stays open if it still exceeds memory.

---

## Not in this plan

These TODO items stay open:
- **Waiting on Camera Raw exports:** the Part B fits, negative Vibrance, the skin window, edge masking, and pinning the M9 effect shapes.
- **Waiting on a decision or upstream:** non-DNG raws, upstreaming the sliders, the dngSharp gaps.
- **Roadmap milestones:** G1, G2, G2a, G3, C1, C2, and M11 (why Contrast and Whites fit to ~0).
- **Not specific enough to plan:** "drop inert duplicate files from detail-fit selection".
- **Separate decision:** the Debug speed-test headroom; switch those tests to a Release-only assert only if they flake.
