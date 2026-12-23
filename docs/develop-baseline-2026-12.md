# Camera Raw develop baseline (M2)

Measured 2026-12-22, code at commit `6c77ea7`, on the GPU (RTX 3060).
These are the numbers M4 must beat.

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
