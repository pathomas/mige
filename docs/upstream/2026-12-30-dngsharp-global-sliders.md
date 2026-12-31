# `lightroom-basic-sliders`: Mige's global tone and colour sliders, measured, as a route

Draft issue for dngSharp, for Mige's [#26](https://github.com/pathomas/mige/issues/26). It answers the open
question of the TODO item `lightroom-basic-sliders` ("approximate all sliders fitted to the references, global
sliders first, or another route"): Mige has built the "global sliders first" route on dngSharp's public API and
measured it on dngSharp's own reference set.

**Status:** posted 2026-12-31 as https://github.com/pathomas/dngSharp/issues/26.

**Version:** DngSharp.Dng.Sdk and DngSharp.Dng.Sdk.Gpu 0.2.3; Mige at `cc9e81a`.

## What is offered

Seven Camera Raw sliders, as two edits of a copy of the camera profile. The render itself is not changed, so the
CPU and the GPU backend both run them, and a render without them stays native.

| Sliders | Mige source (`src/Mige.Codecs.Dng/Develop`) | How it reaches the render |
|---|---|---|
| `Contrast2012`, `Highlights2012`, `Shadows2012`, `Whites2012`, `Blacks2012` | `Tone/ToneSliders.cs` (86 lines) | One curve on sRGB-gamma values, put after the profile's base tone curve as `DngCameraProfile.ToneCurve` of a `CopyForEdit()` copy (`Tone/ProfileToneCurve.cs`, 57 lines), rendered through `RenderSettings.ProfileOverride` |
| `Vibrance`, `Saturation` | `Color/ColorSliders.cs` (48 lines) | One saturation scale per hue and saturation, composed into the profile's `LookTable` (`Color/LookTableBuilder.cs`, 124 lines) of the same copy |

Both use only public members of 0.2.3 (`DngRenderer.BuildInputs`, `HdrToneMapper.EvaluateCurve`,
`Stage3Renderer.SrgbLinear` and `SrgbGamma`, `DngCameraProfile.CopyForEdit`, `HueSatMap`). The code is short and
has no other dependency of Mige than the slider values and the coefficients, so it can be copied.

### Tone curve

With each slider as its value / 100 (clamped to -1..1), for x in [0, 1] in sRGB gamma, in this order:

```
x += BlacksStrength     * blacks     * (1 - x)^BlacksPower
x += WhitesStrength     * whites     * max(x, 0)^WhitesPower
x += ShadowsStrength    * shadows    * bump(x, 0, ShadowsEnd)
x += HighlightsStrength * highlights * bump(x, HighlightsStart, 1)
x  = clamp(x, 0, 1)
g  = 2^(ContrastStrength * contrast)
x  = x < Pivot ? Pivot * (x / Pivot)^g : 1 - (1 - Pivot) * ((1 - x) / (1 - Pivot))^g
```

`bump(x, a, e)` is `sin²(π (x - a) / (e - a))` inside [a, e] and 0 outside. The curve is made non-decreasing with a
running maximum over a table of 4097 entries.

| Coefficient | Value | | Coefficient | Value |
|---|---:|---|---|---:|
| `BlacksStrength` | 0.124612 | | `BlacksPower` | 1.02 |
| `WhitesStrength` | 0.17029 | | `WhitesPower` | 1.02 |
| `ShadowsStrength` | 0.0983006 | | `ShadowsEnd` | 0.874 |
| `HighlightsStrength` | 0.0582406 | | `HighlightsStart` | 0.861 |
| `ContrastStrength` | 0.36068 | | `ContrastPivot` | 0.798 |

### Saturation scale

For a table cell of hue h (degrees) and saturation s, with `vibrance` and `saturation` as value / 100:

```
amount = vibrance > 0 ? vibrance^VibrancePower : vibrance
skin   = 1 - VibranceSkinProtect * bump(h, 15, 55)
scale  = max(0, 1 + SaturationStrength * saturation)
       * max(0, 1 + VibranceStrength * amount * max(0, 1 - s)^VibranceFalloff * skin)
```

`SaturationStrength` 1.0, `VibranceStrength` 1.4 (1.0 below 0, not fitted), `VibrancePower` 2, `VibranceFalloff`
0.996, `VibranceSkinProtect` 0.249. Hue and value are left alone. The grid is at least 90 hues by 16 saturations
and keeps every node of an existing look table.

## Measured

Mean ΔE2000 against the Camera Raw JPEGs of `tests/testdata`, with Mige's `tools/DevelopFit`, on 2026-12-30. The
files: those with `Shadows2012` in their settings, rendered as SDR, without `LensProfileEnable` (Mige applies no
lens correction), duplicates left out: 116 files. Renders at a quarter of the size (`--proxy 4`), each proxy
checked against its full-size render. Everything else of Mige's develop render (exposure, look, HDR edit, crop,
detail) is on in every row.

| Render | Mean ΔE2000 | P99 ΔE2000 | Mean abs. 8-bit code |
|---|---:|---:|---:|
| The five tone sliders set to 0 | 6.1757 | 15.39 | 16.04 |
| Tone sliders as the global curve only | 5.0346 | 13.24 | 11.93 |
| The same, `Vibrance` and `Saturation` set to 0 | 5.0705 | 13.30 | 11.94 |
| Mige's default: part of Highlights and Shadows in a local step | 4.7219 | 13.34 | 11.28 |

So the global tone curve takes 1.14 of 6.18 off, the two colour sliders 0.04, and a local Highlights/Shadows step
a further 0.31.

The commands (the three runs differ in the last line):

```
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch> --group-contains Shadows2012 --sdr-only
  --exclude-setting LensProfileEnable --proxy 4 --memory-budget 16 --sweep Local.ToneBlend=0:0.73954:0.73954
  (nothing more) | --set Contrast2012=0 --set Highlights2012=0 --set Shadows2012=0 --set Whites2012=0 --set Blacks2012=0
  | --set Vibrance=0 --set Saturation=0
```

`Local.ToneBlend` 0 is the global curve alone; 0.73954 is Mige's default.

## Limits

- The coefficients were fitted together with Mige's local step (the last fit: 116 files, 2026-12-29), not for the
  global curve alone. A fit for the global curve alone should score better than 5.03; it has not been run with the
  present base render. Mige's earlier global-only values were `HighlightsStrength` 0.158, `ShadowsStrength` 0.0567,
  `HighlightsStart` 0.567, `ShadowsEnd` 0.613, `BlacksStrength` 0.122, on another base render.
- The reference set covers a narrow range: `Contrast2012` +4 to +7, `Vibrance` +8 to +15, `Saturation` -5 to +3,
  and most files are HDR merges. `Contrast2012` and `Whites2012` move along a flat valley with the other
  coefficients, so their single values mean little.
- Positive `Vibrance` follows two Camera Raw exports of that slider alone (+50 and +100), not the reference set,
  and that costs on the set: with the earlier fit to the set (strength 1.8, in proportion to the slider) its 160
  files with `Vibrance` scored 5.18 where they now score 5.46 (Mige `ad53c0a`). The earlier fit made up for a
  saturation shortfall that is not Vibrance. This is probably why the colour sliders gain so little above (not measured). Negative
  `Vibrance` is not fitted.
- SDR only: the curve is on gamma values in [0, 1] and is refused for an HDR (overrange) profile. Both edits need a
  camera profile to carry them.
- The numbers above are with Mige's base render, which differs from dngSharp's `-xmp-look` render: a negative
  `Exposure2012` is split (0.65 as a linear gain with highlight recovery, the rest native), an HDR edit gets an SDR
  curve, and a look without a point curve takes the installed preset's. On dngSharp's render the gain will differ.
- The tone curve is composed into the profile's curve at 1025 points evenly spaced in gamma, so a look's curve
  still comes after it, as dngSharp places it.

## Suggested use

1. Under the decided `-xmp-develop` flag, build the two edits from the file's `crs:` values and render with the
   edited profile copy. Default renders stay native.
2. Refit the ten tone coefficients for the global curve alone on dngSharp's own render, with the files that have a
   lens profile left out.
3. Leave Highlights and Shadows global at first. The local part needs an edge-aware filter after the render, which
   is a larger step and CPU only in Mige.
