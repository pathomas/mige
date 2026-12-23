# Camera Raw develop baseline (M2, M3, M4)

Measured 2026-12-22, code at commit `6c77ea7`, on the GPU (RTX 3060).
These are the numbers M4 set out to beat; the ΔE2000 figures for the same set
are in the M3 section, and M4's result is in the section after it.

## Method

- Reference set: `H:\git\dngSharp\tests\testdata` (read only), 266 DNGs with
  embedded Camera Raw XMP. The reference for each is Camera Raw's JPEG
  `<name>.jpg`; dngSharp's `*.cpu.test.jpg` and `*.gpu.test.jpg` are ignored.
- Release build of the CLI, converting the whole set to PNG twice: plain, and
  with `--xmp-develop`. All 266 converted both times (24:41 and 22:50). The two
  command lines, with `<scratch>` a scratch folder outside the reference set:

  ```
  src\Mige.Cli\bin\Release\net10.0\mige.exe "H:/git/dngSharp/tests/testdata/*.dng" <scratch>/plain --format png
  src\Mige.Cli\bin\Release\net10.0\mige.exe "H:/git/dngSharp/tests/testdata/*.dng" <scratch>/develop --format png --xmp-develop
  ```
- Metric: mean absolute difference from the reference over all pixels and RGB
  channels, in 8-bit codes (lower is better). Renders and references were both
  decoded to 8-bit RGB as stored, with no colour conversion between them. A group's figure is the mean of
  its files. A size difference of 1 pixel is allowed (the overlap is
  compared); anything larger is skipped.
- Most references are cropped, so before comparing, the plain render was given
  the same straight crop as the develop render (`CropStep` with the file's XMP
  values). "Plain" therefore measures everything except the crop. Without
  this only 11 files could be compared both ways.
- "Tone sliders" means any of `Contrast2012`, `Highlights2012`,
  `Shadows2012`, `Whites2012`, `Blacks2012` is active in the embedded XMP, as
  decided by `CameraRawDefaults.IsActive` on those five names (for them:
  present and non-zero).
- "Closer / further" counts files whose develop figure is strictly lower /
  strictly higher than the plain one; any difference counts.

## Files

- Compared: 247 (236 of them cropped).
- Skipped for size: 1, `IMG_0931-HDR-Enhanced-SR` (reference 7873x11809,
  render 3936x5904: the reference is a Super Resolution export at twice the
  size).
- No reference JPEG: 18.

## Results

| Group | Files | Plain | `--xmp-develop` | Develop closer / further |
|---|---|---|---|---|
| (a) no tone sliders | 75 | 16.57 | 16.91 | 18 / 41 |
| (b) tone sliders | 172 | 34.53 | 25.39 | 133 / 39 |
| all | 247 | 29.08 | 22.81 | 151 / 80 |

The remaining files in a row score the same both ways. `Exposure2012` is non-zero in none
of group (a) and in 167 files of group (b).

The 11 uncropped files alone, where no crop was added to the plain render:

| Group | Files | Plain | `--xmp-develop` |
|---|---|---|---|
| (a) no tone sliders | 2 | 7.63 | 8.07 |
| (b) tone sliders | 9 | 25.92 | 20.52 |

## Five worst files per group (by `--xmp-develop`)

(a) no tone sliders:

| File | Plain | Develop |
|---|---|---|
| IMG_8137-HDR | 21.50 | 23.83 |
| IMG_8134-HDR | 21.23 | 23.41 |
| IMG_8131-HDR | 20.62 | 22.42 |
| IMG_8719-HDR-Pano | 20.74 | 22.12 |
| IMG_8125-HDR | 21.38 | 21.38 |

(b) tone sliders:

| File | Plain | Develop |
|---|---|---|
| IMG_0926-HDR | 114.29 | 102.75 |
| IMG_0911-HDR | 108.94 | 92.60 |
| IMG_0914-HDR | 106.50 | 90.47 |
| IMG_0923-HDR | 99.82 | 87.97 |
| IMG_0950-HDR | 117.36 | 86.23 |

## Reading the numbers

- 235 of the 247 compared files are HDR merges (`-HDR` in the name), so the
  results mostly describe those.
- The worst file, `IMG_0926-HDR`, was checked by eye: both renders are far
  brighter than the reference, with the sky burnt out. Cause unknown; it may
  be in the base render (HDR handling or baseline exposure), since plain is
  just as far off.
- Group (a) gets slightly worse with `--xmp-develop` (16.57 to 16.91; 41 files
  worse, 18 better). Not investigated, but the lead is the look: in group (a)
  no exposure is applied, so the look (and the crop, which both renders share)
  is the only difference between develop and plain.

## M3: ΔE2000 baseline

Measured 2026-12-22 with `tools/DevelopFit` (see
[`develop-fit.md`](develop-fit.md)) at commit `12e7a9f`, on the GPU
(RTX 3060), all 266 files at full size (9 minutes):

```
tools\DevelopFit\bin\Release\net10.0\DevelopFit.exe H:\git\dngSharp\tests\testdata --out <scratch>\m3-baseline --gpu auto
```

247 compared, 1 skipped for size (`IMG_0931-HDR-Enhanced-SR`), 18 without a
reference, none failed. 4 of the compared files have local adjustments and
are excluded from the figures below (`IMG_1932-Enhanced-NR`,
`IMG_1952-Enhanced-NR`, `IMG_9564-HDR`, `IMG_9569-HDR`), so "all" is over 243.

The five largest groups and "all" (group names are spelled out as the tool
writes them; lower is better, except `DetailRatio`, where 1 is the target):

| Group | Files | MeanDeltaE | P99DeltaE | MeanAbs | DetailRatio |
|---|---:|---:|---:|---:|---:|
| Exposure2012+Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Saturation+Look | 123 | 9.1138 | 20.7382 | 26.5881 | 0.241 |
| Look | 59 | 6.2023 | 13.9898 | 16.5983 | 0.2572 |
| Exposure2012+Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Look | 38 | 9.3546 | 31.3211 | 23.7571 | 0.2449 |
| none | 16 | 6.5383 | 12.7063 | 18.0523 | 0.2142 |
| Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Saturation+Look | 5 | 3.9966 | 11.44 | 10.1829 | 0.1879 |
| all | 243 | 8.1454 | 20.03 | 22.7399 | 0.2429 |

- `Hdr=True` rows: none of 266. The `-HDR` files are merges, but none of them
  renders as HDR output.
- `RefColorSpace`: sRGB for all 248 references; no other colour space.
- No proxies (a plain run), no sidecar notes.

**Against M2:** "all" `MeanAbs` is 22.74, within 0.5 of M2's 22.81. The whole
difference is the 4 excluded files: the mean over all 247 compared rows of
`results.csv` is 22.81, and M2's split by tone sliders comes out the same
too (16.91 for 75 files without, 25.39 for 172 with). Over the same 247 files
`MeanDeltaE` is 8.19 and `P99DeltaE` 20.38.

`DetailRatio` of about 0.24 means the renders carry about a quarter of the
references' Laplacian energy. Sharpening, which Mige does not apply yet (M6),
is the likely cause; not verified.

## M4: global tone

Measured 2026-12-23 on the GPU (RTX 3060). The five tone sliders are applied as
one global curve. **M4 does not beat the M3 baseline over the whole set:** "all"
`MeanDeltaE` goes from 8.1454 to 8.2195, and the 168 files with tone sliders
from 8.9808 to 9.0880. The files without a lens profile improve; those with one
get worse (see "Lens-profile files").

### Fit

Six coefficients were fitted; `Tone.ContrastStrength`, `Tone.ContrastPivot`,
`Tone.WhitesStrength` and `Tone.WhitesPower` were held at their hand-set
values (see "Candidates not taken").

```
tools\DevelopFit\bin\Release\net10.0\DevelopFit.exe H:\git\dngSharp\tests\testdata --out <scratch>\m4-fit-C
  --group-contains Contrast2012 --sdr-only --exclude-setting LensProfileEnable --limit 48 --proxy 4
  --fit Tone.HighlightsStrength,Tone.HighlightsStart,Tone.ShadowsStrength,Tone.ShadowsEnd,Tone.BlacksStrength,Tone.BlacksPower
  --iterations 3
  --tune Tone.HighlightsStrength=0.157501 --tune Tone.HighlightsStart=0.566563 --tune Tone.ShadowsStrength=0.0566878
  --tune Tone.ShadowsEnd=0.613302 --tune Tone.BlacksStrength=0.121506 --tune Tone.BlacksPower=1.02174
```

The `--tune` values are the starting point, taken from an earlier fit of all ten.
67 files were fitted. `fit.md`:

    Start: Tone.HighlightsStrength=0.157501, Tone.HighlightsStart=0.566563, Tone.ShadowsStrength=0.0566878, Tone.ShadowsEnd=0.613302, Tone.BlacksStrength=0.121506, Tone.BlacksPower=1.02174; objective 8.5505
    Pass 1: Tone.HighlightsStrength=0.202586, Tone.HighlightsStart=0.549534, Tone.ShadowsStrength=0.0597934, Tone.ShadowsEnd=0.581729, Tone.BlacksStrength=0.145898, Tone.BlacksPower=0.274069; objective 8.2325
    Pass 2: Tone.HighlightsStrength=0.167184, Tone.HighlightsStart=0.553554, Tone.ShadowsStrength=0.0886171, Tone.ShadowsEnd=0.605262, Tone.BlacksStrength=0.183446, Tone.BlacksPower=0.274069; objective 8.1061
    Pass 3: Tone.HighlightsStrength=0.156541, Tone.HighlightsStart=0.569048, Tone.ShadowsStrength=0.103326, Tone.ShadowsEnd=0.618271, Tone.BlacksStrength=0.204732, Tone.BlacksPower=0.274069; objective 8.0661

    Reproduce with:

    --tune Tone.BlacksPower=0.274069 --tune Tone.BlacksStrength=0.204732 --tune Tone.HighlightsStart=0.569048 --tune Tone.HighlightsStrength=0.156541 --tune Tone.ShadowsEnd=0.618271 --tune Tone.ShadowsStrength=0.103326

The defaults are these values to 3 significant figures. `Tone.BlacksPower`'s
minimum was widened once, from 1 to 0.25, and the fit landed on it again
(within the search's 1% of range); it is kept there.

On the 67 fitted files at full size, mean `MeanDeltaE` goes from 8.867 (M3) to
8.485.

### Results

The full-size run, with the same command as M3 and `--out <scratch>\m4-final`.
Each cell is M3 -> M4. All 93 rows without a tone slider have the same status,
size and metrics as at M3.

| Group | Files | MeanDeltaE | P99DeltaE | MeanAbs | DetailRatio |
|---|---:|---:|---:|---:|---:|
| Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Saturation+Look | 5 | 3.9966 -> 3.8678 | 11.44 -> 12.16 | 10.1829 -> 8.8885 | 0.1879 -> 0.2017 |
| Exposure2012+Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Look | 38 | 9.3546 -> 9.8921 | 31.3211 -> 30.9263 | 23.7571 -> 25.0233 | 0.2449 -> 0.2839 |
| Exposure2012+Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Saturation+Look | 123 | 9.1138 -> 9.1016 | 20.7382 -> 20.913 | 26.5881 -> 25.4529 | 0.241 -> 0.2932 |
| Exposure2012+Highlights2012+Shadows2012+Look | 2 | 6.1554 -> 6.0275 | 20.2 -> 18.2 | 16.8177 -> 15.723 | 0.2633 -> 0.2495 |
| Look | 59 | 6.2023 | 13.9898 | 16.5983 | 0.2572 |
| none | 16 | 6.5383 | 12.7063 | 18.0524 | 0.2142 |
| tone sliders | 168 | 8.9808 -> 9.088 | 22.8488 -> 22.8851 | 25.3432 -> 24.7469 | 0.2406 -> 0.2879 |
| no tone sliders | 75 | 6.274 | 13.716 | 16.9085 | 0.248 |
| all | 243 | 8.1454 -> 8.2195 | 20.03 -> 20.0551 | 22.7399 -> 22.3277 | 0.2429 -> 0.2756 |

Of the 168 tone-slider files, 91 have a lower `MeanDeltaE` than at M3 and 77 a
higher one.

### Lens-profile files

Mige does not apply lens corrections (it reports `LensProfileEnable` as not
applied). The files that have one get worse with the tone curve, while the
others improve, including the non-lens files of the 38-file group that gets
worse as a whole. This is accepted for M4.

| Tone-slider files | Files | M3 MeanDeltaE | M4 MeanDeltaE |
|---|---:|---:|---:|
| with `LensProfileEnable` | 45 | 8.4383 | 9.6089 |
| without | 123 | 9.1792 | 8.8975 |
| 38-file group, with `LensProfileEnable` | 22 | 9.9885 | 11.2569 |
| 38-file group, without | 16 | 8.4829 | 8.0155 |

### Five worst files

No tone sliders (unchanged from M3): `IMG_8563-HDR` 9.83, `IMG_8569-HDR` 9.53,
`IMG_8572-HDR` 9.36, `IMG_8566-HDR` 9.31, `IMG_9359-HDR` 7.85.

Tone sliders (M3 -> M4):

| File | MeanDeltaE |
|---|---|
| IMG_0926-HDR | 29.06 -> 28.53 |
| IMG_0911-HDR | 26.32 -> 26.10 |
| IMG_0914-HDR | 25.75 -> 25.64 |
| IMG_0950-HDR | 25.65 -> 25.24 |
| IMG_0923-HDR | 24.98 -> 24.92 |

### Candidates not taken

Both fitted all ten coefficients on the same selection and were run at full size.

| | "all" | tone sliders | tone, lens profile | tone, no lens profile |
|---|---:|---:|---:|---:|
| M3 | 8.1454 | 8.9808 | 8.4383 | 9.1792 |
| A: original bounds | 7.9712 | 8.7288 | 9.4873 | 8.4513 |
| B: bounds widened | 7.5919 | 8.1803 | 9.8113 | 7.5836 |
| C: taken | 8.2195 | 9.088 | 9.6089 | 8.8975 |

- **A** (`ContrastStrength` 0.00621, `WhitesStrength` 0.00311) leaves two
  sliders doing next to nothing while they count as applied.
- **B** (`ContrastStrength` -0.450, `WhitesStrength` -0.286) reverses them:
  Contrast +N would flatten and Whites +N would darken.
- `Contrast2012` only spans +4 to +7 in the set, so it cannot determine a
  contrast coefficient.

Both score better than C, so the hand-set contrast or whites values are
probably too strong, or the fit of those two is absorbing another error in the
base render. Not established; it needs the single-slider exports.

### Limits

- Fitted on `Highlights2012` < 0 and `Shadows2012` > 0 only; the other signs
  use the same curves, mirrored, and are not measured. `Blacks2012` is negative
  in every file, too.
- `Contrast2012` and `Whites2012` are not fitted.
- The curve is global. Camera Raw's local (edge-aware) Highlights and Shadows
  of process version 2012 are M9.
