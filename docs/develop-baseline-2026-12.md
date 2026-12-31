# Camera Raw develop baseline (M2 to M9)

Measured 2026-12-22, code at commit `6c77ea7`, on the GPU (RTX 3060).
These are the numbers M4 set out to beat; the ΔE2000 figures for the same set
are in the M3 section, and M4's result is in the section after it.

The current distance to Camera Raw (ΔE2000, mean over the compared files) is
4.5497 on 243 files, after "M23: local tone refit and a smaller halo" at the
end. Before M23 it was 4.5744.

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

Measured 2026-12-23, code at commit `f753ebc` (whose `Tone.*` defaults are Pass 3
below to 3 significant figures), on the GPU (RTX 3060). The five tone sliders are
applied as one global curve. Over the whole set "all" `MeanDeltaE` goes from
8.1454 (M3) to 7.9712, and the 168 files with tone sliders from 8.9808 to 8.7288.
The files without a lens profile improve; those with one get worse (see
"Lens-profile files").

**`Contrast2012` and `Whites2012` currently have almost no effect.** Their
strengths fitted to near zero (0.0062 and 0.0031), although both count as
applied. The most likely reason is a bias in the base render that these two
sliders absorb: a fit allowed to go below zero reverses both and scores much
better (B below). This is not verified. `Contrast2012` also only spans +4 to +7
in the set, so the set says little about it.

### Fit

```
tools\DevelopFit\bin\Release\net10.0\DevelopFit.exe H:\git\dngSharp\tests\testdata --out <scratch>\m4-fit
  --group-contains Contrast2012 --sdr-only --exclude-setting LensProfileEnable --limit 48 --proxy 4
  --fit Tone.ContrastStrength,Tone.ContrastPivot,Tone.HighlightsStrength,Tone.HighlightsStart,Tone.ShadowsStrength,Tone.ShadowsEnd,Tone.WhitesStrength,Tone.WhitesPower,Tone.BlacksStrength,Tone.BlacksPower
  --iterations 3
```

67 files were fitted. `fit.md`:

    Start: Tone.ContrastStrength=0.5, Tone.ContrastPivot=0.46, Tone.HighlightsStrength=0.15, Tone.HighlightsStart=0.4, Tone.ShadowsStrength=0.15, Tone.ShadowsEnd=0.6, Tone.WhitesStrength=0.25, Tone.WhitesPower=3, Tone.BlacksStrength=0.12, Tone.BlacksPower=4; objective 9.4779
    Pass 1: Tone.ContrastStrength=0.00621124, Tone.ContrastPivot=0.798137, Tone.HighlightsStrength=0.154988, Tone.HighlightsStart=0.536525, Tone.ShadowsStrength=0.0303765, Tone.ShadowsEnd=0.5647, Tone.WhitesStrength=0.00310562, Tone.WhitesPower=7.97826, Tone.BlacksStrength=0.0688837, Tone.BlacksPower=1.02174; objective 7.7382
    Pass 2: Tone.ContrastStrength=0.00621124, Tone.ContrastPivot=0.207893, Tone.HighlightsStrength=0.156541, Tone.HighlightsStart=0.553554, Tone.ShadowsStrength=0.0466378, Tone.ShadowsEnd=0.605262, Tone.WhitesStrength=0.00310562, Tone.WhitesPower=7.97826, Tone.BlacksStrength=0.101406, Tone.BlacksPower=1.02174; objective 7.7007
    Pass 3: Tone.ContrastStrength=0.00621124, Tone.ContrastPivot=0.798137, Tone.HighlightsStrength=0.157501, Tone.HighlightsStart=0.566563, Tone.ShadowsStrength=0.0566878, Tone.ShadowsEnd=0.613302, Tone.WhitesStrength=0.00310562, Tone.WhitesPower=7.97826, Tone.BlacksStrength=0.121506, Tone.BlacksPower=1.02174; objective 7.6872

    Reproduce with:

    --tune Tone.BlacksPower=1.02174 --tune Tone.BlacksStrength=0.121506 --tune Tone.ContrastPivot=0.798137 --tune Tone.ContrastStrength=0.00621124 --tune Tone.HighlightsStart=0.566563 --tune Tone.HighlightsStrength=0.157501 --tune Tone.ShadowsEnd=0.613302 --tune Tone.ShadowsStrength=0.0566878 --tune Tone.WhitesPower=7.97826 --tune Tone.WhitesStrength=0.00310562

The defaults are these values to 3 significant figures, within the original
bounds. `Tone.ContrastStrength`, `Tone.WhitesStrength`, `Tone.WhitesPower`,
`Tone.BlacksPower` and `Tone.ContrastPivot` sit on a bound (within the search's
1% of range). The brief's one widening round was run and rejected (B), so they
are kept. With the strengths near zero, `ContrastPivot` and `WhitesPower` have
no measurable meaning.

On the 67 fitted files at full size, mean `MeanDeltaE` goes from 8.867 (M3) to
8.102.

### Results

The full-size run, with the same command as M3 and `--out <scratch>\m4-final`.
Each cell is M3 -> M4. All 93 rows without a tone slider have the same status,
size and metrics as at M3.

| Group | Files | MeanDeltaE | P99DeltaE | MeanAbs | DetailRatio |
|---|---:|---:|---:|---:|---:|
| Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Saturation+Look | 5 | 3.9966 -> 3.6675 | 11.44 -> 11.68 | 10.1829 -> 8.4096 | 0.1879 -> 0.1854 |
| Exposure2012+Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Look | 38 | 9.3546 -> 9.7576 | 31.3211 -> 30.2368 | 23.7571 -> 24.9997 | 0.2449 -> 0.2535 |
| Exposure2012+Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Saturation+Look | 123 | 9.1138 -> 8.6643 | 20.7382 -> 20.0683 | 26.5881 -> 24.0784 | 0.241 -> 0.2586 |
| Exposure2012+Highlights2012+Shadows2012+Look | 2 | 6.1554 -> 5.8006 | 20.2 -> 18.1 | 16.8177 -> 15.1328 | 0.2633 -> 0.2521 |
| Look | 59 | 6.2023 | 13.9898 | 16.5983 | 0.2572 |
| none | 16 | 6.5383 | 12.7063 | 18.0524 | 0.2142 |
| tone sliders | 168 | 8.9808 -> 8.7288 | 22.8488 -> 22.0952 | 25.3432 -> 23.714 | 0.2406 -> 0.2552 |
| no tone sliders | 75 | 6.274 | 13.716 | 16.9085 | 0.248 |
| all | 243 | 8.1454 -> 7.9712 | 20.03 -> 19.5091 | 22.7399 -> 21.6135 | 0.2429 -> 0.253 |

Of the 168 tone-slider files, 127 have a lower `MeanDeltaE` than at M3 and 41 a
higher one.

### Lens-profile files

Mige does not apply lens corrections (it reports `LensProfileEnable` as not
applied). The files that have one get worse with the tone curve, while the
others improve, including the non-lens files of the 38-file group that gets
worse as a whole. This is accepted for M4.

| Tone-slider files | Files | M3 MeanDeltaE | M4 MeanDeltaE |
|---|---:|---:|---:|
| with `LensProfileEnable` | 45 | 8.4383 | 9.4873 |
| without | 123 | 9.1792 | 8.4513 |
| 38-file group, with `LensProfileEnable` | 22 | 9.9885 | 11.2438 |
| 38-file group, without | 16 | 8.4829 | 7.7142 |

### Five worst files

No tone sliders (unchanged from M3): `IMG_8563-HDR` 9.83, `IMG_8569-HDR` 9.53,
`IMG_8572-HDR` 9.36, `IMG_8566-HDR` 9.31, `IMG_9359-HDR` 7.85.

Tone sliders (M3 -> M4):

| File | MeanDeltaE |
|---|---|
| IMG_0926-HDR | 29.06 -> 28.18 |
| IMG_0911-HDR | 26.32 -> 25.72 |
| IMG_0914-HDR | 25.75 -> 25.17 |
| IMG_0950-HDR | 25.65 -> 24.46 |
| IMG_0923-HDR | 24.98 -> 24.03 |

### Rejected

| | "all" | tone sliders | tone, lens profile | tone, no lens profile |
|---|---:|---:|---:|---:|
| B: bounds widened | 7.5919 | 8.1803 | 9.8113 | 7.5836 |
| C: Contrast, Whites hand-set | 8.2195 | 9.088 | 9.6089 | 8.8975 |

- **B** reverses two sliders (`ContrastStrength` -0.450, `WhitesStrength`
  -0.286): Contrast +N would flatten and Whites +N would darken.
- **C** held Contrast and Whites at their hand-set values (strengths 0.5 and
  0.25) and fitted the other six. It is worse than M3 over the set.

### Limits

- Fitted on `Highlights2012` < 0 and `Shadows2012` > 0 only; the other signs
  use the same curves, mirrored, and are not measured. `Blacks2012` is negative
  in every file, too.
- `Contrast2012` and `Whites2012` have almost no effect (see above).
- The curve is global. Camera Raw's local (edge-aware) Highlights and Shadows
  of process version 2012 are M9.

## M5: colour

Measured 2026-12-23 with the `Color.*` defaults of commit `fe29b43`, on the GPU
(RTX 3060). `Vibrance` and `Saturation` are applied as one edit of the
profile's look table, and the look's `Amount` scales its table and curve. Over
the whole set "all" `MeanDeltaE` goes from 7.9712 (M4) to 7.9408, and the 166
files with a colour slider from 8.7641 to 8.7196. The gain is small: 94 of
those files have a lower `MeanDeltaE` than at M4 and 72 a higher one.

### Fit

```
tools\DevelopFit\bin\Release\net10.0\DevelopFit.exe H:\git\dngSharp\tests\testdata --out <scratch>\m5-fit
  --limit 48 --proxy 4 --group-contains Vibrance --sdr-only --exclude-setting LensProfileEnable
  --fit Color.SaturationStrength,Color.VibranceStrength,Color.VibranceFalloff,Color.VibranceSkinProtect
  --iterations 3
```

The `Tone.*` coefficients stayed at their M4 defaults. 67 files were fitted
(`--exclude-setting` left out 46 of the 171 with `Vibrance`; the limit left
out more). `fit.md`:

    Start: Color.SaturationStrength=1, Color.VibranceStrength=1, Color.VibranceFalloff=2, Color.VibranceSkinProtect=0.5; objective 7.6047
    Pass 1: Color.SaturationStrength=0.196601, Color.VibranceStrength=2.31619, Color.VibranceFalloff=1.43659, Color.VibranceSkinProtect=0.326238; objective 7.5544
    Pass 2: Color.SaturationStrength=0.875388, Color.VibranceStrength=1.98182, Color.VibranceFalloff=1.16828, Color.VibranceSkinProtect=0.257354; objective 7.5468
    Pass 3: Color.SaturationStrength=0.839027, Color.VibranceStrength=1.79956, Color.VibranceFalloff=0.995935, Color.VibranceSkinProtect=0.249224; objective 7.5443

    Reproduce with:

    --tune Color.SaturationStrength=0.839027 --tune Color.VibranceFalloff=0.995935 --tune Color.VibranceSkinProtect=0.249224 --tune Color.VibranceStrength=1.79956

No value is on a bound. Each coefficient was then swept over its whole range in
eight steps, on the same files, with the other three at their fitted values:

| Coefficient | Range of the objective | Default |
|---|---|---|
| `Color.SaturationStrength` | 7.5443 - 7.5479 (0.004) | keeps 1.0 |
| `Color.VibranceStrength` | 7.5454 - 7.6911 (0.146) | 1.80 |
| `Color.VibranceFalloff` | 7.5454 - 7.6489 (0.104) | 0.996 |
| `Color.VibranceSkinProtect` | 7.5443 - 7.5575 (0.013) | 0.249 |

`Color.SaturationStrength` moves the objective by less than 0.01, so the set
does not determine it and it keeps its default. `Color.VibranceSkinProtect` is
only just above that threshold.

On the 67 fitted files at full size, mean `MeanDeltaE` goes from 8.102 (M4) to
8.028.

### Results

The full-size run, with the same command as M3 and `--out <scratch>\m5-final`.
Each cell is M4 -> M5. The 95 rows with neither `Vibrance` nor `Saturation`
have the same status, size and metrics as at M4.

| Group | Files | MeanDeltaE | P99DeltaE | MeanAbs | DetailRatio |
|---|---:|---:|---:|---:|---:|
| Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Saturation+Look | 5 | 3.6675 -> 3.5581 | 11.68 -> 11.34 | 8.4096 -> 7.8076 | 0.1854 -> 0.1843 |
| Exposure2012+Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Look | 38 | 9.7576 -> 9.7461 | 30.2368 -> 30.4237 | 24.9997 -> 24.8441 | 0.2534 -> 0.2552 |
| Exposure2012+Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Saturation+Look | 123 | 8.6643 -> 8.6123 | 20.0683 -> 20.2244 | 24.0784 -> 23.6108 | 0.2586 -> 0.2699 |
| Exposure2012+Highlights2012+Shadows2012+Look | 2 | 5.8006 | 18.1 | 15.1328 | 0.2521 |
| Look | 59 | 6.2023 | 13.9898 | 16.5983 | 0.2572 |
| none | 16 | 6.5383 | 12.7063 | 18.0523 | 0.2142 |
| Vibrance or Saturation | 166 | 8.7641 -> 8.7196 | 22.1434 -> 22.2916 | 23.8174 -> 23.4171 | 0.2553 -> 0.2639 |
| neither | 77 | 6.2617 | 13.8299 | 16.8624 | 0.2481 |
| all | 243 | 7.9712 -> 7.9408 | 19.5091 -> 19.6103 | 21.6135 -> 21.3401 | 0.253 -> 0.2589 |

`P99DeltaE` rises slightly over the set.

### Lens-profile files

The tone and colour files, split by `LensProfileEnable`. Files that have it
carry a lens correction that Mige does not apply; they were left out of the
fit.

| Files | Count | M4 MeanDeltaE | M5 MeanDeltaE | M5 better / worse |
|---|---:|---:|---:|---:|
| colour sliders, with `LensProfileEnable` | 45 | 9.4873 | 9.4906 | 19 / 26 |
| colour sliders, without | 121 | 8.4952 | 8.4329 | 75 / 46 |
| tone sliders, with `LensProfileEnable` | 45 | 9.4873 | 9.4906 | |
| tone sliders, without | 123 | 8.4513 | 8.3901 | |

### Five worst files

Neither colour slider (unchanged): `IMG_8563-HDR` 9.83, `IMG_8569-HDR` 9.53,
`IMG_8572-HDR` 9.36, `IMG_8566-HDR` 9.31, `IMG_9359-HDR` 7.85.

With a colour slider (M4 -> M5), also the worst of the whole set:

| File | MeanDeltaE |
|---|---|
| IMG_0926-HDR | 28.18 -> 28.14 |
| IMG_0911-HDR | 25.72 -> 25.60 |
| IMG_0914-HDR | 25.17 -> 25.05 |
| IMG_0950-HDR | 24.46 -> 24.09 |
| IMG_0923-HDR | 24.03 -> 23.93 |

### Look Amount

Of the 248 looks in the reference set, 0 have an `Amount` other than 1, so
`Amount` is applied but not exercised by the set. It is covered by unit tests
only, and has not been compared with Camera Raw.

### Limits

- Fitted on `Vibrance` +8 to +15 and `Saturation` -5 to +3 only. The strengths
  at large or negative values are untested. With the fitted
  `Color.VibranceStrength` of 1.8, `Vibrance` +100 scales near-greys by up to
  2.8. Negative `Vibrance` does not use the fitted strength but
  `Color.VibranceNegativeStrength`, which is unfitted at 1.0: at -100 muted
  colours lose most of their saturation, but outside skin hues only true greys
  reach zero. Neither end is verified against Camera Raw. The set has no
  negative `Vibrance`, so that parameter, added after this run, does not change
  the results above.
- Exports of `Vibrance` and `Saturation` alone at +/-50 and +/-100 (roadmap,
  "Still needed from the user", item 1) would separate the two and test the range.
- HSL is M8.

## M6: detail

Measured 2026-12-23 with the `Detail.*` defaults below, on the GPU
(RTX 3060); sharpening and colour noise reduction run on the CPU after it.
Over the whole set "all" mean `|ln DetailRatio|` goes from 1.5042 (M5) to
0.4343 and mean `MeanDeltaE` from 7.9408 to 7.3279. Of the 243 files, 220 have
a lower `MeanDeltaE` than at M5 and 7 a higher one; the other 16 carry no
`Sharpness` or `ColorNoiseReduction` setting and score the same.

### Fits

Both leave out the files with `LensProfileEnable` (50 of 266). Colour noise
reduction was fitted first, with sharpening off (`Detail.SharpenGain=0`),
because sharpening's radius is not scaled on proxies:

```
tools\DevelopFit\bin\Release\net10.0\DevelopFit.exe H:\git\dngSharp\tests\testdata --out <scratch>\m6-fit-cnr
  --sdr-only --limit 24 --proxy 2 --exclude-setting LensProfileEnable --tune Detail.SharpenGain=0
  --fit Detail.ChromaRadius,Detail.ChromaEpsilon --iterations 2
```

80 files were fitted. `fit.md`:

    Start: Detail.ChromaRadius=6, Detail.ChromaEpsilon=0.0004; objective 6.4075; MeanDeltaE 6.4075
    Pass 1: Detail.ChromaRadius=3.61493, Detail.ChromaEpsilon=0.000658768; objective 6.3806; MeanDeltaE 6.3806
    Pass 2: Detail.ChromaRadius=3.61493, Detail.ChromaEpsilon=0.000658768; objective 6.3806; MeanDeltaE 6.3806

    Reproduce with:

    --tune Detail.ChromaEpsilon=0.000658768 --tune Detail.ChromaRadius=3.61493 --tune Detail.SharpenGain=0

The gain from the fit is small (6.4075 to 6.3806).

Sharpening was then fitted at full size, with the detail objective:

```
tools\DevelopFit\bin\Release\net10.0\DevelopFit.exe H:\git\dngSharp\tests\testdata --out <scratch>\m6-fit-sharpen8
  --sdr-only --limit 3 --proxy 1 --exclude-setting LensProfileEnable --objective detail
  --tune Detail.ChromaRadius=3.61493 --tune Detail.ChromaEpsilon=0.000658768
  --fit Detail.SharpenGain,Detail.RadiusScale,Detail.HaloKnee --iterations 3
```

16 files were fitted, but only about 11 effectively set the sharpening gain:
IMG_8119-HDR and IMG_8566-HDR have no detail setting, two are `-2` duplicates
of other files and one is an `-Enhanced-NR` file. `fit.md`:

    Start: Detail.SharpenGain=1, Detail.RadiusScale=1, Detail.HaloKnee=0.05; objective 1.1789; MeanDeltaE 7.0485
    Pass 1: Detail.SharpenGain=4.3932, Detail.RadiusScale=2.27481, Detail.HaloKnee=0.0415848; objective 0.5224; MeanDeltaE 7.0316
    Pass 2: Detail.SharpenGain=4.40856, Detail.RadiusScale=1.84536, Detail.HaloKnee=0.0381473; objective 0.5197; MeanDeltaE 7.0155
    Pass 3: Detail.SharpenGain=4.41805, Detail.RadiusScale=1.72523, Detail.HaloKnee=0.0375602; objective 0.519; MeanDeltaE 7.0123

    Reproduce with:

    --tune Detail.ChromaEpsilon=0.000658768 --tune Detail.ChromaRadius=3.61493 --tune Detail.HaloKnee=0.0375602 --tune Detail.RadiusScale=1.72523 --tune Detail.SharpenGain=4.41805

The defaults are these values to 3 significant figures. A first sharpening fit
had `Detail.SharpenGain` on its maximum of 4 (3.98758 after passes 1 and 2), so
the maximum was widened to 8 and the fit run again; that first run was stopped
there. No default is on a bound now.

A full-size sweep or fit can use far more memory than the Stage 3 data it
counts, because the .NET garbage collector is slow to give memory back: the
sharpening fit reached 23 GB on a 48 GB machine. It was run with
`DOTNET_GCHeapHardLimit=0x280000000` (10 GB); 8 GB ran out of memory once.

### Results

The full-size run, with the same command as M3 and `--out <scratch>\m6-final`.
Each cell is M5 -> M6. `DetailRatio` 1 is the target, and `|ln DetailRatio|` 0.

| Group | Files | MeanDeltaE | P99DeltaE | DetailRatio | mean \|ln DetailRatio\| |
|---|---:|---:|---:|---:|---:|
| Exposure2012+Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Saturation+Look | 123 | 8.6123 -> 8.0226 | 20.2244 -> 18.9301 | 0.2699 -> 1.1126 | 1.5210 -> 0.3994 |
| Look | 59 | 6.2023 -> 5.3245 | 13.9898 -> 13.0814 | 0.2572 -> 1.3175 | 1.4681 -> 0.3034 |
| Exposure2012+Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Look | 38 | 9.7461 -> 9.1681 | 30.4237 -> 29.9526 | 0.2552 -> 1.1546 | 1.4616 -> 0.3138 |
| none | 16 | 6.5383 | 12.7063 | 0.2142 | 1.5545 |
| Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Saturation+Look | 5 | 3.5581 -> 3.2079 | 11.34 -> 11.04 | 0.1843 -> 1.3970 | 1.7319 -> 0.3242 |
| all | 243 | 7.9408 -> 7.3279 | 19.6103 -> 18.6539 | 0.2589 -> 1.1151 | 1.5042 -> 0.4343 |

No reference file now reports `Sharpness` or `ColorNoiseReduction` as not
applied.

### Lens-profile files

Split by `LensProfileEnable`. Files that have it carry a lens correction that
Mige does not apply; they were left out of both fits.

| Files | Count | MeanDeltaE | P99DeltaE | DetailRatio | mean \|ln DetailRatio\| |
|---|---:|---:|---:|---:|---:|
| with `LensProfileEnable` | 48 | 9.3069 -> 8.9131 | 30.6104 -> 31.1271 | 0.3411 -> 1.7115 | 1.2054 -> 0.4674 |
| without | 195 | 7.6045 -> 6.9377 | 16.9026 -> 15.5836 | 0.2387 -> 0.9683 | 1.5778 -> 0.4262 |

### Five worst files

By `|ln DetailRatio|`:

| File | DetailRatio | `|ln DetailRatio|` | MeanDeltaE |
|---|---|---|---|
| IMG_8125-HDR | 0.158 (unchanged) | 1.85 | 7.00 |
| IMG_8566-HDR | 0.158 (unchanged) | 1.85 | 9.31 |
| IMG_8119-HDR | 0.167 (unchanged) | 1.79 | 6.36 |
| IMG_8226-HDR | 0.168 (unchanged) | 1.79 | 6.01 |
| IMG_1424-Enhanced-NR | 1.238 -> 5.271 | 0.21 -> 1.66 | 5.90 -> 6.17 |

The first four have no detail setting, so M6 does not touch them. The next
worst of the files it does touch are `IMG_1449-Enhanced-NR` (1.168 -> 4.932)
and `IMG_0787-Enhanced-NR` (1.035 -> 3.859).

### Benchmark

Both steps on a 24 MP image, best of three: 0.79 s in Release and 1.11 to
1.35 s over nine runs in Debug, against a budget of 1.5 s. The Gaussian blur
works on a vector of pixels at a time, with the same output bit for bit; before
that, Debug measured up to 1.48 s.

### Limits

- Camera Raw's demosaic and capture sharpening differ from dngSharp's, so
  `DetailRatio` 1 is a target, not a guarantee. The mean is now above 1, and
  123 of the 243 files have a ratio above 1.
- Sharpening takes some `-Enhanced-NR` files far past their references
  (`DetailRatio` up to 5.3). The likely reason is that Camera Raw denoised them
  with AI Denoise, which Mige does not apply; not verified. The 7 files whose
  `MeanDeltaE` is (slightly) worse than at M5 are all `-Enhanced-NR` files.
- Lens-profile files now average a `DetailRatio` of 1.71, and their `P99DeltaE`
  rose slightly.
- Edge masking is unfitted: `SharpenEdgeMasking` is 0 in every reference file,
  so `Detail.EdgeMaskScale` keeps its best-guess 0.1.
- Sharpening was fitted on 16 files (about 11 effective, see above) at Camera
  Raw's defaults (`Sharpness` 40, `SharpenRadius` 1, `SharpenDetail` 25). At 40
  the fitted amount is 1.77 with a Gaussian sigma of 1.73 px; other values scale
  from there and have not been compared with Camera Raw (`Sharpness` 150 gives
  an amount of 6.6).
- Colour noise reduction was fitted only at Camera Raw's defaults
  (`ColorNoiseReduction` 25, `ColorNoiseReductionDetail` 50,
  `ColorNoiseReductionSmoothness` 50). The way the radius and epsilon follow
  other values of these three is unfitted.
- The sharpening objective measures the amount of detail (Laplacian energy),
  not whether it is in the right place, and halos and amplified noise count as
  detail.
- `LuminanceSmoothing` is M9.

## M7: white balance (Part A)

Measured 2026-12-23. White balance (`WhiteBalance`, `Temperature`, `Tint`) is
applied as red and blue camera gains on Stage 3. None of it is fitted to
Camera Raw yet.

**Superseded on 2026-12-31:** white balance is now the white of the render
(`RenderSettings.WhiteXy`, dngSharp 0.2.5), so the as-shot blend under "Limits"
is gone, and the figures below that come from a changed white balance are those
of the old gains.

### No change on the reference set

All 266 reference files have `WhiteBalance` `As Shot` (248) or none (18). A
Release build of `60f4ca3` (before M7) and one of `47315e2` (M7 Part A) each
ran the whole set with the default options (`--gpu auto`):

```
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m7-before
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m7-after
```

The two `results.csv` files have 266 rows each and are identical in every
column the "before" file has, including every metric; no column had to be left
out. The only difference is the new `Overrides` column, empty in every row.
247 files were compared, 18 have no reference and 1 was skipped, and "all"
(243 files) is `MeanDeltaE` 7.3279, `P99DeltaE` 18.6539, `DetailRatio` 1.1151,
as at M6.
Three of the files (`IMG_0767-Enhanced-NR`, `IMG_8119-HDR`, `IMG_8143-HDR`),
converted with `mige --xmp-develop` by both builds, give byte-identical JPEGs.

### Custom at the as-shot temperature

For every golden sample (all 31 have a colour matrix), the largest |g - 1|
over the red and blue gains of a Custom white balance at the as-shot
temperature and tint:

| Samples (by number) | Count | As-shot K | As-shot tint | Largest \|g - 1\| |
|---|---:|---:|---:|---:|
| 01, 03 | 2 | 7033.4 | +10.030 | 7.48e-7 |
| 02 | 1 | 5324.4 | +12.757 | 2.41e-6 |
| 04, 05, 06, 07, 08, 09, 10, 11, 14, 20 | 10 | 5000.4 | +9.552 | 1.03e-8 |
| 12, 13 | 2 | 5605.3 | +13.050 | 1.10e-6 |
| 16, 17, 18, 19, 21, 22, 23 | 15 | 5502.3 | +9.991 | 3.11e-6 |
| 24 | 1 | 4964.1 | +27.549 | 5.12e-7 |

### Order of the sliders

`21_orientation_6` (as shot 5502.3 K, tint +9.991), converted with
`mige --xmp-develop --gpu off --set Temperature=<K>` or `--set Tint=<t>` to
PNG. R/B and G/(R+B) are of the mean 8-bit sRGB values; with no `--set` they
are 0.9174 and 0.3359.

| Temperature offset | Temperature | R/B | G/(R+B) |
|---:|---:|---:|---:|
| -2500 | 3002.337 | 0.7133 | 0.3651 |
| -1000 | 4502.337 | 0.8409 | 0.3359 |
| 0 | 5502.337 | 0.9174 | 0.3359 |
| +1000 | 6502.337 | 0.9706 | 0.3483 |
| +2500 | 8002.337 | 1.0041 | 0.3706 |

| Tint offset | Tint | R/B | G/(R+B) |
|---:|---:|---:|---:|
| -60 | -50.009 | 0.9319 | 0.4096 |
| -30 | -20.009 | 0.9294 | 0.3673 |
| 0 | 9.991 | 0.9174 | 0.3359 |
| +30 | 39.991 | 0.9029 | 0.3104 |
| +60 | 69.991 | 0.8898 | 0.2866 |

R/B rises with every step of Temperature (warmer), and G/(R+B) falls with
every step of Tint (towards magenta). That is the direction Camera Raw's
sliders are expected to move; no value has been compared with it yet (see
Limits). R/B is monotone over both Temperature and Tint; G/(R+B) is monotone
over Tint only.

### Presets: applied, not yet fitted

| `WhiteBalance` | Temperature (K) | Tint |
|---|---:|---:|
| Daylight | 5500 | +10 |
| Cloudy | 6500 | +10 |
| Shade | 7500 | +10 |
| Tungsten | 2850 | 0 |
| Fluorescent | 3800 | +21 |
| Flash | 5500 | 0 |

These are the `WhiteBalance.*` defaults in `DevelopTuning`, chosen from the
illuminants' physics, not measured against Camera Raw.

### Limits

- Known limitation: the gains re-balance the camera values, but the colour
  matrix and the profile's hue/saturation map stay interpolated for the
  as-shot white, because dngSharp 0.2.2 has no public way to render with
  another white. With dual- or triple-illuminant profiles, a large move (for
  example tungsten to daylight) keeps the as-shot blend.
- No Temperature, Tint or preset value has been compared with Camera Raw.
  Part B pending: export item 2 (the roadmap's "Still needed from the user").

## M8 Part A: tone curve panel, HSL, crop angle

Measured 2026-12-24. The parametric and point tone curves (master and per
channel), the 24 HSL sliders and the crop angle are applied. None of it is
fitted to Camera Raw yet. Part B pending: export item 3 (the roadmap's "Still
needed from the user").

### The reference set

The plan expected no file to use these settings. One does: `IMG_0983-HDR` has
`ParametricLights` -28 and `ParametricHighlights` -28 (split points at their
defaults), so its render changes. No other file has a point curve other than
`Linear`, a non-zero HSL slider, a parametric region or a crop angle;
`ReferenceSetScanTests.Only_IMG_0983_HDR_uses_the_M8_settings` checks that.

The whole set, full size, default coefficients, `--gpu auto`, a Release build
of `32cbcf9`:

```
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m8-parta
```

Compared with M7's run (`m7-after`, built from `47315e2`), `results.csv` has
the same 266 files and columns, and every column of every file except
`IMG_0983-HDR` is identical. Per group (`MeanDeltaE`):

| Group | Files | M7 | M8 |
|---|---:|---:|---|
| Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Saturation+Look | 5 | 3.2079 | no change |
| Exposure2012+Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Look | 38 | 9.1682 | no change |
| Exposure2012+Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Saturation+Look | 123 -> 122 | 8.0226 | 7.9298 (no file changed; `IMG_0983-HDR` left the group) |
| Exposure2012+Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Saturation+Parametric+Look (new) | 1 | - | 18.2424 (17.9672 at `32cbcf9`) |
| Exposure2012+Highlights2012+Shadows2012+Look | 2 | 5.3569 | no change |
| Look | 59 | 5.3245 | no change |
| none | 16 | 6.5383 | no change |
| all | 243 | 7.3279 | 7.3234 (`IMG_0983-HDR` only; 7.3223 at `32cbcf9`) |

`IMG_0983-HDR` before and after:

| | MeanDeltaE | P99DeltaE | MeanAbs | DetailRatio | Not applied |
|---|---:|---:|---:|---:|---|
| M7 | 19.3455 | 28.0 | 68.2128 | 1.5886 | ParametricLights, ParametricHighlights |
| M8 at `32cbcf9` (unbounded parametric curve) | 17.9672 | 27.3 | 63.0117 | 1.8382 | none |
| M8, bounded parametric curve | 18.2424 | 27.4 | 64.0482 | 1.7737 | none |

The last row is the commit after `32cbcf9` that bounds each region's shift
(`dng: bound the parametric curve's shifts by their room`), measured on that
file alone (`--files IMG_0983-HDR*`, same options); no other file has a
parametric curve, so the rest of the table holds for it. The bound takes the
-28 shifts of Lights and Highlights from 0.070 to 0.056, so about a fifth of
the Part A gain goes. It moves towards Camera Raw in colour and tone, and stays one of the files
furthest from it. Its `DetailRatio` moves further from 1. One file says little
about `Curve.ParametricStrength`, and nothing was tuned on it.

### Coefficients: best guesses

| Name | Default |
|---|---:|
| Curve.ParametricStrength | 0.25 |
| Hsl.HueStrength | 1 |
| Hsl.SatStrength | 1 |
| Hsl.LumStrength | 0.5 |
| Hsl.LumSatPower | 1 |

### Hypotheses for Part B

- HSL hues are the look table's HSV hues in the profile's working space, not
  Camera Raw's perceptual hue.
- A positive `CropAngle` turns the content clockwise on screen, about the crop
  centre in the upright frame, and the output keeps the straight crop's size.
  Neither the sign nor the frame has been checked against Camera Raw.
  (Wrong on both counts, by a Camera Raw export of 2026-12-30: the crop is the
  turned rectangle between the crop's corners, of another size, and a positive
  angle turns the content counter-clockwise. `CropStep` now does that.)
- The parametric curve's regions are sin^2/cos^2 bumps centred between the
  split points, composed after the tone sliders and before the point curve.
- The parametric curve's shape, not only its strength (Ruling F-1). A region
  moves its centre by `R tanh(s / R)`, where `s` is
  `Curve.ParametricStrength * amount / 100` and `R` is the distance to the
  next centre in the direction it moves (an end counts as a centre) over pi.
  That is the largest room for which any combination stays strictly
  increasing with the sin^2 blend, so Shadows -100 darkens 0.125 to 0.085
  rather than crushing 0..0.2 to black, and Highlights +100 no longer clips
  0.8..1. Part A's unbounded formula (an absolute 0.25 at 100) crushed,
  clipped or turned back from about +-50. For small amounts the two agree, but
  the bound saturates: past about 60 the strength hardly matters and the room
  decides. Part B should compare the shape at large values (and against the
  room: whether Camera Raw's regions are as wide and its limits as tight),
  not only fit the one scalar.
- HSL saturation and luminance combine overlapping bands by a weighted sum,
  not a product (Ruling T4-1). A colour between two band centres gets both
  bands' amounts summed by weight; Part B should check combinations of
  adjacent bands (for example Red and Orange together) against Camera Raw.

## M9 Part A: effects and local

Measured 2026-12-24. Post-crop vignette, grain, grayscale and the B&W mix,
colour grading and split toning, Clarity, Texture, Dehaze, local
Highlights/Shadows and luminance noise reduction are applied, with best-guess
coefficients (`DevelopTuning.Known`, `Effects.*`, `Grade.*`, `Local.*`,
`Detail.Luma*`), none fitted to Camera Raw. Part B pending: export items 1
and 4 (the roadmap's "Still needed from the user"); grayscale, colour grading
and luminance noise reduction also need export item 5, which items 1 to 4
do not contain.

### Benchmark

`PostStepBenchmarkTests.All_M9_steps_on_24MP_under_4_s`: every M9 post step,
active at ±50 (Luminance 50, Dehaze +50, Clarity +50 and Texture +50,
Highlights -50 and Shadows +50 at `Local.ToneBlend` 1, colour grading with
three wheels at saturation 50 and global luminance +50, vignette -50, grain
50), in `PostStepOrder` order on a 6000x4000 noise image, Debug build (as
`dotnet test` runs it), median of three. The same test on the code before
the speed work (`bcdcaa2`) and after (`8814c97`), on the same idle machine
(RTX 3060 host, 16 threads), per step the three runs:

| Step | Before (s) | After (s) |
|---|---|---|
| Luminance noise reduction | 0.85, 0.69, 0.66 | 0.48, 0.37, 0.39 |
| Dehaze | 1.53, 1.50, 1.56 | 1.32, 0.84, 0.88 |
| Clarity and Texture | 1.28, 1.45, 1.39 | 0.83, 0.94, 0.96 |
| Local Highlights/Shadows | 0.63, 0.76, 0.76 | 0.41, 0.47, 0.45 |
| Colour grading | 0.19, 0.25, 0.26 | 0.18, 0.23, 0.24 |
| Vignette | 0.41, 0.47, 0.47 | 0.21, 0.28, 0.29 |
| Grain | 0.44, 0.45, 0.45 | 0.32, 0.41, 0.39 |
| **All (median of the totals)** | **5.56** (fails 4 s) | **3.59** (3.39 to 3.59 over runs) |

The output did not change by a bit: the guided filter's self-guided path
(2 of 6 box filters fewer), the vectorised vertical box pass, the fused
luma path that skips the float RGB copy, rounding without calls, the
vectorised patch minimum, the per-worker airlight histogram and the
vignette's threshold encoding are each compared with the old code by a
test, and 23 step settings hashed on 24 MP, 333x217, 3x2 and 1x1 images were
identical before and after. The test is slow with another heavy process on
the machine (5.7 s while a DevelopFit run was going).

### No change on the reference set

The whole set, full size, default coefficients (`Local.ToneBlend` 0),
`--gpu auto`, a Release build of `bcdcaa2`:

```
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m9-a0
```

Compared with the M8 run (`m8-parta`, and for `IMG_0983-HDR` a fresh
single-file run of `5794bb3`, the M8 code with the bounded parametric
curve: `MeanDeltaE` 18.2424), `results.csv` has the same 266 files and
columns, and every column of every file is identical, `Reason` (the not
applied and unrecognised lists) included. No file of the set has an M9
setting active, so every group is the M8 section's (with `IMG_0983-HDR` at
18.2424, "all" is 7.3234 over 243 files). The speed work after `bcdcaa2`
keeps the bits (above). This is the run at `Local.ToneBlend` 0, before the
fit below made local tone the default.

### Local Highlights/Shadows: fit

The plan's command, on a Release build of `8814c97` (the step code of the
commit below, local tone defaults still 0):

```
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m9-tone --limit 48 --proxy 4 --group-contains Highlights2012 --sdr-only --fit Local.ToneBlend,Local.ToneRadius,Local.ToneEpsilon,Tone.HighlightsStrength,Tone.ShadowsStrength --iterations 3
```

stopped at the 8 GB budget for prepared negatives (case 43 of 95): most tone
files fall back from their proxy to full size, because sharpening (M6) makes
the proxy differ from the full render by more than 1 `MeanDeltaE`. The fit
was therefore run on fewer files, `--limit 16` (16 per group: 40 cases, 39
compared, `IMG_9564-HDR` excluded; 28 of the 39 at full size) with
`DOTNET_GCHeapHardLimit` raised. Even so the process ran out of memory twice
after a pass, so the three passes ran as one pass (10 GB, then 20 GB heap
limit; it died after pass 1) and two more passes from pass 1's values (28 GB):

```
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m9-tone16b --limit 16 --proxy 4 --group-contains Highlights2012 --sdr-only --tune Local.ToneBlend=0.503472 --tune Local.ToneRadius=299.084 --tune Local.ToneEpsilon=0.11939 --tune Tone.HighlightsStrength=0.182852 --tune Tone.ShadowsStrength=0.101773 --fit Local.ToneBlend,Local.ToneRadius,Local.ToneEpsilon,Tone.HighlightsStrength,Tone.ShadowsStrength --iterations 2
```

`fit.md` of the two runs (objective: mean `MeanDeltaE` over the 39 cases at
their proxies):

| Pass | ToneBlend | ToneRadius | ToneEpsilon | HighlightsStrength | ShadowsStrength | Objective |
|---|---:|---:|---:|---:|---:|---:|
| Start (M8) | 0 | 60 | 0.01 | 0.158 | 0.0567 | 8.2434 |
| 1 | 0.503472 | 299.084 | 0.11939 | 0.182852 | 0.101773 | 7.9491 |
| 2 | 0.652476 | 299.084 | 0.112121 | 0.193496 | 0.106431 | 7.9333 |
| 3 | 0.652476 | 299.084 | 0.11413 | 0.193496 | 0.106431 | 7.9333 |

```
--tune Local.ToneBlend=0.652476 --tune Local.ToneEpsilon=0.11413 --tune Local.ToneRadius=299.084 --tune Tone.HighlightsStrength=0.193496 --tune Tone.ShadowsStrength=0.106431
```

On the 39 files at full size, with those values, `MeanDeltaE` goes from
8.2929 to 7.9880 (-0.305; 28 better, 11 worse), more than the 0.05 the plan
asked for, so the values are the new defaults, to 3 significant figures:
`Local.ToneBlend` 0.652, `Local.ToneRadius` 299, `Local.ToneEpsilon` 0.114,
`Tone.HighlightsStrength` 0.193, `Tone.ShadowsStrength` 0.106. The radius
ends at its upper bound (300, for a 6000 pixel long edge), so a wider base
might do better still; the two strengths grew because the local share has
less effect than the global curve on large flat regions.

### The reference set with local tone

The whole set again, full size, the new defaults, a Release build of the
working tree for the commit below (`m9-a1`; same command as `m9-a0`). Every
file without the tone sliders is unchanged to the bit, and so is every
`Reason`. Per group (`MeanDeltaE`):

| Group | Files | M8 (`m9-a0`) | M9 Part A |
|---|---:|---:|---:|
| Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Saturation+Look | 5 | 3.2079 | 3.6945 |
| Exposure2012+Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Look | 38 | 9.1681 | 8.8916 |
| Exposure2012+Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Saturation+Look | 122 | 7.9298 | 7.4765 |
| Exposure2012+Contrast2012+Highlights2012+Shadows2012+Whites2012+Blacks2012+Vibrance+Saturation+Parametric+Look | 1 | 18.2424 | 17.3044 |
| Exposure2012+Highlights2012+Shadows2012+Look | 2 | 5.3569 | 5.5637 |
| Look | 59 | 5.3245 | 5.3245 |
| none | 16 | 6.5383 | 6.5383 |
| tone files (`Highlights2012` in the group) | 168 | 8.1001 | 7.7198 |
| all | 243 | 7.3234 | 7.0604 |

Over all 243: `P99DeltaE` 18.6514 to 18.1379, `MeanAbs` 21.0174 to 20.3099,
`DetailRatio` 1.1159 to 1.0967. Of the 168 tone files 128 move closer to
Camera Raw and 40 move away; the two small groups (5 and 2 files) get worse,
and the files that get worse most are low-error ones (`IMG_8992-HDR` 2.72 to
4.12, `IMG_8911-HDR` 2.56 to 3.70, `IMG_9630-HDR` 4.99 to 6.24), while the
best gains are near 1.8 (`IMG_1864-HDR` 5.60 to 3.78, `IMG_1867-HDR` 5.42 to
3.68).

### Five worst files

The same five as at M8, all tone files, each a little closer:

| File | M8 | M9 Part A |
|---|---:|---:|
| IMG_0926-HDR | 27.7562 | 27.0365 |
| IMG_0911-HDR | 25.3109 | 24.6247 |
| IMG_0914-HDR | 24.7386 | 24.0426 |
| IMG_0950-HDR | 23.7376 | 22.8422 |
| IMG_0923-HDR | 23.5535 | 22.8321 |

### Limits

- Part B pending: export items 1 and 4. Grayscale, colour grading and
  luminance noise reduction also need export item 5 (roadmap, "Still
  needed"): no file in the reference set uses an M9 setting other than the
  tone sliders, so vignette, grain, grayscale and the B&W mix, colour grading,
  Clarity, Texture, Dehaze and luminance noise reduction are applied with
  best-guess coefficients, not fitted.
- The local tone fit used 39 files, not the plan's 95, and ran in two pieces
  (above). The radius sits at its bound.
- Local tone is a CPU step: with it on by default, tone files now render the
  base/detail step on the CPU after a GPU render.
- The benchmark has about 10 % of headroom in Debug on this machine and fails
  when another heavy process runs.

## M10: local Highlights/Shadows refit with a wider radius (rejected)

Measured 2026-12-24. M9 fitted `Local.ToneRadius` to 299, at its upper bound
of 300, so M10 raised the bound to 600 (Default unchanged) and refitted the
radius, the epsilon and the share. The refit is rejected: the defaults stay
`Local.ToneRadius` 299, `Local.ToneEpsilon` 0.114, `Local.ToneBlend` 0.652.

### No change from the M10 clean-up

The whole set at the current defaults (`m10-a0`; same command as `m9-a0`)
is identical to M9's `m9-a1` in every column of every one of the 266 files,
`Reason` included: the M10 clean-up (Tasks 1 to 6) and the wider bound do
not change the output. "all" is 7.0604 over 243 files.

### Fit

The fit set is M9's (`--limit 16`), with a 28 GB heap limit
(`DOTNET_GCHeapHardLimit=0x700000000`): at 10 GB the run ran out of memory
while preparing the cases, because local tone is now on by default and every
full-size check also runs the guided filter.

```
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m10-tone-d --limit 16 --proxy 4 `
  --group-contains Highlights2012 --sdr-only --fit Local.ToneRadius,Local.ToneEpsilon,Local.ToneBlend --iterations 2
```

36 of M9's 39 files, after 3 `-2` duplicates (scored once and left out), objective the mean
`MeanDeltaE` at proxy factor 4. Only 8 of the 36 cases were proxied; the other 28 failed the
proxy check (proxy mean ΔE2000 above 1) and were scored at full size (`Proxy` column `full:...`
in the fit's `results.csv`):

| Pass | ToneRadius | ToneEpsilon | ToneBlend | Objective |
|---|---:|---:|---:|---:|
| Start (M9) | 299 | 0.114 | 0.652 | 8.2332 |
| 1 | 598.152 | 0.129525 | 0.652 | 8.1936 |
| 2 | 598.152 | 0.129525 | 0.652 | 8.1936 |

The radius ran to its new upper bound again.

### Acceptance

The whole set at full size with the fitted values (`m10-a1`, `--tune
Local.ToneBlend=0.652 --tune Local.ToneEpsilon=0.129525 --tune
Local.ToneRadius=598.152`) against the defaults (`m10-a0`), `MeanDeltaE`:

| Files | Count | Defaults (`m10-a0`) | Fitted (`m10-a1`) | Change |
|---|---:|---:|---:|---:|
| tone files (compared, `Highlights2012` or `Shadows2012` in the group) | 172 | 7.7973 | 7.7777 | -0.0196 |
| tone files (non-excluded, as in M9's table) | 168 | 7.7198 | 7.7000 | -0.0197 |
| all compared | 247 | 7.1251 | 7.1114 | -0.0136 |
| all (DevelopFit's "all", non-excluded) | 243 | 7.0604 | 7.0468 | -0.0136 |

Of the 172 tone files, 100 move closer to Camera Raw and 72 move away. Every
file without tone sliders is identical in every result column (`Tuning`
records the override). The plan's rule asks
for a fall of at least 0.02 on the tone files; 0.0196 is below it, so the
refit is rejected and the wider bound is kept for a later fit.

The shortfall is in-sample against out-of-sample, not proxy against full
size. On the 36 fit cases the fit gained 0.0396 on its objective (proxy factor
4, with 8 cases proxied and 28 at full size) and 0.0385 with all 36 at full
size (8.2758 to 8.2373). The other 136 tone files gained only 0.0146.
So a fit on a subset overstates the gain on the whole set, and a refit is
judged on the whole set. Separately, on the tiny test set of M10 Task 6a,
proxies did move the optimum, so a proxy gain must still be confirmed at
full size, as was done here.

### Halo

The local step lifts dark pixels near bright edges. Measured on the
synthetic edge of `LocalToneStepTests` (400x400, a dark 0.15 region with a
±0.03 sine meeting a flat 0.7 at x = 200), Shadows +100, `Local.ToneBlend` 1:
the lift per column (mean over the 64 middle rows and one sine period) less
the lift far from the edge. Measured again on 2026-12-29 with the coefficients
that M11 Part D left (epsilon 0.114, `Tone.ShadowsStrength` 0.113,
`Tone.ShadowsEnd` 0.874; the lift far from the edge is 8 codes):

| ToneRadius | Scaled radius at 400 px | Peak excess lift | Excess of 1 code or more within |
|---|---:|---:|---:|
| 299 (the default) | 20 px | 15.2 codes | 29 px |
| 450 | 30 px | 16.0 codes | 46 px |
| 600 | 40 px | 16.5 codes | 60 px |

The peak hardly changes with the radius; the reach grows with it. (With M10's
own coefficients the figures were 14 codes and 32, 50 and 68 px.) M23 makes the
halo smaller: see the end of this document.

### Limits

- Still 36 files, not the `--limit 48` fit (95 files; the TODO item stays open).
- The radius ran to its bound at 600 as at 300; a better optimum may need a
  different base (not only a wider radius).

## M11 Part A: tone bias diagnosis

Measured 2026-12-24. M4 fitted `Tone.ContrastStrength` and
`Tone.WhitesStrength` to about 0, and its fit B, allowed below zero, reversed
both. Part A measures why, with DevelopFit's alignment-free tone metrics
(`--tone-report`): `CoarseDeltaE` (ΔE2000 on block-averaged images),
`LumaShift` (mean L* of the render less the reference's), `ContrastRatio` (L*
spread of the render over the reference's) and the L* shift at each decile
`Q10` to `Q90`. No render changed. Verdict: **H1**, the base render's tone.

### Runs

Both on the whole set at full size, from a frozen build of commit f5b7c87
(`scratchpad\m11bin`; the runs' `tone.md` and `summary.md` say "Commit:
unknown"):

```
DevelopFit H:\git\dngSharp\tests\testdata --tone-report --out <scratch>\m11-d0
DevelopFit H:\git\dngSharp\tests\testdata --tone-report --out <scratch>\m11-db `
  --tune Tone.ContrastStrength=-0.45 --tune Tone.WhitesStrength=-0.286
```

`m11-d0` is the defaults. `m11-db` reverses Contrast and Whites as M4's fit B
did, everything else at its default. `m11-d0` matches `m10-a0` in all 15
result columns they share, on all 266 files, with 0 differences, so Part A
changes no output. "all" is 7.0604 over 243 files at D0 and 6.726 at DB.

Every file of the set has `Hdr` False: the `-HDR` in some names does not
mean HDR output. So the `Hdr` group is empty and `not Hdr` equals `all`.

### Tone metrics

From the two runs' `tone.md`, D0 then DB for each group:

| Group | Run | Files | MeanDeltaE | CoarseDeltaE | LumaShift | ContrastRatio | Q10 | Q20 | Q30 | Q40 | Q50 | Q60 | Q70 | Q80 | Q90 |
|---|---|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|---:|
| all | D0 | 243 | 7.0604 | 6.1794 | 2.9113 | 1.1386 | -0.1691 | 0.4189 | 1.1181 | 1.5436 | 1.9695 | 3.5033 | 4.8008 | 5.7794 | 6.7802 |
| all | DB | 243 | 6.726 | 5.8231 | 1.3976 | 1.0625 | 0.2276 | 0.4757 | 0.6741 | 0.5877 | 0.4807 | 1.6136 | 2.4469 | 2.7955 | 3.1872 |
| tone sliders | D0 | 168 | 7.7198 | 6.768 | 2.0114 | 1.1157 | -0.9077 | 0.1024 | 1.2292 | 1.9071 | 2.1982 | 2.8268 | 3.4351 | 3.7917 | 4.0369 |
| tone sliders | DB | 168 | 7.236 | 6.2527 | -0.1782 | 1.0056 | -0.3339 | 0.1845 | 0.5869 | 0.5244 | 0.0446 | 0.0935 | 0.0304 | -0.5244 | -1.1601 |
| no tone sliders | D0 | 75 | 5.5835 | 4.861 | 4.9273 | 1.1899 | 1.4853 | 1.128 | 0.8693 | 0.7293 | 1.4573 | 5.0187 | 7.86 | 10.232 | 12.9253 |
| no tone sliders | DB | 75 | 5.5835 | 4.861 | 4.9273 | 1.1899 | 1.4853 | 1.128 | 0.8693 | 0.7293 | 1.4573 | 5.0187 | 7.86 | 10.232 | 12.9253 |
| LensProfileEnable | D0 | 48 | 8.6089 | 6.3178 | -4.465 | 0.9753 | -3.6792 | -4.4979 | -4.1708 | -4.6146 | -5.3875 | -5.1833 | -4.7979 | -5.0042 | -4.5708 |
| LensProfileEnable | DB | 48 | 8.8941 | 6.6059 | -4.6819 | 0.9399 | -3.0958 | -3.8417 | -3.4979 | -4 | -4.9708 | -5.1292 | -5.3833 | -6.2125 | -6.6 |
| no LensProfileEnable | D0 | 195 | 6.6792 | 6.1453 | 4.7271 | 1.1788 | 0.6949 | 1.6292 | 2.42 | 3.0595 | 3.7805 | 5.6415 | 7.1636 | 8.4338 | 9.5744 |
| no LensProfileEnable | DB | 195 | 6.1923 | 5.6304 | 2.8941 | 1.0926 | 1.0456 | 1.5385 | 1.701 | 1.7169 | 1.8226 | 3.2733 | 4.3744 | 5.0128 | 5.5964 |
| not Hdr | D0 | 243 | 7.0604 | 6.1794 | 2.9113 | 1.1386 | -0.1691 | 0.4189 | 1.1181 | 1.5436 | 1.9695 | 3.5033 | 4.8008 | 5.7794 | 6.7802 |
| not Hdr | DB | 243 | 6.726 | 5.8231 | 1.3976 | 1.0625 | 0.2276 | 0.4757 | 0.6741 | 0.5877 | 0.4807 | 1.6136 | 2.4469 | 2.7955 | 3.1872 |

The change D0 → DB (negative is closer to Camera Raw):

| Group | Files | MeanDeltaE | CoarseDeltaE |
|---|---:|---:|---:|
| all | 243 | -0.3344 | -0.3563 |
| tone sliders | 168 | -0.4838 | -0.5153 |
| no tone sliders | 75 | 0 | 0 |
| LensProfileEnable | 48 | +0.2852 | +0.2881 |
| no LensProfileEnable | 195 | -0.4869 | -0.5149 |
| not Hdr | 243 | -0.3344 | -0.3563 |

The files without tone sliders are identical in both runs, as they should be:
the two strengths scale sliders those files do not have.

### White point at DB

At `Tone.WhitesStrength` -0.286 the Whites term is `x - 0.286 * w * x^7.98`
(`w` the slider over 100), so a file with `Whites2012` above 0 mainly gets a
lower white point, not a clipped top. Measured with `ToneSliders.Build` on
each file's own sliders at the DB tuning (a scratch console, not committed):
on the 160 tone files with `Whites2012` above 0, an input of 1.0 comes out at
0.8112 to 0.9877 (median 0.8687; 0.81 to 0.84 at `Whites2012` 50). Only the
64 files with `Whites2012` of 44 or more get any flat top, and it starts at an
input of 0.9817 or higher; the curve is flat above 0.89 only at
`Whites2012` 100, and the set's highest value is 50. The 6 files with a
negative `Whites2012` are the ones DB does clip: there the reversed term
lifts the top above 1, and the curve is flat from 0.961 to 0.990 up.

The tone files split by `crs:Whites2012`, read from each file's embedded XMP
(the set has no `.xmp` sidecars):

| Tone files | Files | MeanDeltaE D0 → DB | Gain | CoarseDeltaE D0 → DB | Gain | Closer at DB |
|---|---:|---:|---:|---:|---:|---:|
| `Whites2012` > 0 (4 to 50, median 39.5) | 160 | 7.7961 → 7.2749 | 0.5212 | 6.8340 → 6.2793 | 0.5547 | 81 |
| the rest (6 negative, 2 at 0 or absent) | 8 | 6.1931 → 6.4587 | -0.2656 | 5.4479 → 5.7195 | -0.2716 | 0 |

On the 160, `LumaShift` goes 1.9022 → -0.4177 and `ContrastRatio` 1.1142 →
0.9987. DB also reverses Contrast, and no run separates the two sliders, so
how much of the gain each gives is not known. The gain is uneven: only 81 of
the 160 move closer and 79 move away, and the next section shows where it
comes from. Within the 160, the 44 `LensProfileEnable`
files get worse (8.8897 → 9.1979) and the other 116 gain 0.8359 (7.3813 →
6.5454). None of the other 8 tone files gets closer: the 6 with a negative
`Whites2012` get worse, and `IMG_9570-HDR` and `IMG_9570-HDR-2`, with
neither Contrast nor Whites, do not change.

### Where DB's gain comes from

DB's net gain on the tone files comes from a small group of files with a
strongly negative `Exposure2012` that Mige renders far too bright. The 18
tone files with `Exposure2012` below -2.5 (read from the embedded XMP) are
all `IMG_09xx-HDR` merges, with `Whites2012` above 0 and neither
`HDREditMode` nor `LensProfileEnable`. They are the files the M1 section
already flags as far brighter than the reference ("Reading the numbers",
`IMG_0926-HDR`). DB brings every one of them closer:

| File | `Exposure2012` | `LumaShift` D0 | MeanDeltaE D0 → DB |
|---|---:|---:|---|
| `IMG_0908-HDR` | -3.27 | +27.6347 | 22.3661 → 15.0669 |
| `IMG_0911-HDR` | -3.29 | +30.6351 | 24.6247 → 20.501 |
| `IMG_0914-HDR` | -3.28 | +29.8259 | 24.0426 → 19.6858 |
| `IMG_0917-HDR` | -2.87 | +21.8608 | 18.0525 → 15.8915 |
| `IMG_0920-HDR` | -2.58 | +15.7195 | 13.4943 → 12.9202 |
| `IMG_0923-HDR` | -3.33 | +28.2652 | 22.8321 → 13.8287 |
| `IMG_0926-HDR` | -3.21 | +34.6513 | 27.0365 → 24.9309 |
| `IMG_0932-HDR` | -3.06 | +17.5900 | 16.249 → 12.4379 |
| `IMG_0935-HDR` | -3.1 | +20.2522 | 17.6736 → 12.3501 |
| `IMG_0938-HDR` | -3.29 | +26.5604 | 22.2961 → 16.5797 |
| `IMG_0941-HDR` | -3.3 | +24.7151 | 21.0256 → 14.9488 |
| `IMG_0944-HDR` | -3.27 | +25.4287 | 21.3344 → 15.0075 |
| `IMG_0947-HDR` | -3.3 | +23.8561 | 21.0142 → 15.1209 |
| `IMG_0950-HDR` | -3.39 | +26.3888 | 22.8422 → 15.8591 |
| `IMG_0953-HDR` | -3.27 | +24.4989 | 21.3262 → 15.3392 |
| `IMG_0956-HDR` | -3.21 | +24.6763 | 21.1265 → 15.0206 |
| `IMG_0959-HDR` | -3.19 | +24.9643 | 21.2086 → 15.5537 |
| `IMG_0983-HDR` | -2.69 | +22.0549 | 17.3044 → 10.8282 |
| **the 18** (mean; median `Exposure2012` -3.27) | | +24.9766 | 20.8805 → 15.6595 |
| **the other 150 tone files** (mean) | | -0.7445 | 6.1405 → 6.2252 |

Summed over the files, DB gains 93.98 in MeanDeltaE on the 18 (5.221 each,
CoarseDeltaE 5.635 each), against 81.27 over all 168 tone files. On the other
150 it is net worse: 63 move closer, and the mean change is a loss of 0.0847
in MeanDeltaE and 0.099 in CoarseDeltaE. On the 105 of those 150 without
`LensProfileEnable` it is flat (a gain of 0.0093 in MeanDeltaE, a loss of
0.0098 in CoarseDeltaE), although their `ContrastRatio` at D0 is 1.1338.
Within the 160 files with `Whites2012` above 0, the 142 other than the 18
lose 0.0745. Ranked by gain instead, the 18 largest gains sum to 96.47 and
are 16 of these files plus `IMG_0995-HDR` (`Exposure2012` -2.42) and
`IMG_8470-HDR` (0.31); the other 150 then lose 0.1013 each on average.

By `Exposure2012`, on the tone files without `LensProfileEnable`, the D0
`LumaShift` falls with the exposure: +24.98 below -2.5 (18 files), +4.44 from
-2.5 to -1.5 (12), -3.82 from -1.5 to -0.5 (4), +1.01 from -0.5 to 0.5 (43)
and +0.47 above 0.5 (46).

So the reversal does not help outside these files. Most likely the fit
reverses Contrast and Whites because of these 18, where strongly negative
exposure (or these merges' highlight handling) leaves Mige far too bright,
not to undo a general base bias. This is from the DB probe; whether M4's own
fit was driven by the same files needs a fit run.

### Verdict

The rules, in the plan's order:

1. **H5 does not hold.** On `tone sliders`, DB's gain in CoarseDeltaE
   (0.5153) is not less than a third of its gain in MeanDeltaE (0.4838 / 3 =
   0.1613); it is larger than the MeanDeltaE gain. DB's gain is tone, not
   per-pixel alignment or detail. Nor is it concentrated in
   `LensProfileEnable`: those 48 files get worse (MeanDeltaE 8.6089 →
   8.8941) while the other 195 gain 0.4869 (6.6792 → 6.1923). On the tone
   files alone the 45 lens-profile files get worse (8.7409 → 9.0450) and the
   other 123 gain 0.7720 (7.3462 → 6.5742). On the 150 tone files other
   than the 18 of the previous section, neither metric gains.
2. **H1 holds.** On `no tone sliders` at D0, the mean ContrastRatio is
   1.1899, outside 0.97–1.03, and the mean LumaShift is +4.9273 L*, above 1.
   Mige's base render is brighter and more contrasty than Camera Raw's, mostly
   in the upper deciles: +0.7 to +1.5 L* at Q10 to Q50, then +5.0 (Q60), +7.9
   (Q70), +10.2 (Q80) and +12.9 L* (Q90).
3. **H3 does not hold.** The tone files at D0 have a ContrastRatio of 1.1157,
   above 1.03, but the rule also needs the files without tone sliders to be
   within 0.97–1.03, and they are at 1.1899 (and rule 3 applies only if rule
   2 does not).

Only H1 holds. It is the verdict by the plan's rules, because the files
without tone sliders are biased. It is a separate finding from the reversal:
the bias on the no-tone files is not shown to be what drives the fit's
reversal, which most likely comes from the 18 negative-exposure files above.

The no-tone files split by `crs:HDREditMode` (from the embedded XMP), at D0:

| No-tone files | Files | MeanDeltaE | CoarseDeltaE | LumaShift | ContrastRatio | Q10 | Q50 | Q90 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| `HDREditMode` 1 | 57 | 5.288 | 4.8405 | 4.869 | 1.2107 | 0.7877 | 1.1754 | 13.6193 |
| the rest | 18 | 6.5191 | 4.9257 | 5.1119 | 1.124 | 3.6944 | 2.35 | 10.7278 |

`HDREditMode` is not applied: it is set, and named in the `not applied` part
of `Reason`, on 139 of the 243 compared files. On those files the reference is Camera Raw's SDR
rendering of an HDR edit, a tone path Mige does not implement. The 57 carry
the strongest contrast bias. 16 of the other 18 are the `none` files below,
whose low `DetailRatio` means they should be used with care.

The lens-profile files go the other way: at D0 they are darker than Camera
Raw (`LumaShift` -4.465, every decile -3.7 to -5.4 L*), likely Camera Raw's
compensation for the profile's vignetting. This is an observation only;
lens profile correction stays out of scope.

45 of the 48 lens-profile files are tone files, so the pooled `tone sliders`
figures add two opposite shifts. At DB the pooled `LumaShift` -0.1782 and
`ContrastRatio` 1.0056 are -5.0079 and 0.928 on the 45 lens-profile files
and +1.5888 and 1.034 on the other 123: the bias is not gone, and Part B
should not read the pooled DB values as if it were. Without the lens-profile
files, the tone and no-tone files look close at D0 (`LumaShift` +4.4947 and
+5.124, `ContrastRatio` 1.1705 and 1.1929 over 123 and 72 files), but that
is averaging: the tone figure is the 18 files at +24.98 with the other 105
at +0.98, not a shared bias.

### Next questions for Part B

In this order:

1. Negative `Exposure2012` on the `IMG_09xx-HDR` merges: why do the 18 files
   render about 25 L* too bright?
2. `HDREditMode`: how much of the no-tone files' bias is Camera Raw's SDR
   rendering of an HDR edit (57 of the 75), rather than Mige's base render?
3. Then the base render's tone itself: the camera profile's tone curve
   against Camera Raw's default curve, an exposure baseline (applied by one
   and not the other, or differently), and the Look. On the Look: the 16 files with no sliders and
no Look (`none`) show the bias too (`LumaShift` +5.9562, `ContrastRatio`
1.1336), as do the 59 with only a Look (+4.6483, 1.2051). The `none` files
have an unusually low `DetailRatio` (0.2142), so use them with care.

### Limits

- DB is one point (M4's fit B values), not a fit; it shows the direction,
  not the size of a fix.
- DB changes Contrast and Whites together, so it does not tell how much of
  the gain each slider gives.
- DB lowers the white point of the 160 files with `Whites2012` above 0 (to
  0.81 to 0.99) and clips the top of the 6 with a negative value, so its
  scores mix the bias it undoes with those side effects.

## M11 Part B: negative exposure

Measured 2026-12-25. Part A's 18 `IMG_09xx-HDR` files with `Exposure2012`
below -2.5 render about 25 L* too bright. dngSharp's native render keeps
white at white under a negative exposure and compresses the tones below it.
Part B probes its two opt-in modes: `LinearNegativeExposure` (the white point
moves by 2^-exposure, as a linear exposure does) and `RecoverHighlights` (values
above the camera white are kept and rolled off). Verdict: **`linear+recover`**.

### Runs

Both on the whole set at full size, from a frozen build of commit 7bc0cb2
(`scratchpad\m11bbin`; the runs' `tone.md` and `summary.md` say "Commit:
unknown"):

```
DevelopFit H:\git\dngSharp\tests\testdata --tone-report --linear-negative-exposure --out <scratch>\m11b-l
DevelopFit H:\git\dngSharp\tests\testdata --tone-report --linear-negative-exposure --recover-highlights --out <scratch>\m11b-lr
```

`m11-d0` (Part A, commit f5b7c87) is the defaults run. The commits between
f5b7c87 and 7bc0cb2 change only DevelopFit's flag plumbing and docs, and
without the flags nothing changes: on all 213 files of the set (compared or
not) with `Exposure2012` of 0 or more, every column of `m11b-l` equals
`m11-d0`.

Each probe switches its mode on for every file; adoption would switch it on
only where `Exposure2012` < 0. So each candidate is scored as a **mix**:
the probe's row for a file with `Exposure2012` < 0 (read from the embedded
XMP; the set has no sidecars, and a missing value is 0), the `m11-d0` row for
every other file. `mix(L)` takes `m11b-l`, `mix(LR)` takes `m11b-lr`. The
compared files are the 243 of the runs' "all" group: Status `Compared` in all
three runs, less the 4 excluded for local adjustments (`IMG_1932-Enhanced-NR`,
`IMG_1952-Enhanced-NR`, `IMG_9564-HDR`, `IMG_9569-HDR`, all with a positive
exposure). Of the 243, 52 have `Exposure2012` < 0: the 18, and 34 others from
-2.42 to -0.05.

### Tables

Means over each group; "Closer" is how many files have a lower MeanDeltaE
than at D0:

| Files | Run | Files | MeanDeltaE | CoarseDeltaE | LumaShift | ContrastRatio | Closer |
|---|---|---:|---:|---:|---:|---:|---:|
| all compared | D0 | 243 | 7.0604 | 6.1794 | +2.9113 | 1.1386 | |
| all compared | mix(L) | 243 | 6.6236 | 5.7793 | -0.6022 | 1.0474 | 20 |
| all compared | mix(LR) | 243 | 6.2662 | 5.4198 | -0.3353 | 1.0623 | 32 |
| `Exposure2012` < 0 | D0 | 52 | 12.0608 | 10.9502 | +9.2626 | 1.2184 | |
| `Exposure2012` < 0 | mix(L) | 52 | 10.0195 | 9.0805 | -7.1563 | 0.7922 | 20 |
| `Exposure2012` < 0 | mix(LR) | 52 | 8.3494 | 7.4007 | -5.9092 | 0.8617 | 32 |
| the 18 (< -2.5) | D0 | 18 | 20.8805 | 20.4558 | +24.9766 | 1.3847 | |
| the 18 (< -2.5) | mix(L) | 18 | 11.5191 | 11.1911 | -8.6217 | 0.6164 | 18 |
| the 18 (< -2.5) | mix(LR) | 18 | 8.1671 | 7.8302 | -6.5187 | 0.7517 | 18 |
| other negative | D0 | 34 | 7.3915 | 5.9179 | +0.9434 | 1.1303 | |
| other negative | mix(L) | 34 | 9.2256 | 7.9631 | -6.3805 | 0.8852 | 2 |
| other negative | mix(LR) | 34 | 8.4459 | 7.1733 | -5.5865 | 0.9199 | 14 |

The other negative files split three ways. Linear changes nothing on 19 of
them (`Exposure2012` -0.91 to -0.05): their `BaselineExposure` (DNG tag
50730) of 0.61 to 1.20 makes the total exposure positive (+0.29 or more),
and dngSharp moves the white point only for a negative total (the 33 files
linear changes have a total of -0.08 or less); there recovery alone gains 0.0257 (7.0418 →
7.0161, 11 closer). It helps 2 of the 3 `Enhanced-NR` files (-0.63 to -0.26;
9.4491 → 8.6237 with linear, 8.5401 with recovery). It badly hurts the 12
other `IMG_09xx-HDR` merges (-2.42 to -1.78): MeanDeltaE 7.4309 → 12.8338
with linear and 10.6862 with recovery, `LumaShift` +4.444 → -16.0703 and
-13.7737; only one gets closer, and only with recovery. Summed over the files,
`mix(L)` gains 168.51 on the 18 and loses 62.36 on the other 34; `mix(LR)`
gains 228.84 and loses 35.85.

The 18, file by file:

| File | `Exposure2012` | `LumaShift` D0 | L | LR | MeanDeltaE D0 | L | LR |
|---|---:|---:|---:|---:|---:|---:|---:|
| `IMG_0908-HDR` | -3.27 | +27.6347 | -10.5043 | -8.0188 | 22.3661 | 13.3504 | 8.9615 |
| `IMG_0911-HDR` | -3.29 | +30.6351 | -7.3575 | -5.1179 | 24.6247 | 11.7164 | 7.1293 |
| `IMG_0914-HDR` | -3.28 | +29.8259 | -7.7467 | -5.5649 | 24.0426 | 11.9332 | 7.3383 |
| `IMG_0917-HDR` | -2.87 | +21.8608 | -6.1330 | -4.9437 | 18.0525 | 7.7721 | 5.9852 |
| `IMG_0920-HDR` | -2.58 | +15.7195 | -8.0357 | -7.3751 | 13.4943 | 8.6954 | 7.4798 |
| `IMG_0923-HDR` | -3.33 | +28.2652 | -10.4735 | -8.1006 | 22.8321 | 13.2444 | 9.6348 |
| `IMG_0926-HDR` | -3.21 | +34.6513 | -2.8692 | -0.3219 | 27.0365 | 9.5688 | 6.0436 |
| `IMG_0932-HDR` | -3.06 | +17.5900 | -12.0648 | -10.6187 | 16.249 | 13.6856 | 11.3704 |
| `IMG_0935-HDR` | -3.1 | +20.2522 | -10.0316 | -8.3934 | 17.6736 | 12.4716 | 9.9159 |
| `IMG_0938-HDR` | -3.29 | +26.5604 | -9.1140 | -6.5320 | 22.2961 | 11.9026 | 7.7894 |
| `IMG_0941-HDR` | -3.3 | +24.7151 | -11.1213 | -8.3702 | 21.0256 | 13.2934 | 9.3613 |
| `IMG_0944-HDR` | -3.27 | +25.4287 | -9.8218 | -7.1021 | 21.3344 | 12.0069 | 7.8372 |
| `IMG_0947-HDR` | -3.3 | +23.8561 | -9.1352 | -6.9162 | 21.0142 | 12.1269 | 8.8823 |
| `IMG_0950-HDR` | -3.39 | +26.3888 | -9.3593 | -6.5846 | 22.8422 | 12.0162 | 8.3064 |
| `IMG_0953-HDR` | -3.27 | +24.4989 | -8.2817 | -6.2196 | 21.3262 | 11.7124 | 8.3992 |
| `IMG_0956-HDR` | -3.21 | +24.6763 | -8.0065 | -5.9429 | 21.1265 | 11.4379 | 7.9922 |
| `IMG_0959-HDR` | -3.19 | +24.9643 | -8.0047 | -5.8563 | 21.2086 | 11.2132 | 7.7209 |
| `IMG_0983-HDR` | -2.69 | +22.0549 | -7.1305 | -5.3584 | 17.3044 | 9.1961 | 6.8595 |

Every one of the 18 gets closer under both modes, and closer with recovery
than with linear alone. Over all 52 negative files, recovery beats linear
alone on 43.

**Files with `Exposure2012` of 0 or more** (191 compared), not used in the
mixes; they show what an ungated mode would cost. Linear changes none of them.
Recovery changes some column on 87 and MeanDeltaE on 77: 70 closer, 7 worse
(by at most 0.0049). Their mean
MeanDeltaE goes 5.699 → 5.6933 (a gain of 0.0058; CoarseDeltaE 4.8805 →
4.8745), 1.10 summed, of which 0.63 is five files (`IMG_9359-HDR` alone
0.34). So recovery costs nothing there; it is a slight gain. The probes'
ungated "all" (6.6236 and 6.2616 in `tone.md`) differ from the mixes only by
that: the ungated recovery gain over all files, 194.10 summed, is 192.99 on
the 52 negative files and 1.10 on the rest, so it is a negative-exposure
effect, not a general one.

### Verdict

The rules, in the plan's order:

1. **`linear` is adopted.** mean(`mix(L)`) 6.6236 ≤ mean(D0) 7.0604 − 0.02 =
   7.0404, over all 243 compared files.
2. **`linear+recover` replaces it.** mean(`mix(LR)`) 6.2662 ≤
   mean(`mix(L)`) 6.6236 − 0.02 = 6.6036.
3. Does not apply.

Verdict: **`linear+recover`**. Task 3 switches both modes on in
`DevelopRenderer.Plan` for develop renders whose exposure is negative.

**The modes overcorrect.** The verdict stands by the rules, which were set
before the data, and the net gain over all files is 0.79. But the 18 end
about 6.5 L* too dark (`LumaShift` -6.52 at `mix(LR)`), and the other 34
negative-exposure files are worse on average than at D0: MeanDeltaE 7.39 → 8.45 at
`mix(LR)` (9.23 at `mix(L)`). Among them, the 12 other `IMG_09xx-HDR` merges
(-2.42 to -1.78) go 7.43 → 10.69. A partial negative-exposure mode is a
Part C question: dngSharp 0.2.2 has no knob between native and linear.

### The 18 under `mix(LR)`

The adopted modes overshoot: the 18 go from far too bright to too dark.
Their mean `LumaShift` goes +24.98 → -6.52 L* (from -10.62 on
`IMG_0932-HDR` to -0.32 on `IMG_0926-HDR`), darker at every decile and most
in the highlights (Q10 -0.76, Q50 -6.59, Q90 -13.11 L*; at D0 +14.48, +33.54,
+20.1), with a `ContrastRatio` of 0.7517 against 1.3847. MeanDeltaE falls
from 20.88 to 8.17 (5.99 to 11.37, median 7.91), still well above the 5.70 of
the files with non-negative exposure.

For most negative files Camera Raw's reference lies between dngSharp's native
tone and a linear one, by `LumaShift`: of the 33 files linear changes, 28 are
too bright natively and too dark with linear (all 18, and 10 of the 12 other
merges, though `IMG_0971-HDR` is about neutral natively at +0.02). The other
5 are already too dark natively and darker with linear: `IMG_0962-HDR`
(-2.56 → -21.45) and `IMG_0965-HDR` (-2.75 → -21.77), and the 3
`Enhanced-NR` files (-7.04 to -0.34 → -8.07 to -2.10). The 12 merges end
16.07 L* too dark with linear alone and 13.77 with recovery. No run isolates
the exposure from the baseline exposure, profile curve, Look or HDR edit, so
this does not show where Camera Raw's negative exposure sits. The refit next,
and Part C, start from this base.

### Limits

- Both modes are all or nothing: no run tries a partial white-point move
  between native and linear, which the overshoot suggests is closer.
- Task 3 gates on the develop exposure (`options.Exposure` + `Exposure2012`
  < 0), the same gate the mixes used, so its confirmation run must reproduce
  `mix(LR)`. dngSharp's linear mode also gates itself on the total exposure
  (with the baseline exposure), so 19 negative files see no linear change.
  Recovery applies whenever the develop exposure is negative.
- 30 of the 52 negative-exposure files are `IMG_09xx-HDR` merges, and they
  are 30 of the 33 files linear changes (the other 3 are `Enhanced-NR`). The
  gain may not carry over to other negative exposures.

### Confirmation run

The adopted build, commit 2445993 (a frozen Release build,
`scratchpad\m11b3bin`), ran on the whole set without the mode switches:

```
DevelopFit H:\git\dngSharp\tests\testdata --tone-report --out <scratch>\m11b-a0
```

It reproduces `mix(LR)` exactly: all 28 columns of `results.csv` are equal on
all 243 compared files (52 against `m11b-lr`, 191 against `m11-d0`), and on
the other 23 rows too. "all" is 6.2662. `m11b-a0` is the new defaults run.

## M11 Part B: tone refit

Measured 2026-12-25, on the negative-exposure base of the section above.
`Tone.ContrastStrength` and `Tone.WhitesStrength` have their normal range
again (`Min` 0, commit 463a912), and the ten `Tone.*` coefficients were
refitted. Verdict: **accepted**. The gain is on the 30 `IMG_09xx-HDR` merges
with a negative exposure; the other tone files do not gain.

### Fit

From a frozen Release build of commit 463a912 (`scratchpad\m11b4bin`):

```
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m11b-fit3 --group-contains Contrast2012 --sdr-only --exclude-setting LensProfileEnable --limit 16 --proxy 4 --fit Tone.ContrastStrength,Tone.ContrastPivot,Tone.HighlightsStrength,Tone.HighlightsStart,Tone.ShadowsStrength,Tone.ShadowsEnd,Tone.WhitesStrength,Tone.WhitesPower,Tone.BlacksStrength,Tone.BlacksPower --iterations 3
```

This is M4's command with `--limit 16` in place of `--limit 48` (ruling
B4-1). DevelopFit's budget for prepared negatives is fixed at 8 GB
(`Runner.MemoryBudgetBytes`, no option), and cases that fail the proxy check
are held at full size: `--limit 48` failed at case 40 of 70 and `--limit 24`
at case 41 of 46. 16 is the selection M9 and M10 fitted within the budget. It
gave 37 cases, 1 of them excluded for local adjustments (`IMG_9569-HDR`) and 2
dropped as duplicates (`IMG_9633-HDR-2`, `IMG_9645-HDR-2`), so 34 were
fitted; 8 are `IMG_09xx-HDR` merges. The fit
objective (mean `MeanDeltaE`) went 5.7608 -> 5.394. The result is therefore
not a like-for-like comparison with M4's fit.

`fit.md`'s passes (values to 6 figures, as written; the names are without
`Tone.`):

| Coefficient | Start | Pass 1 | Pass 2 | Pass 3 | New default |
|---|---:|---:|---:|---:|---:|
| `ContrastStrength` | 0.00621 | 0.00621 | 0.00621 | 0.00621 | 0.00621 |
| `ContrastPivot` | 0.798 | 0.201863 | 0.798137 | 0.798137 | 0.798 |
| `HighlightsStrength` | 0.193 | 0.0435322 | 0.162159 | 0.162159 | 0.162 |
| `HighlightsStart` | 0.567 | 0.797516 | 0.797516 | 0.797516 | 0.798 |
| `ShadowsStrength` | 0.106 | 0.13932 | 0.141833 | 0.141833 | 0.142 |
| `ShadowsEnd` | 0.613 | 0.630331 | 0.632816 | 0.636836 | 0.637 |
| `WhitesStrength` | 0.00311 | 0.00310562 | 0.00310562 | 0.00310562 | 0.00311 |
| `WhitesPower` | 7.98 | 7.98 | 7.98 | 7.98 | 7.98 |
| `BlacksStrength` | 0.122 | 0.137767 | 0.145898 | 0.149004 | 0.149 |
| `BlacksPower` | 1.02 | 1.02 | 1.02 | 1.02 | 1.02 |
| objective | 5.7608 | 5.4673 | 5.3945 | 5.394 | |

The new defaults are the pass 3 values rounded to 3 significant figures, as
M4's were. `HighlightsStart` ends next to its upper bound of 0.8, so the
Highlights term, global and local (`LocalToneStep` reads the same `Tone.*`
values), now acts only on the brightest gamma values. The `Local.*` values
stay as fitted in M9.

### Acceptance

The whole set at full size from the same build, with the pass 3 values as
`--tune` (unrounded) and `--tone-report`, into `<scratch>\m11b-a1`, against
`m11b-a0` (the defaults run above). The rule: the mean `MeanDeltaE` of the
files with tone sliders falls by at least 0.02, and the files without are
unchanged. Each cell is `m11b-a0` -> `m11b-a1`:

| Files | Count | MeanDeltaE | CoarseDeltaE | LumaShift | ContrastRatio |
|---|---:|---:|---:|---:|---:|
| tone sliders | 168 | 6.571 -> 6.1949 | 5.6693 -> 5.2681 | -2.6847 -> -0.6295 | 1.0053 -> 1.0422 |
| no tone sliders | 75 | 5.5835 -> 5.5835 | 4.861 -> 4.861 | +4.9273 -> +4.9273 | 1.1899 -> 1.1899 |
| all | 243 | 6.2662 -> 6.0062 | 5.4198 -> 5.1424 | -0.3353 -> +1.0856 | 1.0623 -> 1.0878 |

The tone files fall by 0.376, and on the 75 files without tone sliders every
column of `results.csv` but `Tuning` is equal. **Accepted.** Of the 168 tone
files, 87 get closer and 81 further; the worst is `IMG_8965-HDR` (3.4887 ->
5.8819).

The rounded defaults were then run on the whole set from commit fb7225d's
frozen build, without `--tune`, into `<scratch>\m11b-a2`: all 243 files give a
MeanDeltaE of 6.0058, against 6.0062 unrounded, and no file moves by more than
0.0144 (`IMG_0962-HDR`). `m11b-a2` is the new defaults run.

Where the gain is:

| Tone files | Count | MeanDeltaE | LumaShift |
|---|---:|---:|---:|
| the 18 (`Exposure2012` < -2.5) | 18 | 8.1671 -> 7.4593 | -6.5187 -> -5.0747 |
| the 12 other negative merges | 12 | 10.6862 -> 6.3285 | -13.7737 -> -7.539 |
| all other tone files | 138 | 6.005 -> 6.0183 | -1.2203 -> +0.5511 |

The net gain comes from the 30 merges that the section above left too dark.
The other 138 tone files are slightly further on average (+0.013), and their
`LumaShift` changes sign, but the average hides a wide spread: 80 get further
and 58 closer, with a median change of +0.12. 50 lose more than 0.5 ΔE (up to
+2.39, `IMG_8965-HDR`) and 28 gain more than 0.5 (mostly the too-dark
`IMG_13xx`/`IMG_14xx-HDR` merges, up to -5.06, `IMG_1468-HDR`). So the refit partly absorbs the overshoot of the
linear negative exposure; a partial mode in Part C would change the base
these values were fitted on, and they should be refitted then. The 12 merges
are now closer than before the negative-exposure change (7.43 at D0).

### Contrast and Whites

**They still fit to about 0.** With the negative-exposure base and the range
back at 0 and up, `Tone.ContrastStrength` did not move from 0.00621 in any
pass and `Tone.WhitesStrength` stayed at 0.00311. So both sliders still have
almost no effect. Mige's render of the negative merges is no longer too
bright, which was M11 Part A's reading of the reversed fit, but that alone
does not give the two sliders a positive strength. This fit cannot go below
0, so it does not say whether a reversed one would still lower the error.
`ContrastPivot` means little while the strength is about 0.

### Left for Part C

- `HDREditMode`: Camera Raw's SDR rendering of an HDR edit, not applied by
  Mige (57 of the 75 files without tone sliders have such references).
- The base render's tone: the profile tone curve, baseline exposure and Look.
  Without any tone slider Mige's render is still brighter than Camera Raw's
  (`LumaShift` +4.93 L*) and more contrasty (`ContrastRatio` 1.19); the refit
  cannot change these files.
- Negative exposure: a mode between native and linear (the 18 are still 5.07
  L* too dark, the other 12 merges 7.54), then a refit of `Tone.*`.

## M11 Part C: HDR edits' SDR rendering

Measured 2026-12-25. An HDR edit (`crs:HDREditMode="1"`) has a plain SDR
reference, Camera Raw's SDR rendering of the edit, which Mige did not imitate.
`HdrSdrCurve` is one more curve, last in the tone composition, fitted here.
Verdict: **accepted** by the rule below. The gain is on the HDR edits without
tone sliders; the HDR edits with tone sliders are further on average.

### Runs

All from a frozen Release build of commit f78bc70 (`scratchpad\m11c3bin`; the
runs' reports say "Commit: unknown").

The base run, the defaults with the curve off (`Hdr.SdrStrength` 0):

```
DevelopFit H:\git\dngSharp\tests\testdata --tone-report --compare <scratch>\m11b-a2 --out <scratch>\m11c-b0
```

Its `compare.md` against `m11b-a2` changes no file (all 243 at 6.0058), as the
commits before it change no render. The fit:

```
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m11c-hfit --where HDREditMode=1 --exclude-setting Exposure2012 --exclude-setting Contrast2012 --exclude-setting LensProfileEnable --sdr-only --proxy 4 --memory-budget 16 --tune Hdr.SdrStrength=0.1 --fit Hdr.SdrStrength,Hdr.SdrStart,Hdr.SdrEnd --iterations 3
```

The whole set at full size with the fitted values:

```
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m11c-h1 --tune Hdr.SdrStrength=0.169697 --tune Hdr.SdrStart=0.227096 --tune Hdr.SdrEnd=1.8065 --tone-report --compare <scratch>\m11c-b0
```

### Fit

71 cases were prepared, of which 56 scored (15 have no reference JPEG). The
objective is the mean `MeanDeltaE`. The names are without `Hdr.`:

| Coefficient | Bounds | Start | Pass 1 | Pass 2 | Pass 3 | New default |
|---|---|---:|---:|---:|---:|---:|
| `SdrStrength` | 0 to 0.5 | 0.1 | 0.186918 | 0.176275 | 0.169697 | 0.17 |
| `SdrStart` | 0 to 0.9 | 0.5 | 0.355609 | 0.277252 | 0.227096 | 0.227 |
| `SdrEnd` | 1 to 2 | 1.5 | 1.66253 | 1.75078 | 1.8065 | 1.81 |
| objective | | 4.0783 | 2.9081 | 2.7026 | 2.619 | |

No value is within 1% of a bound. The objective was still falling at pass 3,
and `SdrStart` and `SdrEnd` were still moving, so more passes might lower it
further. The new defaults are the pass 3 values rounded to 3 significant
figures.

### Acceptance

The rule, set before the runs, judges the target group `HDREditMode` of
`m11c-h1\compare.md`: its mean `MeanDeltaE` falls by at least 0.02, the median
per-file change is at most 0, no more files are worse by over 0.5 ΔE than are
better by over 0.5 ΔE, and no file outside the group changes.

| Group | Files | MeanBefore | MeanAfter | MeanChange | MedianChange | Worse | Better | Unchanged | WorstName | WorstChange | BestName | BestChange | OutsideChanged | Pass |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---|---:|---:|---|
| all | 243 | 6.0058 | 5.5383 | -0.4675 | 0 | 37 | 83 | 104 | `IMG_8284-HDR` | 4.4646 | `IMG_8719-HDR-Pano` | -4.7285 | 0 | pass |
| tone sliders | 168 | 6.1943 | 6.4117 | 0.2174 | 0 | 37 | 28 | 86 | `IMG_8284-HDR` | 4.4646 | `IMG_8257-HDR` | -2.7314 | 57 | fail |
| no tone sliders | 75 | 5.5835 | 3.5819 | -2.0016 | -2.1853 | 0 | 55 | 18 | `IMG_1424-Enhanced-NR` | 0 | `IMG_8719-HDR-Pano` | -4.7285 | 82 | fail |
| HDREditMode | 139 | 5.0786 | 4.2613 | -0.8173 | -1.0517 | 37 | 83 | 0 | `IMG_8284-HDR` | 4.4646 | `IMG_8719-HDR-Pano` | -4.7285 | 0 | pass |
| no HDREditMode | 104 | 7.245 | 7.245 | 0 | 0 | 0 | 0 | 104 | `IMG_0767-Enhanced-NR` | 0 | `IMG_0767-Enhanced-NR` | 0 | 139 | fail |

`HDREditMode` passes: the mean falls by 0.8173, the median change is -1.0517,
37 files are worse and 83 better by over 0.5 ΔE, and no file outside the group
changes. **Accepted.** The other groups' "Changed outside the group" lines are
expected: those groups overlap `HDREditMode`, and the outside condition applies
to the target group only.

The gain is uneven. Splitting the 139 HDR edits (from the two `results.csv`):

| HDR edits | Count | MeanDeltaE | LumaShift | ContrastRatio | Closer | Further |
|---|---:|---:|---:|---:|---:|---:|
| without tone sliders | 57 | 5.288 -> 2.6543 | +4.869 -> -0.0277 | 1.2107 -> 0.9902 | 57 | 0 |
| with tone sliders | 82 | 4.9331 -> 5.3784 | +2.7998 -> -3.0303 | 1.1341 -> 0.8946 | 35 | 47 |

All 37 files worse by over 0.5 ΔE have tone sliders (up to +4.46,
`IMG_8284-HDR`), and those files now end too dark. The curve was fitted on
edits without tone sliders, and the `Tone.*` values were fitted without the
curve, which is the likely reason. The `Tone.*` refit that follows starts from
this base.

### Tone

From `m11c-b0\tone.md` -> `m11c-h1\tone.md` (L*):

| Files | Count | MeanDeltaE | LumaShift | ContrastRatio | Q50 | Q90 |
|---|---:|---:|---:|---:|---:|---:|
| HDREditMode | 139 | 5.0786 -> 4.2613 | +3.6483 -> -1.7991 | 1.1655 -> 0.9338 | +1.2784 -> -2.7122 | +10.1007 -> -2.4504 |
| no HDREditMode | 104 | 7.245 -> 7.245 | -2.326 -> -2.326 | 0.9838 -> 0.9838 | -2.6731 -> -2.6731 | -1.8606 -> -1.8606 |
| all | 243 | 6.0058 -> 5.5383 | +1.0914 -> -2.0246 | 1.0878 -> 0.9552 | -0.4128 -> -2.6955 | +4.9815 -> -2.1979 |

The full-size run used the unrounded fitted values. The rounded defaults were
run over the set later, as the base of the tone refit below (`m11c-h2`): all
243 files give a MeanDeltaE of 5.5379, against 5.5383 unrounded, and no file
moves by more than 0.0088 (`IMG_8284-HDR`).

### Limits

- `HDRMaxValue` is +4 in every HDR edit of the set, so other values were not
  tested; Mige's curve does not read it.
- The seven `SDR*` sliders are 0 in every file, so they were not tested and are
  not applied.
- The curve is one fixed shape for every HDR edit, whatever its content.

## M11 Part C: tone refit

Measured 2026-12-25, on the HDR curve of the section above. The ten `Tone.*`
coefficients were refitted, with `Tone.HighlightsStart` allowed up to 0.95
(commit f78bc70). Verdict: **accepted**. Contrast and Whites no longer fit to
about 0.

### Fit

From a frozen Release build of commit a95423e (`scratchpad\m11c4bin`; the runs'
reports say "Commit: unknown"):

```
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m11c-tfit --group-contains Contrast2012 --sdr-only --exclude-setting LensProfileEnable --limit 16 --proxy 4 --memory-budget 16 --fit Tone.ContrastStrength,Tone.ContrastPivot,Tone.HighlightsStrength,Tone.HighlightsStart,Tone.ShadowsStrength,Tone.ShadowsEnd,Tone.WhitesStrength,Tone.WhitesPower,Tone.BlacksStrength,Tone.BlacksPower --iterations 3
```

This is Part B's command with `--memory-budget 16`. 37 cases were prepared (1
more, `IMG_9569-HDR`, is excluded for local adjustments) and 2 dropped as
duplicates (`IMG_9633-HDR-2`, `IMG_9645-HDR-2`), so 34 were fitted; 25 failed
the proxy check and were held at full size. The fit objective (mean
`MeanDeltaE`) went 5.5558 -> 4.6046.

`fit.md`'s passes (values to 6 figures, as written; the names are without
`Tone.`):

| Coefficient | Bounds | Start | Pass 1 | Pass 2 | Pass 3 | New default |
|---|---|---:|---:|---:|---:|---:|
| `ContrastStrength` | 0 to 2 | 0.00621 | 0.00621 | 0.00621124 | 0.206651 | 0.207 |
| `ContrastPivot` | 0.2 to 0.8 | 0.798 | 0.201863 | 0.798137 | 0.798137 | 0.798 |
| `HighlightsStrength` | 0 to 0.5 | 0.162 | 0.0172209 | 0.0745018 | 0.0663712 | 0.0664 |
| `HighlightsStart` | 0 to 0.95 | 0.798 | 0.864339 | 0.864339 | 0.864339 | 0.864 |
| `ShadowsStrength` | 0 to 0.5 | 0.142 | 0.163119 | 0.144345 | 0.128677 | 0.129 |
| `ShadowsEnd` | 0.2 to 1 | 0.637 | 0.938389 | 0.91734 | 0.896291 | 0.896 |
| `WhitesStrength` | 0 to 1 | 0.00311 | 0.127717 | 0.135848 | 0.154029 | 0.154 |
| `WhitesPower` | 1 to 8 | 7.98 | 4.84405 | 2.24064 | 1.33318 | 1.33 |
| `BlacksStrength` | 0 to 1 | 0.149 | 0.193496 | 0.177234 | 0.164079 | 0.164 |
| `BlacksPower` | 1 to 8 | 1.02 | 1.02 | 1.02 | 1.02 | 1.02 |
| objective | | 5.5558 | 4.7947 | 4.6714 | 4.6046 | |

The new defaults are the pass 3 values rounded to 3 significant figures. Within
1% of a bound's range: `ContrastPivot` (upper bound 0.8) and `BlacksPower`
(lower bound 1), both where Part B left them. `HighlightsStart` landed at
0.864, inside its new bound: on this base the fit goes above the old bound of
0.8. The objective was still falling at pass 3, and `ContrastStrength` (which
first moved in that pass) and `WhitesPower` were still moving, so more passes
might change them. The `Local.*` values stay as fitted in M9.

### Acceptance

The plan was to compare the whole set at full size with the pass 3 values
(`m11c-t1`) with `m11c-h1`, the run that accepted the HDR curve. That check was
confounded: `m11c-h1` set the HDR curve to its unrounded values with `--tune`,
while the build's defaults are the rounded ones, so 55 files without tone
sliders moved by up to 0.0026. So two more runs were made (ruling T5-1):
`m11c-h2`, the defaults of the build with no `--tune`, and `m11c-t2`, the pass 3
values again, compared with `m11c-h2`. `m11c-t2` decides:

```
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m11c-t2 --tune Tone.BlacksPower=1.02 --tune Tone.BlacksStrength=0.164079 --tune Tone.ContrastPivot=0.798137 --tune Tone.ContrastStrength=0.206651 --tune Tone.HighlightsStart=0.864339 --tune Tone.HighlightsStrength=0.0663712 --tune Tone.ShadowsEnd=0.896291 --tune Tone.ShadowsStrength=0.128677 --tune Tone.WhitesPower=1.33318 --tune Tone.WhitesStrength=0.154029 --tone-report --compare <scratch>\m11c-h2
```

The rule is the one of the section above, with the target group `tone sliders`:

| Run against base | Files | MeanBefore | MeanAfter | MeanChange | MedianChange | Worse | Better | WorstName | WorstChange | BestName | BestChange | OutsideChanged | Pass |
|---|---:|---:|---:|---:|---:|---:|---:|---|---:|---|---:|---:|---|
| `m11c-t2` against `m11c-h2` | 168 | 6.411 | 5.4807 | -0.9302 | -0.6948 | 31 | 91 | `IMG_8257-HDR` | 1.8762 | `IMG_0965-HDR` | -4.4515 | 0 | pass |
| `m11c-t1` against `m11c-h1` | 168 | 6.4117 | 5.4807 | -0.931 | -0.6956 | 31 | 91 | `IMG_8257-HDR` | 1.8736 | `IMG_0965-HDR` | -4.4515 | 55 | fail |

`t1` fails only on the outside-group condition, and its MeanDeltaE is equal to
`t2`'s on all 243 files. **Accepted.** 117 of the 168 tone files get closer and
51 further, and the 75 files without tone sliders do not change. All files go
5.5379 -> 4.8948.

The rounded defaults were run over the set afterwards from a frozen build of
9c8069b (`m11c-f1`, `--compare m11c-t2`). All 243 files give 4.8951 against
4.8948 unrounded, and no file moves by more than 0.0251 (`IMG_8257-HDR`; best
-0.0229, `IMG_0932-HDR`). By group: tone sliders 5.4811, no tone sliders 3.5823
(unchanged), HDREditMode 3.5421, no HDREditMode 6.7033. Over Part C, all files
go from 6.0058 (`m11c-b0`) to 4.8951.

Each cell is `m11c-h2` -> `m11c-t2`:

| Files | Count | MeanDeltaE | LumaShift | ContrastRatio | Closer | Further | Worse by > 0.5 | Better by > 0.5 |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| HDR edits, tone sliders | 82 | 5.3769 -> 4.1574 | -3.0273 -> -0.1419 | 0.8946 -> 1.0413 | 68 | 14 | 6 | 52 |
| other tone files | 86 | 7.3969 -> 6.7425 | -3.8828 -> -1.6052 | 0.9545 -> 1.0589 | 49 | 37 | 25 | 39 |
| the 18 (`Exposure2012` < -2.5) | 18 | 7.4579 -> 5.9365 | -5.0686 -> -0.6568 | 0.771 -> 0.9007 | 17 | 1 | 1 | 14 |
| the 12 other negative merges | 12 | 6.3194 -> 3.71 | -7.5249 -> -2.764 | 0.8314 -> 0.8695 | 12 | 0 | 0 | 11 |

(The last two rows are part of the rows above.) The 82 HDR edits with tone
sliders, which the HDR curve alone had left further (4.9331 -> 5.3769), are now
closer than before the curve.

### Tone

From `m11c-h2\tone.md` -> `m11c-t2\tone.md` (L*):

| Files | Count | MeanDeltaE | LumaShift | ContrastRatio | Q10 | Q50 | Q90 |
|---|---:|---:|---:|---:|---:|---:|---:|
| tone sliders | 168 | 6.4109 -> 5.4808 | -3.4652 -> -0.891 | 0.9253 -> 1.0503 | -1.7089 -> -2.6988 | -3.8976 -> -0.825 | -4.4536 -> +0.8458 |
| no tone sliders | 75 | 3.5823 -> 3.5823 | +1.2078 -> +1.2078 | 1.0224 -> 1.0224 | +1.4947 -> +1.4947 | +0.012 -> +0.012 | +2.8587 -> +2.8587 |
| HDREditMode | 139 | 4.2606 -> 3.5412 | -1.7962 -> -0.094 | 0.9339 -> 1.0204 | +0.2971 -> -0.6115 | -2.7043 -> -0.4597 | -2.4482 -> +0.7036 |
| no HDREditMode | 104 | 7.245 -> 6.7039 | -2.326 -> -0.4427 | 0.9838 -> 1.0702 | -2.0798 -> -2.4644 | -2.6731 -> -0.7096 | -1.8606 -> +2.4875 |
| all | 243 | 5.5379 -> 4.8948 | -2.0229 -> -0.2432 | 0.9553 -> 1.0417 | -0.7202 -> -1.4045 | -2.6909 -> -0.5667 | -2.1967 -> +1.4671 |

(`tone.md`'s MeanDeltaE differs from `compare.md`'s by 0.0001 in places.)

### Contrast and Whites

**They no longer fit to about 0.** `Tone.ContrastStrength` fitted to 0.207 and
`Tone.WhitesStrength` to 0.154, against 0.00621 and 0.00311 in Part B. The fit
changed this much once the HDR curve was in; the other tone values moved a lot
too (`HighlightsStrength` 0.162 -> 0.0664, `ShadowsEnd` 0.637 -> 0.896). This
fit does not separate the causes.

### Left for Part D

- The base render's tone: the profile tone curve, baseline exposure and Look.
  The 18 files without tone sliders that are not HDR edits are still 5.1 L*
  brighter than Camera Raw's.
- A partial negative-exposure mode: the merges are still darker than their
  references (`LumaShift` -0.66 on the 18, -2.76 on the other 12).

## M11 Part D: unprocessed files

Measured 2026-12-26. A file Camera Raw never processed rendered in Mige with no
settings, but in Camera Raw with its defaults. On the 16 such files of the set
that have a reference, MeanDeltaE goes 6.5383 -> 3.1496, and all files (243) go
4.8951 -> 4.6719.

### What changed

A file whose settings have no `crs:ProcessVersion` now gets Camera Raw's
defaults underneath its own values (a crop, for example), with a note: process
15.4, As Shot, the Adobe Color look (its tone curve read from the installed look
preset), `Sharpness` 40, `ColorNoiseReduction` 25 and, on a floating-point DNG,
HDR editing (`HDREditMode` 1, `HDRMaxValue` +4). `--set` beats both.
Later the same day the user restricted these defaults to floating-point DNGs;
integer DNGs get none.

18 reference DNGs have no `crs:ProcessVersion`, 16 of them with a reference.
Their embedded XMP holds only a crop. Before the change, scratch sidecars, made
from a processed file of the same shoot (`IMG_8122-HDR`) with each file's own
crop, showed which settings Camera Raw had used on the 16:

| Sidecar | MeanDeltaE | LumaShift | ContrastRatio | DetailRatio | Q90 |
|---|---:|---:|---:|---:|---:|
| none (before) | 6.538 | +5.956 | 1.134 | 0.214 | +12.17 |
| Camera Raw defaults, `HDREditMode` 0 | 5.953 | +5.704 | 1.209 | 1.035 | +13.86 |
| the same with `--recover-highlights` | 5.936 | +5.690 | 1.209 | 1.035 | +13.80 |
| Camera Raw defaults, `HDREditMode` 1, `HDRMaxValue` +4 | 3.150 | -0.125 | 0.974 | 0.775 | 0.00 |

So Camera Raw opened these float HDR merges with its defaults and HDR editing
on.

### Runs

Both from Release builds of DevelopFit (the reports say "Commit: unknown"):
`m11d-d0` from the base, commit 35848ec, and `m11d-d1` from the change as
committed in 1ae35f3 (4cec51e, with the fixes 106ace8 and 1ae35f3):

```
DevelopFit H:\git\dngSharp\tests\testdata --tone-report --out <scratch>\m11d-d0
DevelopFit H:\git\dngSharp\tests\testdata --tone-report --out <scratch>\m11d-d1
```

`m11d-d0` reproduces the 4.8951 of the end of Part C. Do not compare these runs
with `m11c-t2`: it used the unrounded fitted values, so it differs from
`m11d-d0` by up to 0.0251 on processed files.

The 16 files are the group `none` in `m11d-d0` and the new group `Defaults` in
`m11d-d1`. The 231 compared files with a `ProcessVersion` do not change (largest
`MeanDeltaE` difference 0.0).

### Tone

The 16 files, means from the two `results.csv` (L*):

| Run | MeanDeltaE | LumaShift | ContrastRatio | DetailRatio | Q10 | Q50 | Q90 |
|---|---:|---:|---:|---:|---:|---:|---:|
| `m11d-d0` | 6.5383 | +5.956 | 1.134 | 0.214 | +4.41 | +2.88 | +12.17 |
| `m11d-d1` | 3.1496 | -0.125 | 0.974 | 0.775 | +1.41 | -1.29 | 0.00 |

All 16 are closer. The largest and smallest gains:

| File | MeanDeltaE | Change |
|---|---:|---:|
| `IMG_8566-HDR` | 9.3134 -> 4.2908 | -5.0226 |
| `IMG_9212-HDR` | 6.7612 -> 2.0489 | -4.7123 |
| `IMG_9248-HDR` | 6.4914 -> 2.3372 | -4.1542 |
| `IMG_9344-HDR` | 5.8822 -> 3.4345 | -2.4477 |
| `IMG_8140-HDR` | 5.4154 -> 3.0045 | -2.4109 |
| `IMG_9359-HDR` | 7.8528 -> 5.9357 | -1.9171 |

### Whole set

| Files | Count | MeanDeltaE | LumaShift | ContrastRatio | DetailRatio |
|---|---:|---:|---:|---:|---:|
| all | 243 | 4.8951 -> 4.6719 | -0.234 -> -0.635 | 1.042 -> 1.031 | 0.978 -> 1.015 |

The whole set's `LumaShift` moves away from 0 because the 16 files' brightness
no longer offsets the darker rest.

### Limits

- Every unprocessed file in the set is a float HDR merge, so defaults for
  integer DNGs could not be checked against Camera Raw. They were removed for
  that reason: only floating-point DNGs get the defaults.
- A user's own changed Camera Raw defaults are not read.
- Without Camera Raw installed (or `--look-dir`), the Adobe Color look's table
  and tone curve are not found, and a note says so.

## M11 Part D: negative exposure

Measured 2026-12-26. A develop render with a negative exposure was either all
linear (with highlight recovery) or all native. It is now split: the share
`Tone.NegativeExposureLinearShare` is a uniform Stage 3 gain and the rest a
native render exposure. Verdict: **accepted**, default 0.65 (commit 8dcf70b).

### Sweep

For the one parameter a sweep replaced the golden-section fit (ruling D-1).
`m11d-sw4`, a frozen Release build of commit 14868e4, `--proxy 4`, on the
`Exposure2012` group (158 files):

| Share | Mean `MeanDeltaE` |
|---:|---:|
| 0.30 | 6.0983 |
| 0.35 | 5.8623 |
| 0.40 | 5.6561 |
| 0.45 | 5.4956 |
| 0.50 | 5.3859 |
| 0.55 | 5.3257 |
| 0.60 | 5.3031 |
| 0.65 | 5.3010 |
| 0.70 | 5.3126 |
| 0.75 | 5.3287 |
| 0.80 | 5.3459 |
| 0.85 | 5.3639 |
| 0.90 | 5.3818 |
| 0.95 | 5.3944 |
| 1.00 | 5.3949 |

### Full-size check

The whole set at full size: `m11d-d1` (share 1) against `m11d-d2`
(`--tune Tone.NegativeExposureLinearShare=0.65 --tone-report`). All files (243)
go 4.6719 -> 4.6123. 52 files change, all with a negative exposure: mean change
-0.2785, 36 better and 16 worse; worst +0.13 (`IMG_0926-HDR`,
`IMG_0983-HDR`), best -0.96 (`IMG_0947-HDR`). The 30 `IMG_09xx` merges improve
by 0.486 on average and their `LumaShift` goes -1.49 -> -1.07. No file with an
exposure of 0 or more changes.

## M11 Part D: tone refit

Measured 2026-12-26, on the split negative exposure of the section above. The
ten `Tone.*` coefficients were refitted on the whole Contrast2012 group instead
of Part C's `--limit 16` selection (commit a72d8e6). Verdict: **accepted**.

### Fit

From a frozen Release build of commit 8dcf70b (the run's report says "Commit:
unknown"):

```
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\m11d-tfit --group-contains Contrast2012 --sdr-only --exclude-setting LensProfileEnable --proxy 4 --memory-budget 16 --fit Tone.ContrastStrength,Tone.ContrastPivot,Tone.HighlightsStrength,Tone.HighlightsStart,Tone.ShadowsStrength,Tone.ShadowsEnd,Tone.WhitesStrength,Tone.WhitesPower,Tone.BlacksStrength,Tone.BlacksPower --iterations 3
```

This is Part C's command without `--limit 16`. Of 125 cases, 9 were excluded (3
for local adjustments and 6 as duplicates) and 1 skipped for its size, so 115
were fitted. The fit objective (mean `MeanDeltaE`) went 4.436 -> 4.4079. The
run took about 8.6 h.

`fit.md`'s passes (values to 6 figures, as written; the names are without
`Tone.`):

| Coefficient | Bounds | Start | Pass 1 | Pass 2 | Pass 3 | New default |
|---|---|---:|---:|---:|---:|---:|
| `ContrastStrength` | 0 to 2 | 0.207 | 0.34058 | 0.472136 | 0.642426 | 0.642 |
| `ContrastPivot` | 0.2 to 0.8 | 0.798 | 0.798137 | 0.798137 | 0.798137 | 0.798 |
| `HighlightsStrength` | 0 to 0.5 | 0.0664 | 0.0516628 | 0.0582406 | 0.0597934 | 0.0598 |
| `HighlightsStart` | 0 to 0.95 | 0.864 | 0.864 | 0.864339 | 0.861388 | 0.861 |
| `ShadowsStrength` | 0 to 0.5 | 0.129 | 0.123059 | 0.118034 | 0.113009 | 0.113 |
| `ShadowsEnd` | 0.2 to 1 | 0.896 | 0.889786 | 0.879262 | 0.874293 | 0.874 |
| `WhitesStrength` | 0 to 1 | 0.154 | 0.167184 | 0.172209 | 0.177234 | 0.177 |
| `WhitesPower` | 1 to 8 | 1.33 | 1.21935 | 1.12726 | 1.02174 | 1.02 |
| `BlacksStrength` | 0 to 1 | 0.164 | 0.155948 | 0.147817 | 0.137767 | 0.138 |
| `BlacksPower` | 1 to 8 | 1.02 | 1.02 | 1.02 | 1.02 | 1.02 |
| objective | | 4.436 | 4.4244 | 4.4139 | 4.4079 | |

The new defaults are the pass 3 values rounded to 3 significant figures. Within
1% of a bound's range: `ContrastPivot` (upper bound 0.8), `WhitesPower` and
`BlacksPower` (lower bound 1).

**Not converged.** `ContrastStrength` rose in every pass (0.207, 0.341, 0.472,
0.642) and the objective still fell by 0.006 in pass 3. No fourth pass was run
(ruling D-5).

### Acceptance

`m11d-t1`: the whole set at full size with the pass 3 values as `--tune`,
`--tone-report --compare <scratch>\m11d-d2`. The rule is the one of Part C, with
the target group `tone sliders`: its mean `MeanDeltaE` falls by at least 0.02,
the median per-file change is at most 0, no more files are worse by over 0.5 ΔE
than are better by over 0.5 ΔE, and no file outside the group changes.

| Group | Files | MeanBefore | MeanAfter | MeanChange | MedianChange | Worse | Better | Unchanged | WorstName | WorstChange | BestName | BestChange | OutsideChanged | Pass |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---|---:|---:|---|
| all | 242 | 4.6164 | 4.5784 | -0.038 | 0 | 2 | 3 | 74 | `IMG_8959-HDR` | 0.7185 | `IMG_8257-HDR` | -1.0001 | 0 | pass |
| tone sliders | 168 | 5.3949 | 5.3402 | -0.0547 | -0.0484 | 2 | 3 | 0 | `IMG_8959-HDR` | 0.7185 | `IMG_8257-HDR` | -1.0001 | 0 | pass |
| no tone sliders | 74 | 2.8491 | 2.8491 | 0 | 0 | 0 | 0 | 74 | `IMG_1424-Enhanced-NR` | 0 | `IMG_1424-Enhanced-NR` | 0 | 168 | fail |
| HDREditMode | 154 | 3.5008 | 3.4875 | -0.0132 | 0 | 2 | 2 | 72 | `IMG_8959-HDR` | 0.7185 | `IMG_8257-HDR` | -1.0001 | 86 | fail |
| no HDREditMode | 88 | 6.5688 | 6.4875 | -0.0813 | -0.0523 | 0 | 1 | 2 | `IMG_1986-2-HDR` | 0.1941 | `IMG_0965-HDR` | -0.5009 | 82 | fail |

`tone sliders` passes: the mean falls by 0.0547, the median change is -0.0484,
2 files are worse and 3 better by over 0.5 ΔE, and no file outside the group
changes. **Accepted.** The outside condition applies to the target group only.
All 242 files go 4.6164 -> 4.5784.

The rounded defaults were run over the set afterwards from a frozen build of
a72d8e6 (`m11d-f1`, no `--tune`, `--tone-report --compare <scratch>\m11d-t1`).
All 242 files give 4.5784, the same as unrounded, and no file moves by more
than 0.0063 (`IMG_0950-HDR`; best -0.0045, `IMG_8959-HDR`). Over Part D, all
files go 4.8951 (the end of Part C, 243 files) -> 4.6719 (unprocessed
defaults) -> 4.6123 (share 0.65) -> 4.5784 (tone refit, 242 files).

### Tone

From `m11d-d2\tone.md` (243 files, with `IMG_8734-HDR`) -> `m11d-f1\tone.md`
(242 files, without it) (L*):

| Files | Count | MeanDeltaE | LumaShift | ContrastRatio | Q10 | Q50 | Q90 |
|---|---:|---:|---:|---:|---:|---:|---:|
| tone sliders | 168 | 5.3949 -> 5.3401 | -0.8009 -> -0.7488 | 1.0563 -> 1.0549 | -2.7012 -> -2.4536 | -0.7405 -> -0.8637 | +1.1411 -> +1.3286 |
| no tone sliders | 75 -> 74 | 2.8593 -> 2.8491 | -0.0896 -> -0.0878 | 0.9884 -> 0.9889 | +0.8533 -> +0.8689 | -0.8787 -> -0.9122 | +0.2627 -> +0.3081 |
| HDREditMode | 155 -> 154 | 3.5016 -> 3.4873 | -0.0887 -> -0.0657 | 1.0155 -> 1.013 | -0.389 -> -0.1981 | -0.5335 -> -0.6422 | +0.6335 -> +0.7065 |
| no HDREditMode | 88 | 6.5688 -> 6.4876 | -1.4492 -> -1.3883 | 1.0703 -> 1.0727 | -3.7443 -> -3.6068 | -1.2227 -> -1.292 | +1.2864 -> +1.5591 |
| all | 243 -> 242 | 4.6123 -> 4.5784 | -0.5814 -> -0.5466 | 1.0353 -> 1.0347 | -1.6041 -> -1.4376 | -0.7831 -> -0.8785 | +0.87 -> +1.0165 |

(`tone.md`'s MeanDeltaE differs from `compare.md`'s by 0.0002 at most here.)

### Files that stopped decoding for a while

`IMG_8734-HDR` and `IMG_8776-HDR` failed with `Dng decoder: Unexpected
JxlDecoderStatus Error (1) during ProcessInput`, in `m11d-t1` and `m11d-f1`,
with every frozen build and with the `mige` CLI. `IMG_8734-HDR` decoded in
`m11d-d1` and `m11d-d2` earlier the same day (`MeanDeltaE` 3.6197);
`IMG_8776-HDR` has no reference JPEG. The DNG SDK's JXL samples (`01` to `03`,
`*_jxl_*`) decoded and the file dates were unchanged (2026-12-18). So the last
runs of Part D compare 242 files, not 243 (ruling D-4).

The files were never damaged: the error came from corrupted file data in the
PC's memory.

- The same error later hit `IMG_9630-HDR`, which had decoded the same evening.
  The SHA-256 of a normal (cached) read of it differed from that of an
  unbuffered read from disk. After the unbuffered reads the cached copy matched,
  and the file decoded 8 of 8 times.
- Windows crashed and restarted at 17:13 on 2026-12-26 (bugcheck 0x4E,
  `PFN_LIST_CORRUPT`). Since then `IMG_8734-HDR` and `IMG_8776-HDR` decode 8 of 8
  times, with identical output each time.
- All 266 reference DNGs now match between cached and unbuffered reads.

The cached copies of the two files were not tested while they failed, so for
them the cause is inferred. Which hardware part is at fault is not known.

With the current code `IMG_8734-HDR` scores 3.6197, as in `m11d-d2`;
`IMG_8776-HDR` has no reference JPEG and adds no score (`m14-restored`). Adding
that one file to the 242-file result gives 4.5744 over 243 files, which is not
from a fresh full run.

If a JXL error of this kind appears again, first compare a cached with an
unbuffered read: `sha256sum < file` against
`dd if=file iflag=direct bs=1M | sha256sum`.

### Left for later

- `IMG_0908` at share 0.75 is 0.3 L* darker than at share 1.
- The split's black offset is approximate in the toe and can lift true black by
  about 1 code when share × |exposure| > 1.
- Every develop render with a negative exposure pays one extra Stage 3 copy.
- `ContrastStrength` has not converged: a later refit with more passes.

## M23: ContrastStrength (kept)

Measured 2026-12-29, from a frozen Release build of commit 394f27d. The full-size
baseline (`--tone-report`) gives the documented 4.5744 over 243 files, 5.3401 for
the 168 files with tone sliders.

The sweep, with Part D's selection (115 files, `--proxy 4`, the other
coefficients at their defaults):

```
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\sweep-contrast --group-contains Contrast2012 --sdr-only --exclude-setting LensProfileEnable --proxy 4 --memory-budget 16 --sweep Tone.ContrastStrength=0.4:2:0.2
```

| ContrastStrength | Mean `MeanDeltaE` |
|---:|---:|
| 0.4 | 4.3941 |
| 0.6 | 4.3887 |
| 0.642 (the default) | 4.3879 |
| 0.8 | 4.3877 |
| 1.0 | 4.3906 |
| 1.2 | 4.3978 |
| 1.4 | 4.4090 |
| 1.6 | 4.4249 |
| 1.8 | 4.4448 |
| 2.0 | 4.4696 |

The optimum is inside the range, between 0.6 and 1.0, and the default is within
0.001 of it. The rise over Part D's passes was a drift along a flat valley: the
objective hardly depends on this value alone. No value can bring the 0.02 that the
acceptance rule asks for, so **0.642 stays**, and no separate fit was run. The
coefficient takes part in the refit of the local step, where the others move
(next section: it goes to 0.36068 there).

## M23: local tone refit and a smaller halo

Measured 2026-12-29. The local Highlights/Shadows step gets a base that follows
strong edges (`Local.ToneEdgeWeight`, issue #5), and seven coefficients are
fitted again on 116 files instead of M9's 39 (issues #1 and #2). Both are on by
default. All 243 files go 4.5744 -> 4.5497.

### The edge weight

The base is a guided filter. With the weight, its epsilon is divided in each
window by (the window's variance / the image's mean variance) ^ weight, so a
strong edge is smoothed less. At 0 the step has the bits it had before.

The weight changes the distance to Camera Raw very little. A sweep on the fit
set below (`--sweep Local.ToneEdgeWeight=0:1:0.25`, proxies):

| ToneEdgeWeight | Mean `MeanDeltaE` |
|---:|---:|
| 0 | 4.3833 |
| 0.25 | 4.3838 |
| 0.5 | 4.3847 |
| 0.75 | 4.3858 |
| 1 | 4.3871 |

A proxy of a cropped file takes the mean variance of the uncropped frame, so the
sweep is a little off for the weight. At full size, against the old defaults on
the 168 files with tone sliders:

| ToneEdgeWeight | MeanChange | MedianChange | Worst | Best |
|---:|---:|---:|---|---|
| 0.5 | +0.0004 | -0.001 | `IMG_8947-HDR` +0.0244 | `IMG_0767-Enhanced-NR` -0.0133 |
| 1 | +0.0021 | -0.0012 | `IMG_8947-HDR` +0.0543 | `IMG_0815-Enhanced-NR` -0.034 |

On its own the weight does not pass the acceptance rule, which asks for a fall of
0.02. It is on, at 1, for the look: the user's decision of 2026-12-29.

### Fit

```
DevelopFit H:\git\dngSharp\tests\testdata --out <scratch>\fit --group-contains Shadows2012 --sdr-only --exclude-setting LensProfileEnable --proxy 4 --memory-budget 16 --fit Local.ToneBlend,Local.ToneEpsilon,Tone.HighlightsStrength,Tone.ShadowsStrength,Tone.ContrastStrength,Tone.WhitesStrength,Tone.BlacksStrength --iterations 2
```

The fit ran at weight 0, where proxies are exact, because the objective hardly
depends on the weight. `Local.ToneRadius` was left out: in M10 it ran to its
bound, widened the halo and gained less than the rule asks for. The PC crashed
once during the fit; it was resumed with `--resume`.

| Pass | ToneBlend | ToneEpsilon | HighlightsStrength | ShadowsStrength | ContrastStrength | WhitesStrength | BlacksStrength | Objective |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Start | 0.652 | 0.114 | 0.0598 | 0.113 | 0.642 | 0.177 | 0.138 | 4.3833 |
| 1 | 0.686918 | 0.13053 | 0.0613462 | 0.104878 | 0.488397 | 0.172209 | 0.127717 | 4.3722 |
| 2 | 0.73954 | 0.107866 | 0.0582406 | 0.0983006 | 0.36068 | 0.17029 | 0.124612 | 4.3669 |

The values of pass 2 are the new defaults.

### Acceptance

The whole set at full size with those values and the weight at 1, against the
old defaults (weight 0):

| Files | Count | MeanBefore | MeanAfter | MeanChange | MedianChange | Better | Worse | Worst | Best |
|---|---:|---:|---:|---:|---:|---:|---:|---|---|
| all | 243 | 4.5744 | 4.5497 | -0.0248 | 0 | 107 | 61 | `IMG_8500-HDR` +0.1821 | `IMG_8992-HDR` -0.3147 |
| tone sliders | 168 | 5.3401 | 5.3043 | -0.0358 | -0.048 | 107 | 61 | `IMG_8500-HDR` +0.1821 | `IMG_8992-HDR` -0.3147 |
| no tone sliders | 75 | 2.8593 | 2.8593 | 0 | 0 | 0 | 0 | – | – |

"Better" and "Worse" count every change here. No file moves by more than 0.5, and
none outside the group changes: the rule passes. **Accepted.** The gain is
uneven, and the lens-profile files carry much of it:

| Tone files | Files | MeanChange |
|---|---:|---:|
| the distinct files that were fitted | 116 | -0.0148 (median -0.0105, 61 better, 55 worse) |
| the same with their duplicates | 123 | -0.0219 |
| the others, all with `LensProfileEnable` | 45 | -0.0738 (39 better, 6 worse) |

The 45 are not a fair check of the fit: Mige applies no lens correction, so their
distance has another cause as well, which is why the fit left them out. On the
116 files alone the gain is below the rule's 0.02.

The same run compared with the old values at weight 1 (`compare.md`, whose
"Worse" and "Better" count changes above 0.5):

| Group | Files | MeanBefore | MeanAfter | MeanChange | MedianChange | Worse | Better | Unchanged | WorstName | WorstChange | BestName | BestChange | OutsideChanged | Pass |
|---|---:|---:|---:|---:|---:|---:|---:|---:|---|---:|---|---:|---:|---|
| all | 243 | 4.5758 | 4.5497 | -0.0262 | 0 | 0 | 0 | 75 | `IMG_8324-HDR` | 0.1575 | `IMG_8992-HDR` | -0.2974 | 0 | pass |
| tone sliders | 168 | 5.3421 | 5.3043 | -0.0379 | -0.049 | 0 | 0 | 0 | `IMG_8324-HDR` | 0.1575 | `IMG_8992-HDR` | -0.2974 | 0 | pass |
| no tone sliders | 75 | 2.8593 | 2.8593 | 0 | 0 | 0 | 0 | 75 | `IMG_1424-Enhanced-NR` | 0 | `IMG_1424-Enhanced-NR` | 0 | 168 | fail |
| HDREditMode | 155 | 3.489 | 3.4727 | -0.0163 | 0 | 0 | 0 | 73 | `IMG_8324-HDR` | 0.1575 | `IMG_8992-HDR` | -0.2974 | 86 | fail |
| no HDREditMode | 88 | 6.4902 | 6.4466 | -0.0436 | -0.0564 | 0 | 0 | 2 | `IMG_0965-HDR` | 0.098 | `IMG_1834-HDR` | -0.2011 | 82 | fail |

The outside condition applies to the target group, `tone sliders`, only.

### Tone

From the old defaults to the new ones (L*):

| Files | Count | MeanDeltaE | LumaShift | ContrastRatio | Q10 | Q50 | Q90 |
|---|---:|---:|---:|---:|---:|---:|---:|
| tone sliders | 168 | 5.3401 -> 5.3043 | -0.7488 -> -0.9131 | 1.0549 -> 1.0495 | -2.4536 -> -2.3815 | -0.8637 -> -1.1101 | +1.3286 -> +1.1054 |
| all | 243 | 4.5744 -> 4.5497 | -0.5453 -> -0.6589 | 1.0343 -> 1.0306 | -1.4329 -> -1.3831 | -0.8683 -> -1.0387 | +0.9996 -> +0.8453 |

Contrast, the darkest tenth (Q10) and the highlights (Q70 to Q90) come closer to
Camera Raw. Q20 to Q60, and with them the mean, get 0.1 to 0.25 L* darker, away
from it.

### Halo

On the synthetic edge described under M10, Shadows +100, `Local.ToneRadius` 299:

| Coefficients | ToneEdgeWeight | ToneBlend | Peak excess lift | Excess of 1 code or more within |
|---|---:|---:|---:|---:|
| before M23 | 0 | 1 | 15.2 codes | 29 px |
| M23 | 0 | 1 | 13.0 codes | 29 px |
| M23 | 1 | 1 | 3.7 codes | 15 px |
| before M23 | 0 | 0.652 (the old default) | 10.0 codes | 29 px |
| M23 (the defaults) | 1 | 0.73954 | 2.8 codes | 14 px |

The limit for the new base was 7 codes, half of M10's 14, and 32 px; a test in
`LocalToneStepTests` holds the defaults to it. The detail in the dark region
grows by 6 % at most (the limit is 10 %).

### Limits

- The variance is relative to the image's own mean. The synthetic image is
  nearly all flat, which suits the weight; an image with many strong edges gains
  less. With bright bars added to it, the peak fell only from 15.2 to 12.5 codes
  (a prototype, at the coefficients before M23).
- Beside a dark object, the halo of negative Highlights gets narrower, but its
  peak right at the edge falls less.
- `Tone.ContrastStrength` was still falling in the last pass. It moves along a
  flat valley together with the other coefficients, so its value alone means
  little.
- A proxy sweep or fit of the weight itself is biased on cropped files (above):
  judge the weight at full size.
