# M4 Global tone Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Apply Camera Raw's Contrast2012, Highlights2012, Shadows2012, Whites2012 and Blacks2012 as one global tone curve that runs on the GPU or CPU, with coefficients fitted against the reference set.

**Architecture:** The five sliders become one monotone curve on sRGB-gamma values (`ToneSliders.Build`). `ProfileToneCurve.WithGammaCurve` composes that curve after the profile's base tone curve, the same placement dngSharp gives a look's curve, and samples the result into a copy of the profile's `ToneCurve`, which `RenderSettings.ProfileOverride` renders on either backend (hook 2). All sliders at 0 means no override, so output is unchanged. The curve families are fixed here; their coefficients are `Tone.*` entries in `DevelopTuning`, fitted with DevelopFit.

**Tech Stack:** .NET 10, dngSharp 0.2.2 (`DngRenderer.BuildInputs`, `HdrToneMapper.EvaluateCurve`, `Stage3Renderer.SrgbGamma/SrgbLinear`, `DngCameraProfile.CopyForEdit`), xUnit, DevelopFit (M3).

**Spec:** `docs/superpowers/plans/2026-12-21-roadmap.md` (row M4), `TODO.md` Focus B (slider table rows Contrast2012, Whites/Blacks, Highlights/Shadows "phase 1: global curve"), `docs/develop-baseline-2026-12.md` (the M3 ΔE baseline this must beat).

## Global Constraints

- Default output must not change: M1 golden tests pass unchanged; with `--xmp-develop` and all five sliders at 0 (or absent) the output is byte-identical to M3's.
- Never modify or write into `H:\git\dngSharp`; never run git there.
- Never silently ignore a setting: a tone slider that is active and not applied (HDR profile, no profile) stays in `DevelopPlan.Unapplied` and gets a note; when applied it leaves `Unapplied` in the same change.
- The GPU must accept every plan this milestone produces for an SDR profile with linear-encoded tables (`GpuDngRenderBackend.CanRender` true); GPU vs CPU within 2 codes.
- Coefficients live only in `DevelopTuning.Known` (no literals in the curve code).
- `dotnet build Mige.slnx`: 0 warnings. `dotnet test Mige.slnx`: all pass, including `CameraRawClosureTests`.
- Commit trailer: `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`. Never push.

## Review Focus

- Extreme combinations (`--set Whites2012=100 Blacks2012=-100 Contrast2012=100 ...`): the curve stays in [0, 1] and non-decreasing; no NaN, no banding inversion.
- The opposite signs the reference set never uses (Highlights > 0, Shadows < 0): the curve family is defined for both signs and has a test each, even though the fit only sees one.
- A profile with no tone curve (ACR3 default) and an output-referred file (identity base): the composed curve uses dngSharp's own base choice, proven by the identity-curve render test on both kinds.
- A file with a look that has its own curve: the look's curve still runs after the slider curve (dngSharp composes it after the profile's `ToneCurve`).
- `--set Contrast2012=0` on a file whose XMP has Contrast2012=+5: no override from that slider, and nothing reported for it.

---

## File Structure

- `src/Mige.Codecs.Dng/Develop/Tone/ToneSliders.cs` — the five-slider curve on gamma values.
- `src/Mige.Codecs.Dng/Develop/Tone/ProfileToneCurve.cs` — composition with the base curve, sampling into a profile copy.
- `src/Mige.Codecs.Dng/Develop/DevelopTuning.cs` — `Tone.*` parameters (and `Fit.Probe` removed).
- `src/Mige.Codecs.Dng/Develop/DevelopRenderer.cs` — wiring, applied set, HDR rule.
- `tests/Mige.Tests/Develop/Tone/*` — tests.

### Task 1: The slider curve

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/Tone/ToneSliders.cs`
- Modify: `src/Mige.Codecs.Dng/Develop/DevelopTuning.cs`
- Test: `tests/Mige.Tests/Develop/Tone/ToneSlidersTests.cs`

**Interfaces:**
- Consumes: `DevelopSettings.GetDouble(name, default)`, `DevelopTuning` (M3).
- Produces:
  - `public static Func<double, double>? ToneSliders.Build(DevelopSettings settings, DevelopTuning tuning)` — null when all five are 0 or absent.
  - `internal static double ToneSliders.Bump(double x, double a, double e)` — the sin² bump below; M5 (vibrance skin protection) and M8 (parametric regions) reuse it.
  - `public static readonly IReadOnlyList<string> ToneSliders.Names = ["Contrast2012", "Highlights2012", "Shadows2012", "Whites2012", "Blacks2012"]`.
  - `DevelopTuning.Known` gains, removing `Fit.Probe` (and M3's tests that name it switch to `Tone.ContrastStrength`):

| Name | Default | Min | Max |
|---|---|---|---|
| `Tone.WhitesStrength` | 0.25 | 0 | 1 |
| `Tone.WhitesPower` | 3 | 1 | 8 |
| `Tone.BlacksStrength` | 0.12 | 0 | 1 |
| `Tone.BlacksPower` | 4 | 1 | 8 |
| `Tone.ShadowsStrength` | 0.15 | 0 | 0.5 |
| `Tone.ShadowsEnd` | 0.6 | 0.2 | 1 |
| `Tone.HighlightsStrength` | 0.15 | 0 | 0.5 |
| `Tone.HighlightsStart` | 0.4 | 0 | 0.8 |
| `Tone.ContrastStrength` | 0.5 | 0 | 2 |
| `Tone.ContrastPivot` | 0.46 | 0.2 | 0.8 |

- The curve (x, y in sRGB-gamma [0, 1]; each slider value divided by 100, so in [−1, 1]; applied in this order, each to the previous result):
  1. Blacks b: `x + BlacksStrength·b·(1−x)^BlacksPower`
  2. Whites w: `x + WhitesStrength·w·x^WhitesPower`
  3. Shadows s: `x + ShadowsStrength·s·bump(x, 0, ShadowsEnd)`
  4. Highlights h: `x + HighlightsStrength·h·bump(x, HighlightsStart, 1)`
  5. Contrast c, pivot p, g = 2^(ContrastStrength·c): `p·(x/p)^g` for x < p, `1 − (1−p)·((1−x)/(1−p))^g` otherwise (x clamped to [0, 1] first).
  Then clamp to [0, 1]. `bump(x, a, e) = sin²(π·(x−a)/(e−a))` for a ≤ x ≤ e, else 0. `Build` returns a function over a 4097-entry table (uniform in x, linear interpolation) made monotone by a running maximum, so the result is non-decreasing whatever the coefficients.

- [ ] **Step 1: Write the failing tests**

```csharp
static Func<double,double> Curve(string xmpAttrs) => ToneSliders.Build(Xmp(xmpAttrs), DevelopTuning.Defaults)!;

[Fact] public void All_zero_is_null() => Assert.Null(ToneSliders.Build(Xmp("""crs:Contrast2012="0" """), DevelopTuning.Defaults));
[Fact] public void Shadows_lift_darks_and_leave_highlights() { var f = Curve("""crs:Shadows2012="+100" """); Assert.True(f(0.25) > 0.25); Assert.Equal(0.9, f(0.9), 9); }
[Fact] public void Negative_shadows_darken_darks() { var f = Curve("""crs:Shadows2012="-100" """); Assert.True(f(0.25) < 0.25); }
[Fact] public void Highlights_darken_brights_and_leave_darks() { var f = Curve("""crs:Highlights2012="-100" """); Assert.True(f(0.8) < 0.8); Assert.Equal(0.2, f(0.2), 9); Assert.Equal(1.0, f(1.0), 9); }
[Fact] public void Positive_highlights_brighten_brights() { var f = Curve("""crs:Highlights2012="+100" """); Assert.True(f(0.8) > 0.8); }
[Fact] public void Whites_and_blacks_move_the_ends() { Assert.True(Curve("""crs:Whites2012="+100" """)(0.9) > 0.9); Assert.True(Curve("""crs:Blacks2012="-100" """)(0.1) < 0.1); }
[Fact] public void Contrast_keeps_the_pivot_and_steepens() { var f = Curve("""crs:Contrast2012="+100" """); Assert.Equal(0.46, f(0.46), 3); Assert.True(f(0.25) < 0.25); Assert.True(f(0.75) > 0.75); }
[Fact] public void Any_combination_stays_in_range_and_non_decreasing() { /* seeded Random(4), 200 combos of the five in [-100,100]; sample 1001 x; assert 0<=y<=1, y[i+1]>=y[i] */ }
```

- [ ] **Step 2: Run to verify they fail** — `dotnet test tests/Mige.Tests --filter ToneSlidersTests`.
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass**; `dotnet test Mige.slnx`.
- [ ] **Step 5: Commit** — `dng: the global tone slider curve (Contrast, Highlights, Shadows, Whites, Blacks)`.

### Task 2: Compose with the profile's base curve

**Files:**
- Create: `src/Mige.Codecs.Dng/Develop/Tone/ProfileToneCurve.cs`
- Test: `tests/Mige.Tests/Develop/Tone/ProfileToneCurveTests.cs`

**Interfaces:**
- Produces: `public static DngCameraProfile ProfileToneCurve.WithGammaCurve(PreparedNegative n, RenderSettings settings, Func<double, double> gammaCurve)` — a `CopyForEdit()` of `settings.ProfileOverride ?? n.Profile` whose `ToneCurve` is 1025 points `(x_i, y_i)` with `x_i = SrgbLinear(i/1024)` and `y_i = SrgbLinear(clamp(gammaCurve(SrgbGamma(clamp(base(x_i))))))`, where `base(x) = HdrToneMapper.EvaluateCurve(x, DngRenderer.BuildInputs(n, settings).CurvePoints)`. y made non-decreasing by running maximum; first point (0, ≥0), last x = 1. Throws `InvalidOperationException` when the profile is null (the caller checks first).
- This is how the base reproduces dngSharp's choice (profile curve, ACR3, or identity for output-referred files) without Mige re-implementing it; the test below is what proves the sampling is fine enough.

- [ ] **Step 1: Write the failing tests**

```csharp
[GoldenTheory]
[InlineData("21_orientation_1")]          // profile with ACR3 default curve
[InlineData("16_synthetic_rgbtables_background")]
[InlineData("<an output-referred golden sample: pick one whose profile has no curve and IsHdrOutput false; name it in the test>")]
public void Identity_curve_renders_as_the_plain_render(string sample)
{
    var n = Prepare(sample);
    var plain = DngRenderer.RenderRgb8(n, new RenderSettings());
    var over = DngRenderer.RenderRgb8(n, new RenderSettings { ProfileOverride = ProfileToneCurve.WithGammaCurve(n, new RenderSettings(), x => x) });
    Assert.True(ImageDiff.Compare(plain, over).Max <= 1);
}

[GoldenFact] public void A_brightening_curve_brightens_the_render() { /* gammaCurve x => Math.Sqrt(x): mean of over > mean of plain */ }
[GoldenFact] public void The_source_profile_is_not_changed() { /* n.Profile.ToneCurve reference and contents unchanged after the call */ }
```

  The third `InlineData` must name a real sample before the test is committed; the implementer picks it from `tests\golden` by checking the profile (record the choice in the report). If none of the 31 is output-referred, drop the row and say so.
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.** If the identity test exceeds 1 code, raise the point count (2049, then 4097) before anything else, and record the count used.
- [ ] **Step 4: Run to verify they pass.**
- [ ] **Step 5: Commit** — `dng: compose a gamma-space curve with the profile's base tone curve`.

### Task 3: Wire into the plan, report what is left

**Files:**
- Modify: `src/Mige.Codecs.Dng/Develop/DevelopRenderer.cs`, `README.md` (Camera Raw section: tone sliders move from Reported to Applied, with the HDR caveat), `.github/copilot-instructions.md` (hook 2 example: tone sliders)
- Test: `tests/Mige.Tests/Develop/Tone/ToneDevelopTests.cs`

**Interfaces:**
- Consumes: Tasks 1–2; `DngRenderer.IsHdrOutput(n, settings)`.
- Produces: in `Plan`, after the look is resolved: when `ToneSliders.Build` is not null:
  - SDR output and a profile present → `renderSettings = renderSettings with { ProfileOverride = ProfileToneCurve.WithGammaCurve(negative, renderSettings, curve) }` and the five `ToneSliders.Names` count as applied (they never reach `Unapplied`, including as overrides).
  - HDR output → not applied; the active ones stay in `Unapplied`; note `"tone sliders not applied: HDR profile"`.
  - No profile → not applied; note `"tone sliders not applied: no camera profile"`.
- The "applied" set in `DevelopRenderer` is one place (the set that already holds `Exposure2012`); extend it rather than special-casing.

- [ ] **Step 1: Write the failing tests** — `Tone_sliders_give_a_profile_override_and_are_not_reported`, `All_zero_gives_no_override` (`plan.Settings.ProfileOverride` null), `Override_to_zero_wins_over_xmp` (`--set Contrast2012=0` path via `DngDecodeOptions.Overrides`, XMP has `+5`, only Contrast set → no override, `Unapplied` empty), `Hdr_profile_reports_and_notes` (a crafted plan on an HDR golden sample if one exists, else a negative whose profile copy has `DynamicRange = HighDynamicRange`), `Gpu_accepts_and_matches_cpu_within_2_codes` (`[GpuTheory]`, `21_orientation_6` with a sidecar setting all five to the reference-set medians: Contrast +5, Highlights −60, Shadows +50, Whites +10, Blacks −30; assert `gpu.CanRender(prepared, plan.Settings)` and max diff ≤ 2), `Decode_with_tone_sliders_differs_from_without` (pixels not equal).
- [ ] **Step 2: Run to verify they fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Run to verify they pass**; `dotnet test Mige.slnx` — `CameraRawClosureTests` must still pass (the five are applied names now; nothing new is unclassified).
- [ ] **Step 5: Commit** — `dng: apply the tone sliders as a profile tone curve on GPU and CPU`.

### Task 4: Fit and measure

**Files:**
- Modify: `src/Mige.Codecs.Dng/Develop/DevelopTuning.cs` (fitted defaults), `docs/develop-baseline-2026-12.md`, `TODO.md`, `docs/superpowers/plans/2026-12-21-roadmap.md`

- [ ] **Step 1: Fit** (Release build):

```
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m4-fit --limit 48 --proxy 4
  --fit Tone.ContrastStrength,Tone.ContrastPivot,Tone.HighlightsStrength,Tone.HighlightsStart,Tone.ShadowsStrength,Tone.ShadowsEnd,Tone.WhitesStrength,Tone.WhitesPower,Tone.BlacksStrength,Tone.BlacksPower
  --iterations 3
```

  Restrict to cases whose group contains `Contrast2012` and whose `Hdr` is False (add `--group-contains <name>` and `--sdr-only` to DevelopFit in this step if M3 did not: both filter the selection before `--limit`; test each with one row in `RunnerTests`).
  `--limit` is per "+" group, not a total: `--limit 48` over the groups with `Contrast2012` selects about 92 files (about 1.5 GB at `--proxy 4`).
  Expected: `fit.md` objective decreasing pass over pass.
- [ ] **Step 2: Set the fitted values** as the `Default`s in `DevelopTuning.Known` (rounded to 3 significant figures). Any value that lands on its `Min` or `Max` is widened once and refitted; if it lands on the bound again, keep it and say so in the baseline doc.
- [ ] **Step 3: Full-size run** — `DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m4-final`. Expected:
  - group(s) with the tone sliders: mean `MeanDeltaE` lower than the M3 baseline for the same group;
  - every group without tone sliders: identical to M3 (the renders are byte-identical; any difference is a bug — stop and fix).
- [ ] **Step 4: Record** — `docs/develop-baseline-2026-12.md` gets an "M4: global tone" section: fit command, `fit.md` final values, before/after table per group, five worst files, and the limits: fitted on Highlights < 0 / Shadows > 0 only; the local (edge-aware) Highlights/Shadows of PV2012 is M9. Tick the tone item in `TODO.md`; roadmap row M4 links this plan.
- [ ] **Step 5: `dotnet test Mige.slnx`, then commit** — `dng: fitted tone slider coefficients; M4 baseline` with `fit.md`'s final `--tune` line in the message body.
