# Audit of the image transformations: SIMD, unsafe code, shared memory (December 2026)

This is the reading half of the audit in `TODO.md` section 3. It lists every place that touches pixels, proposes
changes, and says how to measure them. **Nothing was built, run or timed for it.**

How sure each statement is:

- **Measured**: taken from `docs/batch-performance-2026-12.md` or `docs/develop-fit-memory-2026-12.md`.
- **Read**: seen in the source, with a file and line.
- **Estimate**: my calculation, with its reasoning. It can be wrong by a factor of two or more.
- **From knowledge**: general .NET or CPU behaviour that was not checked here, for example by disassembly.

## Summary

1. The largest gains are not in SIMD. They are in single-threaded loops, `Math.Pow` per sample, and work done only to
   feed an external tool.
2. The guided-filter steps are probably limited by memory traffic, not arithmetic. Fewer passes should help more than
   wider vectors. This is the main point to test.
3. Bounds checks are not worth removing on their own. No loop was found where they look like the main cost.
4. Pooling more buffers saves memory, not time. That was already measured.
5. Several of the best items are in dngSharp, so they are upstream offers.

## Scope and units

- Test PC: i7-10700F, 8 cores and 16 threads, AVX2 and FMA, no AVX-512, 16 MB L3. `Vector<float>` holds 8 values.
- "B/px" is bytes per pixel of the image. One float plane is 4, planar float RGB is 12, 8-bit RGB is 3, 16-bit RGB is 6.
  24 MP at 12 B/px is 288 MB.
- dngSharp was read in its working tree, on the branch `feature/gpu-nuget-package`. Mige used package 0.2.2 then. I did not
  check that the two are the same, so confirm line numbers against the tag before opening an issue.
- `AllowUnsafeBlocks` is on only in `Mige.Codecs.Common`.

### Where the time goes today (measured)

Averages for one file of about 24 MP, one at a time, rendered on the GPU. They are batch totals divided by 24.

| Phase | Plain | With `--xmp-develop` |
|---|---|---|
| Prepare and plan (CPU) | 0.45 s | 0.56 s |
| Device, with transfers | 0.14 s | 0.18 s |
| Quantise to 8 bits (CPU) | 0.19 s | 0.19 s |
| Post steps (CPU) | none | 0.67 s |
| Encode and write | 0.32 s | 0.375 s |
| **Total** | **1.23 s** | **2.1 s** |

A saving of 0.05 s is therefore 4% of a plain conversion and 2.4% of a develop conversion.

## 1. Inventory

Column "Par." says how the loop runs: **P** in parallel, **S** on one thread. "Alloc" is new managed memory per pixel,
"lent" means `PlaneScratch`. "Zeroed" marks a `new T[]` whose clearing is wasted, because every element is written.
"8/16" is the bit depth of the interleaved image going in or out.

### 1a. File bytes to Stage 3 (dngSharp, `src/DngSharp.Dng.Sdk`)

| Place | Types | Passes | Alloc | Par. | Vector or unsafe | Notes |
|---|---|---|---|---|---|---|
| `Pipeline/StripReader.cs:385-394` read strips | bytes | 1 | file size, one array per strip | S | no | all strips are read before decoding starts |
| `StripReader.cs:285-320` decode into place | u8, u16, f16, f32 | 1 + copy | stage 1 image; scratch from `ArrayPool` | P per tile | no | several planes go to an interleaved scratch, then to planar |
| `Pixels/PixelKernels.cs:61-91` interleaved to planar | any | 1 per plane | none | in the tile | row `CopyTo` only when both steps are 1 | otherwise a scalar loop with a stride |
| `Codecs/DeflateDecoder.cs:30-43` | bytes | 2 | tile size + compressed size, zeroed | in the tile | no | `ToArray()` and `scratch` per tile, then a copy |
| `Codecs/UncompressedDecoder.cs:54-89` byte swap | u16, u32, u64 | 1 | none | in the tile | no | scalar; `ReverseEndianness(span)` exists |
| `Codecs/PredictorDecoder.cs:47-133` | u8, u16, u32 | 1-3 | row from pool | in the tile | no | running sums; float byte order with an inner byte loop |
| `DngSharp.Dng.Sdk.Jxl/JxlDecoder.cs:87-105` | native | native | none | in the tile | `fixed` | writes straight into the scratch |
| `Pipeline/RowColumnInterleave.cs:54-93` | any | 1 | whole stage 1 | S | no | `Slice().CopyTo()` per sample; only files with interleave factors |
| `Pipeline/Stage2Builder.cs:119-139` linearise, fast path | to f32 | 1 | 4 (mosaic) | P, 256 px tiles | `Vector<float>` | one plane, no table, one black level, no deltas |
| `Stage2Builder.cs:142-197` linearise, general path | f64 to f32 | 1 | 4 or 12 | P | no | per sample: two `OffsetBytes`, a type switch, `%` for a repeating black |
| `Pipeline/DemosaicBilinear.cs:89-146` | f32 | 1 | 12 | P, 64-row tiles | no | per pixel three calls, each testing 8 neighbours |
| `Pipeline/ImageCrop.cs:22-36` | any | 1 | 12, up to twice, plus the mask | S | row copy | called at `Render/DngRenderer.cs:208, 233` |

`SimpleImage` always allocates with `new byte[]` (`Imaging/DngImage.cs:69`), so each of these images is cleared first.

### 1b. Stage 3 to interleaved RGB

| Place | Types | Passes | Alloc | Par. | Vector or unsafe | Notes |
|---|---|---|---|---|---|---|
| dngSharp `Render/ProfileEdits.cs:45-73` white-balance gains | f32 | copy + 1 | 12 | S | no | `OffsetBytes` per sample; called from Mige `Develop/DevelopRenderer.cs:383` |
| Mige `Develop/DevelopRenderer.cs:452-480` `ScaleStage3` | f32, maths in f64 | 1 | 12, or in place | P | no | offsets computed twice per sample; `HighlightRecovery.Reconstruct` per pixel |
| dngSharp `Render/Stage3Renderer.cs:501-527, 622-651` simple render | f32 | 1 | 12 | P | `Vector<float>` | only without tone curve and HSV tables, so rarely used |
| `Stage3Renderer.cs:766-865` full render | f64 | 1 | 12 | P, 256 px tiles | no | `Func<double,double>` calls and table lookups per pixel |
| GPU: `GpuRenderPipeline.cs` `Upload`, `Download` | f32 | 2 | 12 | device | driver copy | managed memory, 12 B/px up and 12 down |
| `Stage3Renderer.cs:433-472` 8-bit quantise | f32, f64, u8 | 1 per plane | 3 (`DngRenderer.cs:487`) zeroed | P | no | `Math.Pow` per sample; **measured 0.19 s** |
| `Render/Quantize16.cs:12-40` 16-bit quantise | f32, f64, u16 | 1 | 6 zeroed | **S**, P since 0.2.3 | no | `Math.Pow` and `OffsetBytes` per sample (as read, before 0.2.3) |
| `Render/MaskCompositor.cs:20-89` | u8 or u16, f64 | 1 | none | S | no | only files with a mask; the 16-bit one makes a new span per pixel (71-73) |
| `Render/OrientedImage.cs:47-57` turn | bytes | 1 | 3 or 6 zeroed | **S** | no | `Slice().CopyTo()` per pixel, down the columns for 90 degrees |
| Mige `DngDevelop.cs:127-131` `Rotate16` | u16 as bytes | +1 | +6 | S | `ToArray` | a second full copy after the turn |

Since dngSharp 0.2.3 (after this reading) 16-bit output renders on the GPU like 8-bit, and is quantised on the CPU in parallel.

### 1c. Look tables and tone curves

`Develop/Color/LookTableBuilder.cs:31-123`, `HslAdjust`, `GrayscaleMix`, `ColorSliders` and `Develop/Tone` work on tables of
at most some tens of thousands of cells, on one thread. Their cost does not grow with the image.
`Develop/Balance/WhiteBalanceGains.cs` computes only two numbers.

### 1d. Post steps and shared filters (`src/Mige.Codecs.Dng/Develop`)

All work on 8 or 16 bits through `ISample<T>`. The JIT makes one body per depth, so the generic code should cost nothing
(from knowledge). `Parallel.For` runs per row unless stated.

| Place | Types | Passes | Alloc | Par. | Vector | Notes |
|---|---|---|---|---|---|---|
| `Post/PostPixels.cs:19-37` `ToGamma` | to f32 | 1 | 12 | P | no | uninitialised |
| `PostPixels.cs:43-64` `FromGamma` | f32, f64 | 1 | 3/6 | P | no | uninitialised |
| `PostPixels.cs:70-89, 123-135` `Luma` | f32 | 1 | 4 | P | no | uninitialised |
| `PostPixels.cs:96-120` `WithLuma` | f32 | 1 | 3/6 | P | no | uninitialised |
| `Detail/Luma.cs:19-38` `Split` | f64 to f32 | 1 | 12 zeroed | P | no | three planes |
| `Luma.cs:49-61` `Y` | f64 to f32 | 1 | 4 zeroed | P | no | |
| `Luma.cs:86-101` `Join` | f64 | 1 | 3/6 zeroed | P | no | `Math.Round` per sample |
| `Detail/GaussianBlur.cs:13-82` | f32 | copy + 2 | 4, two planes lent | P | `Vector<float>` | the copy (26-27) is there because a closure cannot hold a span |
| `Detail/GuidedFilter.cs:66-126` `Filter` | f32, sums f64 | 2 + 4k boxes, 1 + 3k loops | 4 per input, three planes lent | P | in `Box` only | k inputs; serial `Array.Copy` at 74 |
| `GuidedFilter.cs:130-175` `FilterSelf` | f32, sums f64 | 4 boxes, 3 loops | three planes lent | P | in `Box` only | |
| `GuidedFilter.cs:180-265` `Box` | f32, sums f64 | 2 | 0.5 KB per strip | P, rows then 64-column strips | columns only | the row pass is a scalar running sum |
| `CropStep.cs:121-131` straight | T | 1 | 3/6 zeroed | S | row copy | |
| `CropStep.cs:135-179` rotated | f64 | 1 | 3/6 zeroed | P | no | bilinear |
| `ChannelCurveStep.cs:57-76` | T | 1 | 3/6 zeroed | P | no | table of 256 or 65536 entries per channel |
| `Detail/ColorNoiseStep.cs:54-60` | f32 | `Split`, 10 boxes, `Join` | 12 + 8 + 3/6 | P | `Box` | |
| `Detail/LuminanceNoiseStep.cs:51-63` | f32 | `Luma`, 4 boxes, `WithLuma` | 4 + 3/6 | P | `Box` | |
| `Detail/SharpenStep.cs:52-99` | f32 | `Y`, 1-2 blurs, 1 loop | 4 + 4-8 + 3/6 zeroed | P | blur | rounding and clamp per channel |
| `Local/DehazeStep.cs` | f32 | 2 patch minima, 6 boxes, about 6 loops | 12 + several planes | P | minimum, `Box` | `new int[]` of 4 B/px (85); serial scan of all pixels (113-122) |
| `Local/LocalContrastStep.cs:51-134` | f32 | 4 or 8 boxes, 1 blur, loops | 4 + 3/6 | P | `Box`, blur | serial clear of `delta` |
| `Local/LocalToneStep.cs:53-73` | f32, f64 | 4 boxes, 1 loop | 4 + 3/6 | P | `Box` | |
| `Color/ColorGradeStep.cs:145-170` | f64 | 3 | 12 + 3/6 | P | no | three `Math.Pow` per pixel unless blending is at its default |
| `Effects/VignetteStep.cs:98-161` | f64 | copy + 1 | 3/6 | P | no | up to two `Math.Pow` per pixel; three more at 16 bits (171). The 8-bit encode uses a table |
| `Effects/GrainStep.cs:74-151` | f64, f32 | noise, 2 blurs, 2 loops | 4 + 8 + 3/6 | P | blurs | `Log`, `Sqrt` and `Cos` per pixel |

`Post/PlaneScratch.cs` keeps at most two idle planes, on purpose, to limit the peak of a batch.

### 1e. Encoders, Skia and external tools

| Place | Passes | Alloc | Par. | 8/16 | Notes |
|---|---|---|---|---|---|
| `Mige.Codecs.Common/SkiaBitmapFactory.cs:30-52` RGB to RGBX | 1 | 4 native | S | 8 | `unsafe` target, bounds-checked source |
| `SkiaBitmapFactory.cs:58-80` | 1 | 8 native | S | 16 | same shape |
| `SkiaBitmapFactory.cs:17-24` encode | 1 + copies | output size, twice or more | S | both | growing `MemoryStream`, then `ToArray` |
| `SkiaImageReader.cs:20-54` | 3 | 4 + 4 native, 3 zeroed | S | 8 | decode, draw to a second bitmap, drop the fourth byte |
| `TiffImageEncoder.cs:34-121` | 2 copies | 6 / 12 | S | both | `MemoryStream` of the right size, then `ToArray` |
| `Mige.Codecs.Jpegli/JpegliImageEncoder.cs:29-57` | file out, file in | output | S | 8 | PPM written straight from `Pixels` |
| `Mige.Codecs.JpegXl/JpegXlImageEncoder.cs:21-68` | file out, file in | a row at 16 bits | S | both | byte swap is already vectorised in .NET |
| `Mige.Codecs.Avif/AvifImageEncoder.cs:32-51` | bitmap, PNG encode, file out, file in | 4/8 native + PNG | S | both | the PNG is fully compressed, then thrown away |
| `Mige.Codecs.Heif/HeifImageDecoder.cs:55-78` | file copy, PNG out, `SkiaImageReader` | 11 | S | 8 | copies the input file first |
| `Mige.Codecs.LibRaw/LibRawImageDecoder.cs:63-84, 134-164` | file copy, PPM in | 3 zeroed | S | 8 | copies the input file first; the PPM goes straight into the result |
| `Mige.Core/ImageConverter.cs:77-90` | 1 | none | S | both | writes the encoded array |

### 1f. Can the tools read stdin and write stdout?

Read in `build\vendor`. The built programs in `tools\` were not run and may come from other sources.

| Tool | Input from stdin | Output to stdout | Source |
|---|---|---|---|
| `cjpegli` | yes, `-` | yes, `-` | `tools/file_io.h:37-49`; binary mode is set on Windows |
| `cjxl` | yes, `-` | yes, `-` | same file in libjxl; `tools/cjxl_main.cc:1068, 1195` |
| `avifenc` | yes, `--stdin --input-format png` | no, needs a file | `apps/avifenc.c:1511-1553`; binary mode is set |
| `dcraw_emu` | none found | yes, `-Z -` | `samples/dcraw_emu.cpp:106, 485, 611`; `src/write/tiff_writer.cpp:34` sets binary mode |
| `heif-dec` | none found | none found | `examples/heif_dec.cc:723-851`, `heifio/encoder_png.cc:69` |

For an unknown size, `file_io.h` reads 16 KB chunks into a list and joins them. The tool then holds the image twice for
a moment, which it does not do for a file.

## 2. Opportunities

"Identical" means that every output byte stays the same. All gains are estimates for 24 MP unless marked as measured.

### 2a. Intrinsics, SIMD and cheaper arithmetic

**A1. 16-bit quantise in parallel (upstream, `Quantize16.cs:24-38`).**
Change: the parallel row loop that the 8-bit version already has, and typed row spans.
Why: 72 million `Math.Pow` calls run on one thread. The parallel 8-bit loop takes 0.19 s (measured). With a speed-up of
7 to 9 on 16 threads, the serial loop should take 1.3 to 1.7 s. Gain: **about 1.1 to 1.5 s per 16-bit file**, 3 to 4 s at
60 MP. Identical: yes, the samples are independent. Risk: low. Test: one thread against many, and a ramp. The draft
in `docs/upstream/2026-12-27-dngsharp-gpu-rgb16.md` already asks for this. **Done upstream in 0.2.3.** The
gain itself is not measured, because 0.2.2 was not timed at 16 bits. With 0.2.3 a whole 16-bit colour render of a 24 MP file,
quantise included, takes 0.48 s on the GPU and 1.40 s on the CPU (`docs/16-bit-output-2026-12.md`), so the parallel loop
takes less than 0.48 s where the serial one was estimated at 1.3 to 1.7 s.

**A2. 8-bit quantise by a threshold table (upstream, `Stage3Renderer.cs:453-470`).**
Change: find the byte from the float's upper bits plus one or two comparisons. `VignetteStep.cs:175-254` does this.
Why: it replaces a power of perhaps 20 ns by a few ns. Gain: **0.10 to 0.15 s of the measured 0.19 s**, about 10% of a plain
conversion. It also shortens the time spent under the GPU lock in a batch. Identical: yes, if a test compares all
floats in 0..1, about one billion values. Run that test once on demand; the check at start-up covers only the values near the boundaries.
NaN needs care, because `(byte)NaN` is what the present code returns. Risk: low to medium.

A 16-bit table would need 65535 thresholds and may leave the L1 cache. Try A1 first.

**A3. White-balance gains in one parallel vector pass (`DevelopRenderer.cs:383`).**
Change: Mige multiplies the red and blue planes itself, or dngSharp's `ApplyGains` does it per row in parallel. When
`ScaleStage3` also runs, one pass can do both only if the rounding is kept: gain first in float, then the rest.
Why: today there is a serial copy of 288 MB and a serial loop with an offset calculation per sample.
Gain: **0.15 to 0.3 s**, only for files whose white balance is applied. Identical: yes, one float multiply per sample.
Risk: low; the needed dngSharp members are public. Test: compare Stage 3 bytes with the old method.

**A4. Row pass of `Box`, four rows at a time (`GuidedFilter.cs:182-208`).**
Why: each value waits for an add and a subtract of the value before it, about 8 cycles, so the CPU mostly waits. Four
rows are four independent chains that fit one `Vector256<double>`. Gain: 2 to 3 times on this pass **if it is not limited
by memory**, which I doubt with 16 threads. Identical: yes, with the same order per row. Not identical:
`sum + (a - b)`, or a multiply by `1 / whole`. Risk: medium, more code for the borders. Decide after M2 below.

**A5. Vectorise the simple loops.**
Candidates: `ToGamma`, `FromGamma`, `Luma`, `WithLuma`, `Split`, `Join`, the slope loops of the guided filter, the last loop
of `SharpenStep`, and `ScaleStage3` when all three channels are at or below the 0.90 where highlight recovery starts.
Gain: 2 to 4 times on the loop, but each is probably only 10 to 25 ms, so **perhaps 5% of the post steps in total**.
Identical: yes with separate multiply and add, IEEE divide, and widening to double where the code uses double. Take care
with `Math.Max` and NaN, and with `Math.Round(..., AwayFromZero)`. RGB interleaving needs a permute, except in `ToGamma` and
`FromGamma`, which treat all samples alike. Risk: low per loop, but it adds much code.

**A6. Column pass of `GaussianBlur` (`GaussianBlur.cs:64-78`).**
Change: add up all taps for a block of columns in registers, then store once. Today every tap loads and stores the result.
Gain: 1.5 to 2 times on that pass, a few tens of ms per blur with many taps. Identical: yes, if the sum starts at 0 and keeps
the tap order. Risk: low.

**A7. Vignette and grain.**
Vignette: skip the radius power where `up + vp` is safely inside the start radius, and use a table for the 16-bit encode.
Gain: up to half of the step. Identical: yes with a margin for rounding. Grain: keep the row sums in local variables
(`GrainStep.cs:117-126`), since they sit side by side in an array and threads may share cache lines. Identical: yes.
A vector `Log` or `Cos` would not be identical.

**A8. dngSharp decode and demosaic (upstream).**
- `DemosaicBilinear`: one loop per row type for the interior. 5 to 10 times on that loop. Identical if the sums keep their
  order. Only mosaic files gain.
- `Stage2Builder`: the general path serves every file with a repeating black level (such as 2 x 2) and every file with three
  planes. Row-wise code should be 3 to 5 times faster. Identical only if it computes in double, as now. The existing fast
  path computes in float, so extending that path as it is would change the last bits.
- `PredictorDecoder` and `UncompressedDecoder`: fixed-size byte shuffles, and `BinaryPrimitives.ReverseEndianness` on spans.
- `HueSatMapRenderTask`: replace the delegates by generic structs. This helps CPU renders only.

`Prepare` is the largest CPU phase, but I cannot say how it divides. JPEG XL decoding may take most of it, and then these
changes give little. Measure first (M1).

### 2b. Unsafe code and bounds checks

**B1. A typed, parallel, blocked turn (`OrientedImage.cs:47-57`, `DngDevelop.cs:115, 127-131`).**
Change: a Mige or upstream method for `(byte, byte, byte)` and `(ushort, ushort, ushort)` pixels, in blocks of about
64 x 64, in parallel. Why: per pixel there are two slices, a variable-length copy and index maths, on one thread, and a
90 degree turn reads one pixel per source row, which misses the cache. `Rotate16` also copies the result once more.
Gain: **0.1 to 0.2 s at 24 MP and 0.3 to 0.6 s at 60 MP**, for turned files only. Identical: yes, it only moves data. Risk: low.
Test: all eight orientations, odd sizes, one-pixel sizes. Safe spans with `MemoryMarshal.Cast` should be enough.

**B2. RGB to RGBX by byte shuffle (`SkiaBitmapFactory.cs:30-80`, `SkiaImageReader.cs:43-50`).**
Change: `Vector128.Shuffle` over 12 to 16 bytes, or 4-byte reads and writes, in parallel by rows. Gain: **20 to 30 ms** per
encode, about 2%. Identical: yes. Risk: low; the last pixels must not read past the source.

**B3. Bounds checks elsewhere.** Not proposed. See section 3.

### 2c. Shared memory and fewer copies

**C1. Cheap temporary PNG for AVIF (`AvifImageEncoder.cs:42`).**
Change: write the PNG with zlib level 0 or 1 through `SKPngEncoderOptions`, or write a small uncompressed PNG directly. Why:
the file is read once and deleted, yet Skia compresses 96 MB on one thread. Gain: **1 to 2 s**, more at 16 bits, by the usual
speed of zlib at its default level (30 to 80 MB/s). The share of the whole conversion is unknown, because `avifenc` itself
may take much longer. Identical: the pixels are, so the AVIF should be; compare the files. Risk: low. The temporary
file grows, to about 72 MB at 24 MP and 144 MB at 16 bits. This needs no pipe.

**C2. The same for HEIC input.** `heif-dec` has `--png-compression-level` (`heif_dec.cc:136`). Level 0 or 1 saves perhaps
0.5 to 1.5 s at 24 MP. Identical: yes. One argument. Check first that the installed `heif-dec` accepts it.

**C3. Less traffic in the guided filter (`GuidedFilter.cs`).**
Changes, each of which can be taken alone:
- let `Box` read one plane and write another, so that `meanI` needs no copy (74, 143);
- form `i * i` and `i * p` inside the row pass, rounded to float as now;
- compute the slope in the last column pass, and the final `a * i + b` in the last box;
- give `FilterSelf` and `Filter` arrays, not spans, so callers need no copies (17-35).

Why: 0.67 s for the post steps on 8 cores is about 1000 cycles per pixel, far more than the arithmetic needs. One `Box`
moves about 28 B/px, so colour noise reduction with its ten boxes moves about 9 GB at 24 MP. At an assumed 35 GB/s that
alone is 0.26 s. The changes remove about 25 to 35% of the traffic. Gain: **15 to 30% of the guided-filter steps, 0.05 to
0.15 s per develop file**. Identical: yes if every intermediate is still rounded to float. Risk: medium, the
code becomes harder to follow. Test: bit comparison with the present filter for several radii and sizes.

**C4. Wider strips in `Box`.** `Strip` is 64 columns, so each strip steps through memory by a full row. Try 128, 256 and 512.
Gain: 0 to 20% of the column pass. Identical: yes. It is a change of one constant, so test it before C3.

**C5. Uninitialised arrays.** `GC.AllocateUninitializedArray` at `Luma.cs:22-24, 51, 89`, `SharpenStep.cs:70`,
`ChannelCurveStep.cs:65`, `CropStep.cs:124, 155`, `DehazeStep.cs:85`, `SkiaImageReader.cs:39` and `LibRawImageDecoder.cs:154`.
Not at `GaussianBlur.cs:63`, which adds to its result. Gain: 5 to 30 ms per file, since the clearing runs on one thread.
Part of it is page faults, which stay. Identical: yes, if every element really is written; check the rotated crop. Risk: low.

**C6. No copy of the input file for `dcraw_emu` and `heif-dec`.** Both decoders ignore `DecodeContext.SourcePath`. When it is
set, pass that path. Gain: one file copy, 20 to 100 MB, 20 to 200 ms depending on the disk and the virus scanner. Identical:
yes. Risk: low. Keep the copy for streams, and check paths with unusual characters.

**C7. Pipes instead of temporary files.** Possible for `cjpegli` and `cjxl` both ways, for `avifenc` input and `dcraw_emu` output.
Gain: unclear. Windows keeps small temporary files in its cache, so the time saved may be only the virus scan, 10 to
100 ms. Pipes move data in small blocks and can be slower. The real benefits are no files left after a crash and less
disk wear. Risk: medium. Input, output and error text must be handled at the same time or the process hangs. A named
shared-memory section is not possible: none of the tools accepts one. Identical: yes.

**C8. Fewer output copies.** Let the TIFF encoder write into one array of the exact size (saves 3 or 6 B/px), and let encoders write to a
stream. Gain: about 10 to 40 ms, and a lower peak. Identical: yes. A stream overload changes a public interface.

**C9. `SkiaImageReader` straight to RGBA.** Decode into the RGBA bitmap and skip the canvas pass: 4 B/px and one pass less.
Identical for opaque images. Half-transparent images can differ by rounding, so keep the present path for them.

**C10. Upstream copies.** Crop as a view or in parallel; quantise per tile, so the 12 B/px linear image is not needed; quantise
on the GPU and download 3 B/px instead of 12. The last is not identical to the CPU's `Math.Pow`, but the accepted
difference between GPU and CPU is already 2 codes. Since 0.2.3 this covers 16-bit output too, which would download
6 B/px; there the GPU and the CPU now differ by at most 1 code of 65535 on five samples, which a `pow` on the GPU may not keep.

## 3. Tempting, but not worth it

- **Removing bounds checks with `unsafe` in the scalar loops.** The JIT probably does not remove these checks: the arrays are
  fields of a closure and loops start at `row * width`. But a check is one well-predicted compare, next to divisions,
  conversions, powers or cache misses. Vectorising a loop removes most checks anyway. Not verified; `DOTNET_JitDisasm`
  would show it.
- **More planes in `PlaneScratch`.** Measured: lending planes gave 64.7 s against 65.5 s. It saves memory, not time, and more
  idle planes would raise the peak of a batch.
- **`Vector512`.** The test PC has no AVX-512, and `Vector<T>` already uses AVX2.
- **FMA.** It rounds once instead of twice, so it can change output codes, pinned tests and fitted values. The loops that would
  use it are probably limited by memory. As far as I know, .NET does not turn `a * b + c` into FMA by itself, so today's
  results do not depend on it.
- **Waiting for the JIT to vectorise.** It does not vectorise ordinary loops (from knowledge). What is already fast: `CopyTo`,
  `Array.Copy`, `Fill`, `Clear` and `ReverseEndianness` on spans.
- **Look tables and tone curves.** Too small to matter for one image.
- **Vector approximations of `Math.Pow`, `Log` or `Cos` in the post steps.** Not identical. Tables with checked thresholds give the gain
  without that, for 8-bit output.
- **`Math.Sqrt` for `Math.Pow(x, 0.5)`.** Not shown to be identical, and rare.
- **Folding the symmetric blur kernel.** Changes the order of the sums, so also the output.
- **Table lookups with gather in `ChannelCurveStep`.** Gather is about as fast as single loads on this CPU.
- **Larger work items for `Parallel.For`.** It already groups rows, and a row of 6000 pixels is far more work than a call.
- **Float images between steps, or chroma filtering at half size.** Probably the largest possible gain, since it removes conversions or
  three quarters of the chroma traffic. But it changes the output and needs a new fit. A separate decision, not an optimisation.
- **Non-temporal stores in `Box`.** They could save about 8 of 28 B/px, but need `unsafe`, alignment and fences, and are slower when the
  data is still wanted in the cache. Consider them only if M2 shows a clear memory limit and C3 is done.

## 4. Provisional ranking

Gain divided by effort and risk, before any measurement.

| Rank | Item | Estimated gain, 24 MP | Applies to | Identical | Effort |
|---|---|---|---|---|---|
| done | A1 parallel 16-bit quantise | 1.1-1.5 s; before and after not compared | 16-bit output | yes | in dngSharp 0.2.3 |
| 2 | C1 cheap PNG for AVIF | 1-2 s | AVIF output | pixels yes, check the file | small |
| 3 | A2 8-bit quantise by table | 0.10-0.15 s | every 8-bit DNG | yes, after a full check | medium, upstream |
| 4 | B1 blocked parallel turn | 0.1-0.2 s | turned files | yes | small |
| 5 | A3 white-balance gains | 0.15-0.3 s | files with changed white balance | yes | small |
| 6 | C3 + C4 guided filter traffic | 0.05-0.15 s | develop | yes | medium |
| 7 | C2, C6 tool arguments | 0.5-1.5 s; 0.02-0.2 s | HEIC; HEIC and raw | yes | very small |
| 8 | C5 uninitialised arrays | 5-30 ms | develop | yes | very small |
| 9 | A8 decode and demosaic | unknown | mosaic and three-plane files | yes, with care | medium, upstream |
| 10 | B2, C8, C9 Skia and TIFF copies | 10-40 ms each | output | yes, C9 opaque only | small |
| 11 | A4, A5, A6, A7 | a few ms to 30 ms each | develop | yes | medium |
| 12 | C7 pipes | unclear | external tools | yes | medium |

## 5. Measurement plan

The PC has crashed under load, so run one thing at a time, stop at the first sign of trouble, and never start a batch.
Use a Release build and one worker (`--jobs 1`), with nothing else running. **Accept a change if its output is
identical and it saves at least 5% of a whole conversion it applies to, or at least 20 ms with very little code.**

| Run | What | Size and runs | Decides |
|---|---|---|---|
| M0 | `DOTNET_JitDisasm` for `Box`, `ToGamma` and the slope loop | 256 x 256, once | The claims on bounds checks and FMA |
| M1 | Stopwatch around: read, decode, linearise, demosaic, crop, gains, `ScaleStage3`, render, quantise, turn, each post step, encode, tool | one 24 MP file, 1 warm-up + 5; one 60 MP file, 1 + 3 | How `Prepare` divides, and the true shares |
| M2 | `Box` alone with 1, 4, 8 and 16 threads, `Strip` 64 and 256 | one synthetic 24 MP plane, 5 runs each | Memory limit or not; A4 or C3; C4 |
| M3 | 8-bit quantise: power and table; 16-bit: one thread and all (`DngHost.MaxThreads`) | one 24 MP image, 5 runs; 60 MP, 3 runs | A2, and the gain of A1 |
| M4 | Turn by 90 and 180 degrees, old and new, both depths | 24 MP, 5 runs; 60 MP, 3 runs | B1 |
| M5 | White-balance gains, old and new | 24 MP, 5 runs; 60 MP, 3 runs | A3 |
| M6 | AVIF: PNG encode time and `avifenc` time apart, at levels 6, 1 and 0; both depths | one 24 MP image, 3 runs each | C1 |
| M7 | RGB to RGBX, TIFF, `SkiaImageReader` | one 24 MP image, 5 runs | B2, C8, C9 |

Report the median, lowest and highest time, and the allocated bytes (`GC.GetTotalAllocatedBytes`). M2 to M5 and M7 last seconds.
M1 and M6 are the only heavy ones: about 10 conversions and 18 AVIF encodes. `PostStepBenchmarkTests` already times the
M9 steps on 24 MP and `DetailPerformanceTests` the detail steps, so M1 can reuse them on synthetic images.

What would confirm or reject each idea:

- **A1**: shipped in dngSharp 0.2.3, so there is nothing to decide; M3 only records the gain.
- **A2**: rejected if the table saves under 60 ms, or if one float in 0..1 gives another byte.
- **A3, B1**: rejected if the present code takes under 60 ms.
- **C3 rather than A4**: 8 threads less than 4.5 times as fast as 1, and 16 no better than 8, means a memory limit, so take C3.
  Near 8 times means the CPU is the limit, so take A4 and A5.
- **C4**: take the width that is at least 5% faster at 24 MP and not slower at 60 MP.
- **C1**: rejected if the PNG is under 5% of the AVIF conversion, or if the AVIF files differ.
- **A8**: worth an upstream offer only if linearise plus demosaic is over 20% of `Prepare`.
- **C5**: no separate run; compare allocation and time in M1 before and after.
- **C7**: only if M1 shows over 50 ms between the end of writing the file and the start of the tool's work.

To check that output is identical, compare SHA-256 of the pixels at both depths. Existing tests that help: `EightBitOutputTests`,
`SixteenBitRenderTests`, `PlaneScratchTests`, and the golden and GPU parity tests. New SIMD code also needs widths that are not a
multiple of 8, images of 1 pixel, and values at 0, 1, just above 1, negative and NaN.

## 6. Problems seen while reading

These are not performance items, and none was reproduced.

- **A tool could hang the conversion** (confirmed and fixed in `8115408`). All five wrappers read the error text to its end before they read the normal output. A tool
  that writes more than the pipe holds to its normal output would wait forever, and so would Mige. See `AvifImageEncoder.cs:77-78`,
  `HeifImageDecoder.cs:107-108`, `JpegliImageEncoder.cs:75-76`, `JpegXlImageEncoder.cs:86-87` and `LibRawImageDecoder.cs:115-116`.
  The tools write little there today, so it is a risk, not a known failure. Pipes (C7) would make it real.
- **Photos may come out sideways** (confirmed for JPEG and WebP and fixed in `ab7a01c`). `SkiaImageReader.cs:22` uses `SKBitmap.Decode`, which as far as I know ignores the EXIF orientation,
  and the encoders write no metadata. A turned phone JPEG would lose its orientation. Test with one such file.
- **`DngDevelop.Rotate16` passes 6 bytes per pixel** to a method with `int` sizes, so it fails above about 357 MP.

## 7. What only a measurement can tell

- How `Prepare` divides between reading, JPEG XL, linearising, demosaicing and copies.
- Whether the guided filter is limited by memory, and at how many threads.
- The share of the temporary PNG in an AVIF conversion.
- Whether temporary files cost anything noticeable on this PC, with its virus scanner.
- Whether the JIT removes any bounds checks in these loops, and whether that matters.
