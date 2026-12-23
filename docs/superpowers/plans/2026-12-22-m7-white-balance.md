# M7 White balance Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Apply Camera Raw's `WhiteBalance` presets and a custom `Temperature`/`Tint` as red/blue camera gains on Stage 3, so both backends render them, with preset values as tuning entries that Part B fits against the user's exports.

**Architecture:** `WhiteBalanceResolver` turns the settings (and `--set` overrides) into a target `DngTemperature` or a "not applied" note. `WhiteBalanceGains` turns the target into gains: the camera neutral of the target white over the as-shot camera neutral, both built the same way from dngSharp's interpolated colour matrix. `DevelopRenderer.Plan` applies them last, with `ProfileEdits.ApplyGains`, into `DevelopPlan.Negative` (hook 3). The render then runs unchanged on the GPU or the CPU. As Shot, or no white-balance setting, keeps the same negative object, so output does not change. The work is in two parts. Part A (Tasks 1–5) runs now, with the brief's physically derived preset values. Part B (Task 6) needs the user's export item 2.

Decisions this plan makes beyond the brief:
- The as-shot neutral N_a is `Neutral(profile, shared, Stage3Renderer.ResolveWhiteXy(profile, shared))`, the same construction as N_t. `ResolveWhiteXy` already chooses AsShotNeutral (solved to xy), then AsShotWhiteXY, then D55, exactly as the render does. Because N_a and N_t come from the same function, Custom at the as-shot temperature differs from 1 only by the Robertson round trip.
- "Non-raw" is tested by `WhiteBalanceResolver.CanApply`, which needs all of: `!n.OutputReferred` (ColorimetricReference, the DNG marker for rendered data); `!DngRenderer.IsHdrOutput(n, settings)`; a profile with a colour matrix (`ResolveWhiteXy` not null); and a Float32 Stage 3 with exactly 3 planes. `PreparedNegative` does not expose PhotometricInterpretation. dngSharp's `Stage3Builder.CanBuild` accepts only CFA, LinearRaw and RGB, and it renders RGB through the same matrix and as-shot-neutral path as LinearRaw, so camera gains mean the same thing there. `OutputReferred` is the test that separates the relative Temperature/Tint case.
- In a Custom white balance, a missing `Temperature` or `Tint` takes the as-shot value, not 0. Camera Raw does the same when only one slider is moved.
- `WhiteBalance` values are matched trimmed and case-insensitively. The CLI keeps the value as typed (the existing `RenderOptionsTests` case `daylight` stays).
- A preset uses its tuning values. Any `Temperature`/`Tint` that the XMP stores next to the preset is part of the preset and is neither applied nor reported. Part B checks this against the stored values.
- The range is Camera Raw's: Temperature 2000–50000 K, Tint −150…+150. These are constants, not tuning. Outside them, the white balance is not applied and gets a note.
- `CameraRawDefaults.IsDefaultValue` returns false for `Temperature` and `Tint`, because no value of either does nothing once `--set` implies Custom.
- DevelopFit gains `--set Name=value` and `--where Name=value` (Task 4), so Part B can render the exports as shot and select preset files without new code.

Known limitation (write it in the README and the baseline doc): the gains re-balance the camera values, but the colour matrix and the HueSatMap stay interpolated for the as-shot white, because dngSharp 0.2.2 has no public way to render with another white. For dual- and triple-illuminant profiles, large moves (for example tungsten to daylight) keep the as-shot matrix blend. Ask upstream for a public white-balance override in `RenderSettings` (TODO "Upstream" already lists it). One route exists in dngSharp but is not taken: build a new `PreparedNegative` with a `DngShared` copy and call `SetAsShotWhiteXy` on it. It is not taken because `DngShared` has no public copy, and a hand copy would silently drop fields that upstream adds later. `DngCameraProfile.AsShotNeutralOverride` is not used, because the render never reads it.

**Tech Stack:** .NET 10, dngSharp 0.2.2 (`DngTemperature`, `CameraWhitePoint.FindXyzToCamera`, `Stage3Renderer.ResolveWhiteXy`, `XyCoord.ToXyz`, `ProfileEdits.ApplyGains`, `DngRenderer.IsHdrOutput`, `PreparedNegative.OutputReferred`), xUnit, DevelopFit (M3).

**Spec:** `docs/superpowers/plans/2026-12-21-roadmap.md` (row M7; "Still needed from the user" item 2), `TODO.md` Focus B (slider table row "Temperature, Tint (custom WB), `WhiteBalance` presets", implementation order item 2, the "Upstream" item's white-balance override), `docs/develop-baseline-2026-12.md`.

## Global Constraints

- Default output must not change: M1 golden tests pass unchanged; with `--xmp-develop` and `WhiteBalance` absent or `As Shot` (all 266 reference files) the output is byte-identical to the commit before this plan.
- Never modify or write into `H:\git\dngSharp`; never run git there.
- Never silently ignore a setting: `WhiteBalance`, `Temperature` and `Tint` leave `DevelopPlan.Unapplied` in the same change they become applied; a case it can't apply (Auto, unknown name, output-referred, HDR, no colour matrix, not 3 planes, out of range) stays reported with a note.
- GPU acceptance: the gains are on Stage 3, so `GpuDngRenderBackend.CanRender` must stay true for every plan this milestone produces for an SDR profile with linear-encoded tables; GPU vs CPU within 2 codes.
- Coefficients live only in `DevelopTuning.Known` (the preset Kelvin/Tint; no preset literals in the resolver).
- `dotnet build Mige.slnx`: 0 warnings. `dotnet test Mige.slnx`: all pass, including `CameraRawClosureTests`.
- Commit trailer: `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never push.
- Part B precondition: `MIGE_DEVELOP_EXPORTS` names a folder of DNG + same-name JPEG pairs. If it is unset or the folder is missing, record a ledger Ruling "Part B deferred: exports not available", mark the plan complete with Part B parked, and stop. Until Part B runs, the presets keep the brief's values and the README marks them "applied, not yet fitted".

## Review Focus

- `WhiteBalance` written in another case or with spaces (`daylight`, ` Daylight `, from `--set` or a hand-edited sidecar): applied as the preset, not reported as unknown (test in Task 2).
- Custom with only one of Temperature/Tint (`--set Temperature=4500` on an as-shot file with no stored Tint): the missing one is the as-shot value, not 0, which would tint the image green-magenta (Task 2, Task 3).
- The ends of the range, Temperature 2000 and 50000 and Tint ±150: finite, positive gains and a render with no NaN or black frame. Just outside them (1999, 50001, Tint 151): reported with the range note, same negative (Tasks 1 and 2).
- A monochrome LinearRaw DNG, or a profile with no colour matrix, given `--set WhiteBalance=Daylight`: a note, no exception. `ApplyGains` would throw `NotSupportedException` (Task 2).
- `--set Temperature=5000` on an output-referred or HDR-profile file: reported and noted, never applied as Kelvin (Task 3).

---

## File Structure

- `src/Mige.Codecs.Dng/Develop/Balance/WhiteBalanceGains.cs`: target white to red/blue gains; as-shot temperature.
- `src/Mige.Codecs.Dng/Develop/Balance/WhiteBalanceResolver.cs`: settings and overrides to a target or a note; `WhiteBalanceDecision`.
- `src/Mige.Codecs.Dng/Develop/DevelopTuning.cs`: `WhiteBalance.*` entries.
- `src/Mige.Codecs.Dng/Develop/DevelopRenderer.cs`: wiring, the applied set.
- `src/Mige.Codecs.Dng/Develop/CameraRawDefaults.cs`: `IsDefaultValue` for Temperature/Tint.
- `tools/DevelopFit/Program.cs`, `tools/DevelopFit/Runner.cs`: `--set`, `--where`.
- `tests/Mige.Tests/Develop/Balance/*`: tests; `tests/Mige.Tests/Develop/DevelopRendererTests.cs`, `DevelopDecodeTests.cs`, `tests/Mige.Tests/DevelopFit/RunnerTests.cs`: updated.

---

## Part A (executable now)

### Task 1: Gains for a target white

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/Balance/WhiteBalanceGains.cs`
- Test: `tests/Mige.Tests/Develop/Balance/WhiteBalanceGainsTests.cs`

**Interfaces:**
- Consumes: dngSharp `CameraWhitePoint.FindXyzToCamera(profile, shared, xy).ColorMatrix`, `Stage3Renderer.ResolveWhiteXy(profile, shared)`, `DngTemperature(kelvin, tint).GetXy()` / `SetXy(xy)`, `XyCoord.ToXyz()`.
- Produces:
  - `public static (double Red, double Blue) WhiteBalanceGains.For(DngCameraProfile profile, DngShared shared, DngTemperature target)`.
  - `public static DngTemperature WhiteBalanceGains.AsShot(DngCameraProfile profile, DngShared shared)`, which is `SetXy(ResolveWhiteXy(profile, shared))`.
  - Both throw `ArgumentException` when `ResolveWhiteXy` is null (no colour matrix). The resolver checks first.
- The maths:
  1. `Neutral(xy) = M(xy) · XYZ(xy) / max_i(M(xy) · XYZ(xy))`, where `M(xy) = FindXyzToCamera(profile, shared, xy).ColorMatrix`, which includes AnalogBalance and CameraCalibration, as AsShotNeutral does.
  2. `N_t = Neutral(target.GetXy())` and `N_a = Neutral(ResolveWhiteXy(profile, shared))`.
  3. `g_i = N_a,i / N_t,i`, then `g /= g_1`. Return `(g_0, g_2)`.
  - Sign check: a higher target K gives a bluer N_t, so g_2 falls and the image warms, as Camera Raw's slider does.
  - `ApplyGains` multiplies plane i by `m·g_i` with `m = max_i(cameraWhite_i/g_i)`, which keeps exposure and the camera-white clip unchanged. Mige does no further normalisation.
- Tests use golden sample `21_orientation_6`, with the premise `Assert.NotNull(Stage3Renderer.ResolveWhiteXy(n.Profile, n.Shared))`. If the premise fails, use the first golden sample for which it holds, and name it in the report.

- [ ] **Step 1: Write the failing tests**

```csharp
[GoldenFact] public void As_shot_temperature_gives_unit_gains() { var t = WhiteBalanceGains.AsShot(P, S); var (r, b) = WhiteBalanceGains.For(P, S, t); Assert.InRange(r, 1 - 1e-3, 1 + 1e-3); Assert.InRange(b, 1 - 1e-3, 1 + 1e-3); }
[GoldenFact] public void Higher_kelvin_raises_red_and_lowers_blue() { var lo = WhiteBalanceGains.For(P, S, new(4000, 0)); var hi = WhiteBalanceGains.For(P, S, new(8000, 0)); Assert.True(hi.Red > lo.Red); Assert.True(hi.Blue < lo.Blue); }
[GoldenFact] public void Positive_tint_raises_red_and_blue_against_green() { var z = WhiteBalanceGains.For(P, S, new(5500, 0)); var m = WhiteBalanceGains.For(P, S, new(5500, 60)); Assert.True(m.Red > z.Red && m.Blue > z.Blue); }
[GoldenTheory, InlineData(2000, -150), InlineData(2000, 150), InlineData(50000, -150), InlineData(50000, 150)]
public void Range_ends_give_finite_positive_gains(double k, double tint) { var (r, b) = WhiteBalanceGains.For(P, S, new(k, tint)); Assert.True(double.IsFinite(r) && r > 0 && double.IsFinite(b) && b > 0); }
[GoldenFact] public void No_colour_matrix_throws() => Assert.Throws<ArgumentException>(() => WhiteBalanceGains.For(ProfileWithoutMatrices(), S, new(5500, 0)));
```

  `ProfileWithoutMatrices()` is a `CopyForEdit()` of the sample's profile with every illuminant's `ColorMatrix` removed. If `DngCameraProfile` does not allow that, use a fresh `DngCameraProfile` with no illuminants, and say which in the report. dngSharp's `CctRobertson` mirrors `dng_temperature`, which is Camera Raw's own code, so positive tint is magenta in both. If `Positive_tint_...` fails, the bug is in the gain direction. Do not negate the tint.
- [ ] **Step 2: Run to verify they fail.** Run `dotnet test tests/Mige.Tests --filter WhiteBalanceGainsTests`.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass**, then run `dotnet test Mige.slnx`. In the report, record the largest |g − 1| of the as-shot test.
- [ ] **Step 5: Commit** with the message `dng: white-balance gains from a target temperature and tint`.

### Task 2: Resolve the settings to a target or a note

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/Balance/WhiteBalanceResolver.cs`
- Modify: `src/Mige.Codecs.Dng/Develop/DevelopTuning.cs`
- Test: `tests/Mige.Tests/Develop/Balance/WhiteBalanceResolverTests.cs`

**Interfaces:**
- Consumes: Task 1; `DevelopSettings.GetString/TryGetDouble`; `DevelopTuning` indexer (M3).
- Produces:
  - `public sealed record WhiteBalanceDecision(string? Mode, DngTemperature? Target, string? Note)` with `public bool Applied => Target is not null`. `Mode` is the canonical name (`"Daylight"`, `"Custom"`, …), or null for As Shot. As Shot gives `(null, null, null)`.
  - `public static WhiteBalanceDecision WhiteBalanceResolver.Resolve(PreparedNegative n, RenderSettings settings, DevelopSettings develop, IReadOnlyDictionary<string, string>? overrides, DevelopTuning tuning)`.
  - `public static bool WhiteBalanceResolver.CanApply(PreparedNegative n, RenderSettings settings, out string? reason)`.
  - `public static readonly IReadOnlyList<string> WhiteBalanceResolver.Presets = ["Daylight", "Cloudy", "Shade", "Tungsten", "Fluorescent", "Flash"]`.
  - `DevelopTuning.Known` gains:

| Name | Default | Min | Max |
|---|---|---|---|
| `WhiteBalance.DaylightKelvin` | 5500 | 4500 | 6500 |
| `WhiteBalance.DaylightTint` | 10 | -20 | 40 |
| `WhiteBalance.CloudyKelvin` | 6500 | 5500 | 7500 |
| `WhiteBalance.CloudyTint` | 10 | -20 | 40 |
| `WhiteBalance.ShadeKelvin` | 7500 | 6500 | 9000 |
| `WhiteBalance.ShadeTint` | 10 | -20 | 40 |
| `WhiteBalance.TungstenKelvin` | 2850 | 2500 | 3500 |
| `WhiteBalance.TungstenTint` | 0 | -30 | 30 |
| `WhiteBalance.FluorescentKelvin` | 3800 | 3000 | 4500 |
| `WhiteBalance.FluorescentTint` | 21 | -10 | 50 |
| `WhiteBalance.FlashKelvin` | 5500 | 4500 | 6500 |
| `WhiteBalance.FlashTint` | 0 | -30 | 30 |

- Rules, in order. Each name is trimmed and matched case-insensitively.
  1. `wb = develop.GetString("WhiteBalance")`. If `overrides` holds `Temperature` or `Tint` but not `WhiteBalance`, then `wb = "Custom"` (implied, as Camera Raw does when a slider moves).
  2. `wb` null or `As Shot`: return As Shot.
  3. `Auto`: note `white balance Auto not applied (no auto white balance yet)`.
  4. Not a preset, not `Custom`: note `white balance '<wb as written>' not recognised; not applied`.
  5. `!CanApply`: note `white balance not applied: <reason>`. The reasons, checked in this order:
     - `output-referred file (Temperature and Tint are relative there)`;
     - `HDR profile`;
     - `no camera colour matrix`;
     - `not a three-plane camera image`.
  6. Preset p: `Target = new(tuning[$"WhiteBalance.{p}Kelvin"], tuning[$"WhiteBalance.{p}Tint"])`.
  7. Custom: `K = Temperature` if present, else `AsShot(...).Kelvin`. `tint = Tint` if present, else `AsShot(...).Tint`.
  8. K outside [2000, 50000] or tint outside [−150, 150]: note `white balance not applied: Temperature <K> K, Tint <tint> outside Camera Raw's range (2000-50000 K, -150 to +150)`, with numbers in invariant "0.##" format.
- Tests use a `21_orientation_6` negative. They craft variants with object initialisers, for example `new PreparedNegative { Stage3 = n.Stage3, Shared = n.Shared, Profile = n.Profile, OutputReferred = true }`. A 1-plane case is a 4×4 Float32 `SimpleImage`. The no-matrix case is `Profile = null`. The HDR case is a profile copy with `DynamicRange = HighDynamicRange` (as M4).

- [ ] **Step 1: Write the failing tests**:
  - `As_shot_and_absent_are_not_applied_and_have_no_note`.
  - `Presets_read_their_tuning_entries`: a Theory over `Presets`, asserting that Target equals the two tuning values, and that after `tuning.With($"WhiteBalance.{p}Kelvin", Min)` Target follows.
  - `Names_match_trimmed_and_in_any_case`: ` daylight ` gives Mode `"Daylight"`.
  - `Custom_uses_the_stored_values`: 6000/+12.
  - `Custom_missing_tint_uses_the_as_shot_tint`, and the same for Kelvin.
  - `Set_temperature_implies_custom`: XMP `As Shot`, overrides `{Temperature=4500}`, so Mode is `"Custom"` and Kelvin is 4500.
  - `Explicit_as_shot_override_wins_over_implied_custom`: overrides `{WhiteBalance=As Shot, Temperature=4500}` is not applied.
  - `Auto_has_its_note`, with the exact text.
  - `Unknown_name_has_its_note`: `Kelvin`.
  - `Range_ends_apply_and_beyond_is_noted`: 2000 and 50000 apply; 1999, 50001 and Tint 151 are not applied, with the range note.
  - `Output_referred_is_noted`, `Hdr_profile_is_noted`, `No_profile_is_noted`, `One_plane_is_noted`: each with its exact reason and no exception.
  - `Names_are_family_dot_name`: this is M3's existing regex test, which must still pass with the twelve new entries.
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass**, then run `dotnet test Mige.slnx`.
- [ ] **Step 5: Commit** with the message `dng: resolve WhiteBalance, Temperature and Tint to a target white or a note`.

### Task 3: Wire into the plan, stop reporting what is applied

**Files:**
- Modify: `src/Mige.Codecs.Dng/Develop/DevelopRenderer.cs`, `src/Mige.Codecs.Dng/Develop/CameraRawDefaults.cs`, `README.md` (Camera Raw section), `.github/copilot-instructions.md` (hook 3)
- Modify tests: `tests/Mige.Tests/Develop/DevelopRendererTests.cs`, `tests/Mige.Tests/Develop/DevelopDecodeTests.cs`
- Test: `tests/Mige.Tests/Develop/Balance/WhiteBalanceDevelopTests.cs`

**Interfaces:**
- Consumes: Tasks 1–2; `ProfileEdits(RedGain:, BlueGain:).ApplyGains(n, profile)`.
- Produces: in `Plan`, as the last step before building the `DevelopPlan`, after every profile override (M4, M5) so that the camera white is the rendered profile's:
  - `var wb = WhiteBalanceResolver.Resolve(negative, renderSettings, settings, options.Overrides, options.Tuning ?? DevelopTuning.Defaults)`.
  - Let `profile = renderSettings.ProfileOverride ?? negative.Profile`; the resolver uses the same profile for `CanApply` and `AsShot`.
  - When `wb.Applied`, take `(r, b) = WhiteBalanceGains.For(profile, negative.Shared, wb.Target!.Value)`. The `DevelopPlan` is then built with `Negative = new ProfileEdits(RedGain: r, BlueGain: b).ApplyGains(negative, profile)` instead of `negative`, and `WhiteBalance`, `Temperature` and `Tint` join the applied set (the one M4 extended), so they never reach `Unapplied`, including as overrides.
  - When `wb.Note` is not null, add the note to `notes`; the three names keep their M2 reporting.
  - As Shot passes `negative` itself, so the plan keeps the same object.
  - `CameraRawDefaults.IsDefaultValue("Temperature" | "Tint", _)` returns false; update its doc comment.
- Existing tests that change. Update each and list it in the report:
  - `An_override_that_is_not_applied_is_reported` now runs on an output-referred copy of `N`, so the overrides stay reported.
  - `Overrides_are_reported_in_known_order_then_ordinal` now expects `["Vibrance", "CropLeft"]` when `N` has a colour matrix. Check this premise first; if it fails, keep the old expectation and add the no-matrix note.
  - `White_balance_other_than_as_shot_is_reported` becomes `White_balance_is_applied_and_not_reported`, with Auto still reported.
  - The first assertion of `Sidecar_settings_beat_the_embedded_settings`: `01_jxl_linear_raw_integer`'s embedded Custom is now applied, so assert that no note names WhiteBalance.

- [ ] **Step 1: Write the failing tests** in `WhiteBalanceDevelopTests`:
  - `As_shot_keeps_the_same_negative`: `Assert.Same(n, plan.Negative)`; `Unapplied` and `Notes` empty.
  - `No_setting_keeps_the_same_negative`.
  - `Custom_applies_gains_and_is_not_reported`: `Assert.NotSame`; `Unapplied` holds none of the three names.
  - `The_source_negative_is_not_changed`: `n.Stage3` pixels are equal before and after `Plan` with Custom 4000.
  - `Preset_renders_as_custom_at_its_tuning_values`: a Theory over `Presets`; `DngRenderer.RenderRgb8` pixels are equal.
  - `Preset_follows_its_tuning`: `DngDecodeOptions.Tuning` with `WhiteBalance.DaylightKelvin=6500` changes pixels.
  - `A_higher_temperature_renders_warmer`: decode-level sidecars `crs:WhiteBalance="Custom" crs:Temperature="4000" crs:Tint="0"` and `="8000"` on temp copies of `21_orientation_6`; mean R / mean B is higher at 8000.
  - `Positive_tint_renders_more_magenta`: mean G / mean((R+B)/2) is lower at +60 than at −60.
  - `Set_temperature_implies_custom_and_is_not_reported`: `--set Temperature=4500` through `DngDecodeOptions.Overrides` on an As Shot sidecar gives pixels equal to a sidecar Custom 4500 with the as-shot tint, and no "not applied" note.
  - `Explicit_as_shot_with_temperature_is_reported`: `Unapplied == ["Temperature"]`, `Assert.Same`.
  - `Auto_is_reported_with_its_note`: `Unapplied` contains `WhiteBalance`, and the note is exact.
  - `Output_referred_reports_and_notes`: `--set Temperature=5000` gives `Unapplied == ["Temperature"]` and the output-referred note.
  - `Temperature_and_tint_have_no_do_nothing_value`: `IsDefaultValue("Tint","0")` is false.
  - `Gpu_renders_the_gains_like_the_cpu`: a `[GpuTheory]` with `InlineData("21_orientation_6")` and `InlineData("16_synthetic_rgbtables_background")`, Custom 3500/+15; assert `gpu.CanRender(plan.Negative, plan.Settings)` and max diff ≤ 2. Each sample needs the Task 1 colour-matrix premise; replace a sample that fails it, and name the replacement in the report.
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.** Update the four existing tests listed above.
- [ ] **Step 4: Run to verify they pass**, then run `dotnet test Mige.slnx`. `CameraRawClosureTests` must pass: every reference file is As Shot, so nothing moves. M1 golden tests must be unchanged.
- [ ] **Step 5: Docs, then commit.**
  - README: `WhiteBalance` (presets and Custom), `Temperature` and `Tint` move from Reported to Applied. Add the implied-Custom rule, the as-shot fallback for a missing half, the notes for Auto, output-referred files, HDR profiles and out-of-range values, and the known limitation. Mark the presets "applied, not yet fitted".
  - `.github/copilot-instructions.md`: the hook 3 line names `WhiteBalanceResolver` and the rule "`--set Temperature`/`Tint` without `WhiteBalance` implies Custom".
  - Commit message: `dng: apply white balance presets and custom Temperature/Tint as camera gains`.

### Task 4: DevelopFit `--set` and `--where`

**Files:**
- Modify: `tools/DevelopFit/Program.cs`, `tools/DevelopFit/Runner.cs`, `docs/develop-fit.md`
- Test: `tests/Mige.Tests/DevelopFit/RunnerTests.cs`

**Interfaces:**
- Consumes: M3 Runner; `DevelopSettings.With`, `DngDecodeOptions.Overrides`.
- Produces:
  - `--set Name=value` (repeatable): passed as `DngDecodeOptions.Overrides` and applied with `settings.With(overrides)` before `DngDevelop.Render`, as the decoder does. The name must be in `CameraRawDefaults.KnownSliders`, in `CameraRawDefaults.OtherChecks`, or one of `HasCrop`, `CropTop`, `CropLeft`, `CropBottom`, `CropRight`; any other name is a usage error with exit 2. The overrides also go into `summary.md`'s command line, and a new `results.csv` column `Overrides` (`Name=value;...`) goes after `Tuning`.
  - `--where Name=value` (repeatable, all must hold): keeps cases whose effective settings (sidecar or embedded, then `--set`) have `GetString(Name)` equal to the value, trimmed and case-insensitive. Like `--group-contains`, it filters before `--limit`.

- [ ] **Step 1: Write the failing tests**:
  - `Set_reaches_the_render`: `--set Exposure2012=1` gives a different `MeanDeltaE` from the plain run, and the CSV `Overrides` column is `Exposure2012=1`.
  - `Unknown_set_name_is_a_usage_error`: exit 2.
  - `Where_selects_by_setting_value`: one of three temp cases has a sidecar `crs:WhiteBalance="Daylight"`, and `--where WhiteBalance=daylight` gives one row.
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.** Document both flags in `docs/develop-fit.md`.
- [ ] **Step 4: Run to verify they pass.**
- [ ] **Step 5: Commit** with the message `tools: DevelopFit --set overrides and --where setting filter`.

### Task 5: Measure Part A

**Files:**
- Modify: `docs/develop-baseline-2026-12.md`, `TODO.md`, `docs/superpowers/plans/2026-12-21-roadmap.md`

- [ ] **Step 1: No-change run.** Make a Release build at this plan's parent commit in a scratch worktree (`git worktree add <scratch>\m7-before <sha>`) and at HEAD. Then run `DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m7-before` and `--out <scratch>\m7-after`. Expected: `results.csv` rows are identical apart from the new `Overrides` column, which is empty. Any difference is a bug: stop and fix. Remove the worktree afterwards.
- [ ] **Step 2: Synthetic check.**
  - For each golden sample with a colour matrix, record the largest |g − 1| for Custom at the as-shot temperature.
  - Take `21_orientation_6` with `--set Temperature=` at as-shot ±1000 and ±2500, and `Tint=` at as-shot ±30 and ±60. Record mean R/B and G/(R+B) for each, to show that the order is monotone.
- [ ] **Step 3: Record.**
  - `docs/develop-baseline-2026-12.md` gets an "M7: white balance (Part A)" section with the no-change result, the two checks, the preset table "applied, not yet fitted", the known limitation, and "Part B pending: export item 2".
  - `TODO.md`: tick the white-balance row and order item 2 as "applied (presets not yet fitted)". In the "Upstream" item, correct "`DngShared.AsShotNeutral` has a private setter" to "`DngShared` has no public copy, so its public `SetAsShotNeutral` cannot be used on a per-render copy".
  - Roadmap: row M7 links this plan. "Still needed" item 2 gains "plus one export per preset (Daylight, Cloudy, Shade, Tungsten, Fluorescent, Flash) per base", which Part B needs to fit the presets.
- [ ] **Step 4: Run `dotnet test Mige.slnx`, then commit** with the message `docs: M7 Part A white balance measurements`.

## Part B (needs the user's exports)

### Task 6: Fit against the exports

**Needs:** export item 2 (Temperature at as-shot ±1000 K and ±2500 K, Tint ±30 and ±60, per base), plus the per-preset exports that Task 5 adds to item 2. The base's unedited export (item 1) is used as the as-shot check when present.

**Files:**
- Modify: `src/Mige.Codecs.Dng/Develop/DevelopTuning.cs` (fitted preset defaults), `docs/develop-baseline-2026-12.md`, `README.md`, `TODO.md`

- [ ] **Step 0: Precondition.** If `$env:MIGE_DEVELOP_EXPORTS` is unset or the folder does not exist, record a ledger Ruling "Part B deferred: exports not available", mark the plan complete with Part B parked, and stop.
- [ ] **Step 1: Two full-size runs** (Release build):

```
DevelopFit $env:MIGE_DEVELOP_EXPORTS --out <scratch>\m7-applied --group-contains Temperature --sdr-only
DevelopFit $env:MIGE_DEVELOP_EXPORTS --out <scratch>\m7-asshot  --group-contains Temperature --sdr-only --set "WhiteBalance=As Shot"
```

  **Acceptance:** the mean `MeanDeltaE` over the white-balance exports in `m7-applied` is below the same mean in `m7-asshot`. If it is not, stop, and record each file's pair of numbers in the ledger.
- [ ] **Step 2: Custom offsets.** Build a table per export of the stored Temperature and Tint, the offset from the base's as-shot value (from Task 1's `AsShot` via a one-line `--set` run or a test helper), ΔE as shot and ΔE applied. Then give the means per bucket: ±1000, ±2500, Tint ±30, Tint ±60. If the ±2500 bucket gains much less than the ±1000 bucket, record that as evidence for the matrix limitation, for the upstream request.
- [ ] **Step 3: Fit each preset that has exports.** For each `p` in `Presets` with at least one file, run:

```
DevelopFit $env:MIGE_DEVELOP_EXPORTS --out <scratch>\m7-fit-<p> --where WhiteBalance=<p> --proxy 4 --iterations 3
  --fit WhiteBalance.<p>Kelvin,WhiteBalance.<p>Tint
```

  Expected: `fit.md` shows the objective decreasing. Also record the `Temperature`/`Tint` that Camera Raw stored in each preset export's XMP. If they differ from the fitted values by more than 100 K or 3 tint, add a ledger Ruling that proposes presets read the stored values. That is a follow-up, not part of this plan. A preset with no exports keeps the brief's value, and the baseline doc says so.
- [ ] **Step 4: Set the fitted values** as the `Default`s in `DevelopTuning.Known`, Kelvin to the nearest 10 and Tint to the nearest 1. A value on its `Min` or `Max` is widened once and refitted. If it lands on the bound again, keep it and say so.
- [ ] **Step 5: Re-run Step 1's applied command** with the fitted defaults. The acceptance must still hold, and every preset bucket must have a mean ΔE no higher than before the fit.
- [ ] **Step 6: Record.**
  - `docs/develop-baseline-2026-12.md` gets an "M7: white balance (Part B)" section: the commands, the `fit.md` final values, the as-shot/applied table per bucket, the five worst files, and whether the limitation shows.
  - README: drop "not yet fitted" for every preset that was fitted.
  - `TODO.md`: tick the white-balance row fully.
- [ ] **Step 7: Run `dotnet test Mige.slnx`, then commit** with the message `dng: fitted white balance presets; M7 Part B baseline`, with each `fit.md` final `--tune` line in the message body.
