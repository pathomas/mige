# M22 Colour Space Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Photos with a colour profile come out with the right colours, `--color-space` chooses the space of the output, and a DNG with an HDR profile gives a normal SDR picture.

**Architecture:** `DecodeContext` carries the space that is wanted; each decoder gives its image in that space and says so in `DecodedImage.ColorSpace`. Skia converts between spaces, at 8 and 16 bits (`ColorConversion` in `Mige.Codecs.Common`). Encoders tag what is not sRGB.

**Tech Stack:** .NET 10, SkiaSharp 4.148, dngSharp's `RenderSettings.ColorSpace`, xUnit.

**Spec:** [2026-12-29-colour-space-design.md](../specs/2026-12-29-colour-space-design.md), approved 2026-12-29 with both recommendations: tagged inputs become sRGB by default, and no PQ/HLG output.

## Facts found while planning (2026-12-29)

- dngSharp encodes **every** output space with the sRGB curve (`Stage3Renderer.SrgbGamma`). That is right for sRGB and Display P3. Adobe RGB (gamma 563/256), ProPhoto (ROMM curve, 1.8) and Rec.2020 (its own curve) need theirs, so for these mige renders at 16 bits, runs the develop steps, and then changes the curve once, straight to the final depth.
- So the develop steps see the sRGB curve in every space, as they were fitted; only the primaries differ. No step works in linear light or on named colours outside the look table, which dngSharp applies before the output matrix.
- `cjpegli` and `cjxl` take `-x icc_pathname=<file>` for a PPM, and `cjxl` also `-x color_space=DisplayP3`. `avifenc` takes `--cicp P/T/M` and `--icc <file>`.
- The bundled `heif-dec` does not pass on `nclx` colour, so the file's own boxes are read.
- `dcraw_emu` gives sRGB. Another space is converted from that, so it holds no more colours: said in the README.

## Global Constraints

- Default `--color-space srgb`: an untagged input, an input tagged as sRGB, camera RAW and DNG give today's bytes, today's tool arguments and no tag in the output. `EightBitOutputTests` does not change.
- A profile that cannot be used never fails a conversion: the numbers stay as they are, with a note that names the file and the reason. Never silent.
- Nothing goes through 8 bits when 16 are asked for.
- No profile file of others enters the repo or a release: mige writes its own (matrix and curve, ICC version 4 or 2.1, as Skia and the tools accept). No sample file enters the repo; tests make their own.
- `H:\git\dngSharp` is read only. Temporary files outside tests go under `D:\tmp\m22\`. One heavy command at a time. One commit per task; nothing is pushed.
- `dotnet build Mige.slnx` gives 0 warnings. CI is Linux without tools or a GPU: tests that need them skip there.

## Review Focus

1. A profile that says sRGB in other words (another vendor's sRGB, gamma 2.2 with sRGB primaries): sRGB itself keeps its bytes; the rest is converted.
2. A grey JPEG with a grey profile, a CMYK JPEG, a truncated or huge ICC block, a PNG with both `iCCP` and `cICP`.
3. An image with an EXIF orientation and a profile: turned and converted, once each.
4. Batch mode with inputs of different spaces.
5. `--all-images` on a HEIC whose images have different colour boxes.

### Task 1: The space of an image, its profile and its conversion

**Files:**
- Create: `src/Mige.Core/RgbColorSpace.cs`, `src/Mige.Codecs.Common/IccProfile.cs`, `src/Mige.Codecs.Common/ColorConversion.cs`
- Modify: `src/Mige.Core/DecodedImage.cs`, `src/Mige.Core/DecodeContext.cs`
- Test: `tests/Mige.Tests/Core/`, `tests/Mige.Tests/Codecs/ColorConversionTests.cs`, `IccProfileTests.cs`

**Interfaces:**
- Produces: `public enum RgbColorSpace { Srgb, DisplayP3, AdobeRgb, ProPhotoRgb, Rec2020 }`.
- Produces: `DecodedImage.ColorSpace { get; init; } = RgbColorSpace.Srgb`; part of equality and `ToString`, kept by `with`.
- Produces: `DecodeContext(string? SourcePath = null, int BitDepth = 8, RgbColorSpace? ColorSpace = RgbColorSpace.Srgb)`; null is `source`.
- Produces: `static class IccProfile { static byte[] For(RgbColorSpace space); }`: deterministic bytes, D50 connection space, a description and a public-domain copyright text.
- Produces: `static class ColorConversion { static SKColorSpace Skia(RgbColorSpace space); static DecodedImage Convert(DecodedImage image, SKColorSpace from, RgbColorSpace to); static DecodedImage FromTagged(DecodedImage image, SKColorSpace? tagged, RgbColorSpace? wanted, Action<string> note); }`. `FromTagged` holds the rules: no profile is sRGB; equal spaces keep the same array; `source` keeps one of the five, and converts any other to sRGB with a note.

- [ ] **Step 1: Write the failing tests:** a colour chart (primaries, greys, skin tones, saturated greens) between every pair of spaces against matrices and curves worked out in the test, within 1 code at 8 bits and 16 codes at 16; out-of-gamut colours clip; P3 (60, 160, 70) becomes sRGB (0, 163, 55); equal spaces keep the array; Skia reads each generated profile and calls it equal to the space it is for; sizes 1x1 and wider than a parallel stripe.
- [ ] **Step 2: Run them, see them fail.**
- [ ] **Step 3: Implement.** Rows in parallel, a strip at a time, so that no second full copy with alpha is held.
- [ ] **Step 4: Measure** 24 MP at 8 and 16 bits in Release (expected: well under a second); full suite; commit.

### Task 2: Tagged JPEG, PNG and WebP inputs

**Files:**
- Modify: `src/Mige.Codecs.Common/SkiaImageReader.cs`, `Png16Reader.cs`, `CommonImageDecoder.cs`
- Test: `tests/Mige.Tests/Codecs/TaggedInputTests.cs`

**Interfaces:**
- Consumes: `ColorConversion.FromTagged`.
- Produces: `CommonImageDecoder(Action<string>? diagnostics)` besides the parameterless constructor, registered with the diagnostics in `Program.RegisterBuiltIns`.

- [ ] **Step 1: Write the failing tests:** each format with a P3, Adobe RGB and sRGB profile and without one; 8 and 16 bits; a 16-bit PNG with `iCCP`, `cICP` (P3 and PQ), `sRGB`, and `gAMA`/`cHRM`; precedence `cICP`, `iCCP`, `sRGB`, `gAMA`; unusable profiles (PQ, broken, CMYK) give a note and today's pixels; Review Focus 1 to 3; bytes of untagged and sRGB files as before. `gAMA` alone does nothing, as today.
- [ ] **Step 2: Run them, see them fail.**
- [ ] **Step 3: Implement.** 8-bit pixels are still read without a colour space and converted afterwards, so that the untagged path keeps its bytes.
- [ ] **Step 4: Full suite; commit.**

### Task 3: HEIC colour

**Files:**
- Create: `src/Mige.Codecs.Heif/HeifColour.cs` (the `colr` boxes of an item, through `iprp`, `ipco` and `ipma`)
- Modify: `src/Mige.Codecs.Heif/HeifMainImage.cs` (share the box reading), `HeifImageDecoder.cs`
- Test: `tests/Mige.Tests/Codecs/HeifColourTests.cs`, `tests/Mige.Tests/Support/HeifBoxes.cs`

- [ ] **Step 1: Write the failing tests:** `colr` of type `prof`, `rICC` and `nclx` (P3, Rec.2020, sRGB codes, unspecified, PQ, HLG); a file with several images, main image and all images; a grid image; a file whose boxes cannot be read falls back to the profile in the PNG, else no conversion; a damaged box is never an error of its own; 8 and 16 bits; no second conversion when the PNG has a profile too.
- [ ] **Step 2: Run them, see them fail.**
- [ ] **Step 3: Implement.** For `--all-images`, heif-dec's order is the order of the items that are not hidden; when the counts do not agree, use the PNG's profile and add a note if there is none.
- [ ] **Step 4: End to end** with the real tool on a P3 file made for the test run (outside the repo); full suite; commit.

### Task 4: Tagged outputs

**Files:**
- Modify: the encoders in `Mige.Codecs.Common`, `Mige.Codecs.Jpegli`, `Mige.Codecs.Avif`, `Mige.Codecs.JpegXl`
- Test: `tests/Mige.Tests/Codecs/TaggedOutputTests.cs`

**Rules:** the encoder reads `DecodedImage.ColorSpace`. JPEG, PNG, WebP and TIFF (tag 34675) carry `IccProfile.For(space)`; jpegli and JPEG XL get it through `-x icc_pathname`, JPEG XL with `color_space=DisplayP3` for P3; AVIF gets `--cicp 12/13/6` for P3 and `9/1/6` for Rec.2020, and `--icc` for the other two. An intermediate PNG or PPM stays untagged. sRGB: no tag, today's bytes and arguments.

- [ ] **Step 1: Write the failing tests:** each format and space: a second reader (Skia; for TIFF the test's own reader; for AVIF, JPEG XL and jpegli the real tool where present) finds the right space, and the pixels are not converted twice; sRGB bytes and arguments as before; the TIFF stays readable with an odd profile length; the temporary profile file is deleted, also after an error.
- [ ] **Step 2: Run them, see them fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Full suite; commit.**

### Task 5: DNG in another space, and HDR profiles (#4)

**Files:**
- Modify: `src/Mige.Codecs.Dng/DngImageDecoder.cs`, `DngDevelop.cs`, `Develop/DevelopRenderer.cs`, and where needed `src/Mige.Codecs.Dng.Gpu`
- Test: `tests/Mige.Tests/Dng/DngColorSpaceTests.cs`, `HdrProfileTests.cs`

**Rules:** `RenderSettings.ColorSpace` is the wanted space, on the CPU and the GPU; for Adobe RGB, ProPhoto and Rec.2020 the curve is changed after the post steps (see Facts). A profile with `IsHdrOutput` is rendered with `RenderLinear` in linear light, values above a knee of 0.8 are rolled off smoothly so that the brightest value of the render (at least 1) reaches 1, keeping the ratio of R, G and B, and then encoded with the curve of the space, at both depths, with the note `HDR profile: rendered as SDR, highlights above white rolled off`. HSL, Saturation and Vibrance on such a profile get the note that is missing today.

- [ ] **Step 1: Write the failing tests:** each space on a golden sample: converted back to sRGB with `ColorConversion` it agrees with the sRGB render within 2 codes on pixels inside sRGB; GPU against CPU as in the parity tests; 8 bits from 16 is rounded once; develop steps with a P3 output; a synthetic DNG with an HDR profile: mid grey keeps its sRGB value, no value is clipped below the brightest, neutral stays neutral, the note appears once; `DeviceMemoryLimit` still right for the 16-bit render.
- [ ] **Step 2: Run them, see them fail.**
- [ ] **Step 3: Implement.**
- [ ] **Step 4: Full suite and the Release speed tests; commit.**

### Task 6: The option, RAW and the documentation

**Files:**
- Create: `src/Mige.Cli/ColorSpaceOption.cs`
- Modify: `src/Mige.Cli/Program.cs`, `src/Mige.Core/ImageConverter.cs`, `BatchConverter.cs`, `EncodeOptions.cs`, `src/Mige.Codecs.LibRaw/LibRawImageDecoder.cs`, `README.md`, `.github/copilot-instructions.md`, `TODO.md`
- Test: `tests/Mige.Tests/Cli/ProgramRunTests.cs`, the option's own tests

**Rules:** `--color-space srgb|p3|adobergb|prophoto|rec2020|source`, once, for single files, batch mode and `benchmark`. ProPhoto and Rec.2020 at 8 bits print one note per run that recommends `--bit-depth 16`. A decoder that answers in another space than asked gets a note from `ImageConverter`, as for the bit depth.

- [ ] **Step 1: Write the failing tests** through `Program.RunAsync` with fake codecs: each value reaches the decoder; unknown value and repetition are usage errors; the notes; batch and benchmark; combined with `--all-images` and `--bit-depth`.
- [ ] **Step 2: Run them, see them fail.**
- [ ] **Step 3: Implement; documentation.**
- [ ] **Step 4: End to end** with the real tools: a P3 JPEG, a P3 PNG at 16 bits, a HEIC and a DNG to every format in sRGB and P3, and check the numbers of a known patch.
- [ ] **Step 5: Full suite; tick #3, #4, #24 in TODO.md and the open-issues plan; commit.**
