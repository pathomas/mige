# Camera Raw develop baseline (M2, M3)

Measured 2026-12-22, code at commit `6c77ea7`, on the GPU (RTX 3060).
These are the numbers M4 must beat; the ΔE2000 figures for the same set are
in the M3 section at the end.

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
