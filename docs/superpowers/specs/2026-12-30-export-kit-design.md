# Export kit for the Camera Raw slider shapes (issue 8)

## Intent

Issue 8 (pin the shapes of Vibrance, sharpening edge masking, grain, Texture,
Dehaze and the crop angle) waits on single-slider Camera Raw exports that only
the user can make. Today that means setting about twenty sliders by hand on
several files. The kit reduces the user's part to: run one command, open one
folder in Camera Raw, select all, save as JPEG.

## Goals

- `DevelopFit export-kit <base.dng>... --out <folder>` writes, per base DNG and
  per case, a copy `<base>-<case>.dng` that holds exactly that case's settings,
  a sidecar `<base>-<case>.xmp` with the same packet, and one `README.txt`
  with the Camera Raw steps.
- The folder is a reference folder as DevelopFit reads it once the JPEGs are
  there (`<name>.dng` + `<name>.jpg`), so `MIGE_DEVELOP_EXPORTS` can name it.
- A test that checks the exports against Mige and skips while
  `MIGE_DEVELOP_EXPORTS` is unset.

## Non-goals

- Fitting any coefficient. That is DevelopFit's existing `--fit`, run after the
  exports exist.
- The other roadmap export items (issues 6 and 7). The case table is data, so
  they can be added later.
- Driving Camera Raw.

## Anti-goals

- Writing into a base DNG or its folder (the reference set is read only): the
  kit refuses an `--out` that is the folder of a base file, and never
  overwrites an existing file.
- A base DNG or a kit file in the repo.

## Approaches

1. **Sidecars only.** Simplest, but whether Camera Raw reads a sidecar for a
   DNG depends on a preference of the user's ("Ignore sidecar .xmp files").
2. **Embedded XMP only.** Always read by Camera Raw, but Mige prefers a
   sidecar, and Camera Raw may rewrite the embedded packet.
3. **Both, with the same packet (chosen).** Camera Raw gets the settings
   whatever its preference, and Mige reads the same ones. Costs a small TIFF
   writer for the XMP tag.

## Design

All code is in `tools/DevelopFit` (not part of what ships), tests in
`tests/Mige.Tests/DevelopFit`.

- **`ExportKitCases`**: the table of cases, each a short name (used in the file
  name) and its `crs:` settings. For issue 8:
  - `base` (no slider),
  - `vibrance+50`, `vibrance+100`,
  - `sharpen-mask0`, `sharpen-mask50`, `sharpen-mask100` (Sharpness 100,
    `SharpenEdgeMasking` 0/50/100; the default Sharpness 40 is too weak to see
    the mask),
  - `grain25`, `grain50`, `grain100` (`GrainAmount`; size 25, frequency 50,
    Camera Raw's defaults, written out),
  - `texture-50`, `texture+50`, `texture+100`,
  - `dehaze-50`, `dehaze+25`, `dehaze+50`, `dehaze+100`,
  - `angle+5`, `angle-10` (`HasCrop` True, the crop rectangle Camera Raw
    itself would keep for that angle is not known to us, so a centred
    rectangle of half the width and height, which lies inside the turned
    frame for both angles; `CropAngle` 5 / -10).
- **The packet**: a fresh `x:xmpmeta` packet in attribute form with
  `crs:ProcessVersion`, `crs:HasSettings="True"`, `crs:WhiteBalance="As Shot"`,
  every `CameraRawDefaults.KnownSliders` name at its default
  (`CameraRawDefaults.Defaults`; Temperature and Tint left out, they belong to
  a Custom white balance), and the case's settings on top. Nothing of the base
  file's own edits is kept: no look, no HDR edit mode, no curves. Numbers are
  written with the invariant culture.
- **`DngXmpWriter.Replace(bytes, packet)`**: returns a copy of a classic TIFF
  (either byte order) whose IFD 0 tag 700 points at the new packet, appended at
  the end. When IFD 0 has no tag 700, a new IFD 0 with the tag in tag order is
  appended and the header points at it. BigTIFF, or a file that is not a TIFF,
  is an error naming the file; the kit reports it and goes on with the next
  base, exit code 1 at the end.
- **`ExportKit.Run`**: argument handling in the style of `RunnerOptions`
  (`UsageException`, usage text), reached from `Runner.Run` when the first
  argument is `export-kit`.
- **`README.txt`**: full-size sRGB JPEG, same folder, same name; do not change
  any setting; then set `MIGE_DEVELOP_EXPORTS` to the folder.
- **`SliderShapeExportTests`** (skips without `MIGE_DEVELOP_EXPORTS`, also
  with `MIGE_GOLDEN_REQUIRED=1`: the exports are no part of the dngSharp
  checkout): for every non-`base` case in the folder that has its JPEG, the
  change the slider makes in Mige (render with the case's settings against
  render without) must be closer to the change it makes in Camera Raw (case
  export against `base` export) than no change is. No fitted threshold: it
  pins the direction and that the slider's effect is of the right order.
  Vibrance and Dehaze compare the change in codes; grain, Texture and
  sharpening the factor by which fine detail grows. Changed on 2026-12-30
  after the first real pair: comparing each render with the export fails for
  a right slider, because the base renders differ by more than a slider adds.
  The angle cases still compare the pictures (turned against straight crop),
  and their sizes: the output width and height must equal the JPEG's within
  2 pixels.

## Tests without exports

- `DngXmpWriter`: on a `SyntheticDng` with and without tag 700, in both byte
  orders, the result still prepares (`DngRenderer.Prepare`) with the same
  Stage 3 and `PreparedNegative.Xmp` is the new packet; BigTIFF is refused.
- `ExportKit`: for every case, `XmpSidecar.ReadSettings` on the written copy
  (sidecar removed, then present) gives the case's values, every other known
  slider inactive (`CameraRawDefaults.IsActive`), and
  `DevelopRenderer.Plan` reports nothing as not applied or unrecognised.
  Existing output files are not overwritten; `--out` beside a base is refused.
- The shape test's comparison is tested with a fake export: a JPEG rendered by
  Mige itself with the case's settings passes, one rendered without them fails.

## Left to the builder

File layout inside `tools/DevelopFit`, the exact usage text, and the
`docs/develop-fit.md` section.
