# M11 Part B: negative exposure and tone refit Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Find out whether Mige's 18 far-too-bright negative-exposure files (Part A) come from how dngSharp renders a negative exposure, adopt Camera Raw-like negative exposure in develop renders if the measurements say so, and then refit the Contrast and Whites strengths with their normal ranges.

**Architecture:**
- dngSharp has two opt-in render modes, used here without any change to dngSharp: `RenderSettings.LinearNegativeExposure` and `RecoverHighlights`.
  - Its native render keeps white at white under a negative exposure, and compresses the tones below (the negative-exposure tone). `LinearNegativeExposure` instead moves the white point by 2^-exposure, as a linear exposure does.
  - `RecoverHighlights` keeps values above the camera white and rolls them off.
- DevelopFit gets switches for both modes, and two whole-set probes measure them.
- Rules decide adoption. An adopted mode is switched on in `DevelopRenderer.Plan` only for develop renders whose exposure is negative. Renders without develop stay native, so the golden tests are unaffected.
- The Contrast/Whites refit then runs on the new base, with the `Min` of both strengths back at 0.
- Questions 2 and 3 of Part A wait for Part C. Q2 is `HDREditMode`, Camera Raw's SDR rendering of an HDR edit. Q3 is the base tone curve, the baseline exposure and the Look. Each is a project of its own.

**Tech Stack:** .NET 10, xUnit (`tests/Mige.Tests`), `tools/DevelopFit`, `DngSharp.Dng.Sdk` 0.2.2.

**Spec:** `docs/develop-baseline-2026-12.md`, section "M11 Part A: tone bias diagnosis": its tables, "Where DB's gain comes from" and "Next questions for Part B". The TODO item is in `TODO.md` (the M11 item, "Part B also sets the ranges ...").

## Global Constraints

- **Native renders stay native.** A render without develop processing (`DngDecodeOptions.DevelopEnabled` false, with neither `--linear-negative-exposure` nor `--recover-highlights` given) must not change, byte for byte. The golden render tests (31 samples within 1 code, `24_synthetic_triple_illuminant` within 4) and GPU-vs-CPU parity (5 samples within 2 codes) must still pass.
- **`DngImageDecoder` keeps rendering through `DngRenderer`/`IRenderBackend`.** Do not change `H:\git\dngSharp`. Use the `RenderSettings` fields as they are in 0.2.2.
- **The GPU backend must never make a conversion fail.** A declined render (`CanRender` false) or a GPU exception falls back to the CPU.
- **Never silently ignore a setting.** `Exposure2012` stays in the applied set. Nothing in this plan may drop a note.
- **Coefficients live only in `DevelopTuning.Known`.** A fitted value becomes the parameter's `Default`, and the fit's `fit.md` goes into the commit message.
- **`H:\git\dngSharp` is read only, including `tests\testdata`.** Never write there and never run git there. Read other versions with `git show <tag>:<path>`. DevelopFit output goes to `<scratch>`.
- **Long runs are visible.** Every long DevelopFit run starts in a Terminal tab the user can see, from a frozen Release build (`dotnet build -c Release tools/DevelopFit -o <scratchpad>\<name>bin`). Its `dashboard.html` is served on localhost and shown in the browser pane. A run that runs out of memory resumes with `--resume <out>` into a new `--out`.
- **Gate:** `dotnet build Mige.slnx` has 0 warnings, and `$env:MIGE_GOLDEN_REQUIRED='1'; dotnet test Mige.slnx` passes with 0 skipped (PowerShell).
- **Commits:** every commit ends with `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never push.
- **No lens profile correction:** do not implement it or propose it. The lens-profile files' darkness stays an observation.

## Review Focus

1. `--xmp-develop --exposure -2` on a file whose `Exposure2012` is 0. The extra exposure is negative, so an adopted mode applies (Task 3 test `Adopted_mode_follows_the_combined_exposure`).
2. A plain render, without develop, of a file with a negative baseline exposure. It stays native: `LinearNegativeExposure` and `RecoverHighlights` stay false in the plan (Task 3 test `Native_render_keeps_native_negative_exposure`).
3. `--set Exposure2012=-1` on a file whose XMP has a positive exposure. The override decides the mode (Task 3 test `Set_override_exposure_decides_the_mode`).
4. A GPU render of an adopted linear negative exposure. It matches the CPU within the existing parity tolerance, or falls back to the CPU; it never fails (Task 3 test `Gpu_linear_negative_exposure_matches_cpu`, skipped without a device).
5. A DevelopFit `--resume` across runs with and without a mode switch is refused, and names the `render` part (Task 1 test `Resume_refuses_a_different_render_mode`).

---

### Task 1: DevelopFit render-mode switches

**Files:**
- Modify: `tools/DevelopFit/RunnerOptions.cs`, `tools/DevelopFit/Runner.cs` (`RenderOptions`, `IdentityParts`), `tools/DevelopFit/Progress.cs` (the identity group names), `docs/develop-fit.md`
- Test: `tests/Mige.Tests/DevelopFit/RunnerTests.cs`

**Interfaces:**
- Produces: the DevelopFit flags `--linear-negative-exposure` and `--recover-highlights`, and the properties `RunnerOptions.LinearNegativeExposure` and `RunnerOptions.RecoverHighlights` (bool, default false).
  - The flags pass through `Runner.RenderOptions` into `DngDecodeOptions(LinearNegativeExposure:, RecoverHighlights:)`.
  - With a flag set, `IdentityParts` yields `render linear-negative-exposure` and/or `render recover-highlights`. Without a flag it yields no `render` line, so the identities of earlier runs do not change.

- [ ] **Step 1: Write the failing tests** in `RunnerTests`:
  - `Render_mode_flags_parse`: parsing `<set> --out <o> --linear-negative-exposure --recover-highlights` gives both properties true. Parsing without them gives both false.
  - `Render_mode_flags_reach_the_decode_options`: through the existing seam that RunnerTests uses to see a case's render options, a run with `--linear-negative-exposure` renders with `DngDecodeOptions.LinearNegativeExposure == true` and `RecoverHighlights == false`.
  - `Resume_refuses_a_different_render_mode`: write a small fit's `scores.csv` without the flag. A second fit with `--linear-negative-exposure --resume <first out>` throws `UsageException`, and its message contains `render`.
  - `Identity_without_render_flags_has_no_render_part`: the identity parts of a run without the flags contain no line starting `render `.
- [ ] **Step 2: Run them.** `dotnet test tests/Mige.Tests --filter "FullyQualifiedName~RunnerTests"` is expected to FAIL: the flags are unknown.
- [ ] **Step 3: Implement.**
  - Add the two `case` lines next to `--tone-report`.
  - Pass both values in `RenderOptions`.
  - Add the `render` lines to `IdentityParts`, after the `exclude-setting` lines.
  - Add `render` to `Progress.cs`'s list of the groups a refused resume names.
  - Add both flags to the usage line and the option list in `docs/develop-fit.md`. Each gets one sentence: it turns on the dngSharp mode of the same name for every case.
- [ ] **Step 4: Run the gate.** Expect 0 warnings, and all tests passing with 0 skipped.
- [ ] **Step 5: Commit** with `tools: DevelopFit switches for linear negative exposure and highlight recovery`.

### Task 2: Negative-exposure probes and verdict

**The controller runs the probes. The implementer analyses them and writes them up.** Build a frozen copy of the Task 1 commit, `scratchpad\m11bbin`. Run both probes, one after the other, on the whole set at full size:

```
DevelopFit H:\git\dngSharp\tests\testdata --tone-report --linear-negative-exposure --out <scratch>\m11b-l
DevelopFit H:\git\dngSharp\tests\testdata --tone-report --linear-negative-exposure --recover-highlights --out <scratch>\m11b-lr
```

`m11-d0` (Part A) is the defaults run. Its output is unchanged by Task 1, because without the flags nothing changes.

**Files:**
- Modify: `docs/develop-baseline-2026-12.md` (new section "M11 Part B: negative exposure", after Part A), `TODO.md` (the M11 item), `docs/superpowers/plans/2026-12-21-roadmap.md` (the M11 row)

**Interfaces:**
- Consumes: `m11-d0`, `m11b-l` and `m11b-lr` (`results.csv`, `tone.md`), and each file's `crs:Exposure2012` from its embedded XMP in `H:\git\dngSharp\tests\testdata`. Read only. The set has no sidecars, and a missing `Exposure2012` is 0.
- Produces: the verdict, as one of `linear`, `linear+recover` or `none`. Task 3 adopts the mode it names.

Both probes switch a mode on for every file. Adoption would switch it on only where `Exposure2012` < 0. So score each candidate as a **mix** over the compared files:
- take the probe's row for a file with `Exposure2012` < 0;
- take the `m11-d0` row for every other file.

`mix(L)` uses `m11b-l` and `mix(LR)` uses `m11b-lr`. Score a mix by its mean `MeanDeltaE` over the compared files (Status `Compared` in all three runs).

- [ ] **Step 1: Compute and tabulate**, for D0, `mix(L)` and `mix(LR)`:
  - the mean `MeanDeltaE` and `CoarseDeltaE` over all compared files;
  - the same over the files with `Exposure2012` < 0;
  - the same over the 18 files of Part A's table, those with `Exposure2012` below -2.5;
  - the same over the other negative-exposure files;
  - the `LumaShift` and `ContrastRatio` of the 18;
  - how many of the 18, and how many of the other negative-exposure files, get closer than at D0.

  Also report how much each probe changes the files with `Exposure2012` ≥ 0. Those rows are not used in the mixes. They show what an ungated mode would cost.
- [ ] **Step 2: The verdict, by these rules in order:**
  1. `linear` is adopted if mean(`mix(L)`) ≤ mean(D0) − 0.02, over all compared files.
  2. If rule 1 holds, `linear+recover` replaces it if mean(`mix(LR)`) ≤ mean(`mix(L)`) − 0.02.
  3. Otherwise the verdict is `none`. The 18 files then stay open for Part C, and Task 3 is skipped.
- [ ] **Step 3: Write the section** "M11 Part B: negative exposure":
  - the two commands, the frozen build's commit, and the mixing method;
  - the tables;
  - the verdict, with the rule numbers;
  - one paragraph on what the 18 files still show under the adopted mix: how far they remain from Camera Raw, by `LumaShift` and `MeanDeltaE`.

  Update the M11 TODO item and the roadmap row's status to `Part B: negative exposure verdict <v>; refit next`.
- [ ] **Step 4: Commit** with `docs: M11 Part B, negative exposure probes (verdict <v>)`.

### Task 3: Adopt the negative-exposure mode in develop renders

**Skip this task if Task 2's verdict is `none`.** Record the skip in the ledger.

**Files:**
- Modify: `src/Mige.Codecs.Dng/Develop/DevelopRenderer.cs` (`Plan`'s `RenderSettings`), `.github/copilot-instructions.md` (the `RenderSettings` hook, item 1, gets one sentence), `README.md` (wherever it describes `--linear-negative-exposure`/`--recover-highlights` or `Exposure2012`, if it does)
- Test: `tests/Mige.Tests/Develop/DevelopRendererTests.cs`, and the GPU parity test file next to the existing parity cases

**Interfaces:**
- Consumes: Task 2's verdict.
- Produces: the rule, in `DevelopRenderer.Plan`:
  - let `e = options.Exposure + Exposure2012`, the value `Plan` already puts in `RenderSettings.Exposure`;
  - when develop is enabled and `e` < 0, `LinearNegativeExposure` is true;
  - under `linear+recover`, `RecoverHighlights` is true too;
  - otherwise both keep the caller's values (`options.LinearNegativeExposure`, `options.RecoverHighlights`), so the CLI switches still turn the modes on for any render.

- [ ] **Step 1: Write the failing tests** in `DevelopRendererTests`, with the helpers the file already uses to build a negative and settings:
  - `Develop_negative_exposure_renders_linearly`:
    - with develop enabled and `Exposure2012` -1, the plan's `RenderSettings.LinearNegativeExposure` is true;
    - under `linear+recover`, `RecoverHighlights` is true too, and otherwise false;
    - with `Exposure2012` 0.5 both are false.
  - `Adopted_mode_follows_the_combined_exposure`:
    - with `options.Exposure` -2 and `Exposure2012` 0, the mode is on;
    - with `options.Exposure` 1 and `Exposure2012` -0.5, it is off.
  - `Native_render_keeps_native_negative_exposure`: with develop disabled, a negative baseline-exposure negative and default options, both are false.
  - `Cli_switch_still_forces_the_mode`: with develop disabled and `LinearNegativeExposure: true` in the options, it is true.
  - `Set_override_exposure_decides_the_mode`: with the file's `Exposure2012` +0.7 and an override `Exposure2012=-1`, the mode is on. Go through the same entry the existing `--set` tests use, so the overrides are merged as in a real render.
  - `Gpu_linear_negative_exposure_matches_cpu`:
    - put it in the GPU parity test file, on one of the 5 parity samples, with `Exposure2012` -1 under develop;
    - the GPU render equals the CPU render within the parity tolerance of 2 codes;
    - it skips without a device, like its neighbours.
- [ ] **Step 2: Run them.** `dotnet test tests/Mige.Tests --filter "FullyQualifiedName~DevelopRendererTests"` is expected to FAIL on the first, second and fifth tests.
- [ ] **Step 3: Implement** the rule in `Plan` where `renderSettings` is built. In copilot-instructions, extend item 1 with one sentence, for example: "a negative develop exposure renders linearly (`LinearNegativeExposure`), as Camera Raw's Exposure does", adding "and with highlight recovery" under `linear+recover`.
- [ ] **Step 4: Run the gate.** Expect 0 warnings and 0 skipped.
  - Develop tests whose expected pixels assumed native negative exposure may now fail. Update their expected values only if the test is about another slider and merely uses a negative exposure. Name each such test in the report.
  - The golden and parity tests must pass unchanged.
- [ ] **Step 5: Confirm the probe.**
  - The controller runs `DevelopFit <set> --tone-report --out <scratch>\m11b-a0` from a frozen build of this commit.
  - The implementer checks that its rows equal `mix(L)`, or `mix(LR)` under `linear+recover`: every shared column on every compared file, from Task 2.
  - Any difference is reported with its file names, not explained away.
  - `m11b-a0` becomes the new defaults run.
- [ ] **Step 6: Commit** with `dng: render negative develop exposure linearly, as Camera Raw does` (add `, with highlight recovery` under `linear+recover`). Add the confirmation's result to the Part B section of the baseline doc.

### Task 4: Contrast and Whites ranges, and the tone refit

**Files:**
- Modify: `src/Mige.Codecs.Dng/Develop/DevelopTuning.cs`, `tests/Mige.Tests/Develop/DevelopTuningTests.cs`, `tests/Mige.Tests/Develop/ToneDevelopTests.cs`, `docs/develop-baseline-2026-12.md`, `TODO.md`, `docs/superpowers/plans/2026-12-21-roadmap.md`
- Test: those test files, plus any test that reads a `Tone.*` default as a literal (update it only if the refit is accepted).

**Interfaces:**
- Consumes: the defaults run, which is `m11b-a0` (Task 3), or `m11-d0` if Task 3 was skipped.
- Produces: `Tone.ContrastStrength` and `Tone.WhitesStrength` with `Min` 0. Their descriptions drop " Negative reverses the slider (M11 probe)." If the refit is accepted, there are new `Tone.*` defaults.

- [ ] **Step 1: Restore the ranges.**
  - Set both `Min`s back to 0, and drop the probe sentence from both descriptions.
  - Move the DevelopTuningTests bounds case back from -1.001 to -0.001.
  - Remove `ToneDevelopTests.Negative_strengths_reverse_contrast_and_whites`, which now has nothing to test, or rewrite it as `Negative_strengths_are_rejected`: `DevelopTuning.Defaults.With("Tone.ContrastStrength", -0.1)` throws `ArgumentOutOfRangeException`, and so does `"Tone.WhitesStrength"`.
  - Run the gate, then commit with `dng: Contrast and Whites strengths back to their normal range`.
- [ ] **Step 2: The controller runs the fit.**
  - Build a frozen copy of the Step 1 commit.
  - If Task 3 was skipped, skip the fit and go to Step 4.
  - The fit is M4's command, unchanged, so the result compares with M4:

    ```
    DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m11b-fit `
      --group-contains Contrast2012 --sdr-only --exclude-setting LensProfileEnable --limit 48 --proxy 4 `
      --fit Tone.ContrastStrength,Tone.ContrastPivot,Tone.HighlightsStrength,Tone.HighlightsStart,Tone.ShadowsStrength,Tone.ShadowsEnd,Tone.WhitesStrength,Tone.WhitesPower,Tone.BlacksStrength,Tone.BlacksPower `
      --iterations 3
    ```

  - The fit starts from the current defaults. Then run the whole set at full size with the fitted values (`--tune` each, `--tone-report`) into `<scratch>\m11b-a1`.
- [ ] **Step 3: Acceptance (the implementer).**
  - The refit is accepted only if, between `m11b-a0` and `m11b-a1`, the mean `MeanDeltaE` of the files with tone sliders falls by at least 0.02, the M10 rule.
  - The files without tone sliders must be unchanged in every column.
  - Report whether `Tone.ContrastStrength` and `Tone.WhitesStrength` still fit to about 0. That is M11's question, so state the answer either way.
  - If accepted: the fitted values become the `Default`s, rounded to 3 significant figures as M4's were. Update literal-reading tests, run the gate, and put `fit.md` in the commit message.
  - If rejected: keep the defaults.
- [ ] **Step 4: Write the section "M11 Part B: tone refit"** in the baseline doc:
  - the command, `fit.md`'s passes, and the acceptance table (tone files, no-tone files, all; `MeanDeltaE`, `CoarseDeltaE`, `LumaShift`, `ContrastRatio`);
  - the answer on Contrast and Whites;
  - a paragraph saying what is left for Part C. This is `HDREditMode` and the base tone curve, baseline exposure and Look, with the no-tone `LumaShift` and `ContrastRatio` at the new defaults.

  Update the TODO item: close Part B, and leave a Part C entry with those questions. Set the roadmap M11 row to `Part B done (<adopted mode or none>; refit <accepted|rejected>); Part C to plan`.
- [ ] **Step 5: Commit** with `dng: refit tone sliders after the negative exposure fix`, or `docs: M11 Part B, tone refit (rejected)`.
