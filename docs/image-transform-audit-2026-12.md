# Audit of the image transformations: SIMD, unsafe code, shared memory (December 2026)

The audit asked for in `TODO.md` section 3, in two halves. The reading half (sections 1 to 3 and 6) lists every place that
touches pixels and proposes changes. The measuring half (sections 4, 5 and 7) timed them on 2026-12-27. Prototypes were
built outside the repository only; **no production code was changed.** Where a measurement disagrees with an estimate in
section 2, a line there starting with "Measured:" says so.

How sure each statement is:

- **Measured**: in section 5, or taken from `docs/batch-performance-2026-12.md` or `docs/develop-fit-memory-2026-12.md`.
- **Read**: seen in the source, with a file and line.
- **Estimate**: my calculation, with its reasoning. It can be wrong by a factor of two or more.
- **From knowledge**: general .NET or CPU behaviour that was not checked here, for example by disassembly.

## Summary

1. **Seven changes in Mige are worth building** (section 4). The largest: a cheap temporary PNG saves 1.6 s of a 24 MP
   AVIF conversion, reading a JPEG straight into RGBA 0.18 s, a blocked turn 0.18 s, white-balance gains in parallel
   0.18 s, and fewer passes in the guided filter 0.24 s.
2. **Three are offers to dngSharp:** the 8-bit quantise by a table (0.09 s of every 8-bit DNG), linearise and demosaic
   (0.17 s for a Bayer file), and no copy when the crop is the whole image (0.05 s).
3. Every prototype gives the same bytes as the present code in the checks of section 5.
4. The guided filter is limited by memory in its column pass only; its row pass is limited by the CPU. Fewer passes and
   wider strips still beat four rows at a time.
5. Decoding the JPEG XL or lossless JPEG tiles is about half of `Prepare` for the two merged photos, but only 25% and 11%
   for the two Bayer files. Most of the rest is copies and loops in dngSharp that could be faster.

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

"Identical" means that every output byte stays the same. All gains are estimates for 24 MP, made before
the measurements, unless marked as measured.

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
Measured: 1.35 s on one thread, 0.11 s in parallel.

**A2. 8-bit quantise by a threshold table (upstream, `Stage3Renderer.cs:453-470`).**
Change: find the byte from the float's upper bits plus one or two comparisons. `VignetteStep.cs:175-254` does this.
Why: it replaces a power of perhaps 20 ns by a few ns. Gain: **0.10 to 0.15 s of the measured 0.19 s**, about 10% of a plain
conversion. It also shortens the time spent under the GPU lock in a batch. Identical: yes, if a test compares all
floats in 0..1, about one billion values. Run that test once on demand; the check at start-up covers only the values near the boundaries.
NaN needs care, because `(byte)NaN` is what the present code returns. Risk: low to medium.
Measured: 110 to 20 ms at 24 MP, and all 2^32 float values give the same byte.

A 16-bit table would need 65535 thresholds and may leave the L1 cache. Try A1 first.

**A3. White-balance gains in one parallel vector pass (`DevelopRenderer.cs:383`).**
Change: Mige multiplies the red and blue planes itself, or dngSharp's `ApplyGains` does it per row in parallel. When
`ScaleStage3` also runs, one pass can do both only if the rounding is kept: gain first in float, then the rest.
Why: today there is a serial copy of 288 MB and a serial loop with an offset calculation per sample.
Gain: **0.15 to 0.3 s**, only for files whose white balance is applied. Identical: yes, one float multiply per sample.
Risk: low; the needed dngSharp members are public. Test: compare Stage 3 bytes with the old method.
Measured: 227 to 44 ms, as estimated.

**A4. Row pass of `Box`, four rows at a time (`GuidedFilter.cs:182-208`).**
Why: each value waits for an add and a subtract of the value before it, about 8 cycles, so the CPU mostly waits. Four
rows are four independent chains that fit one `Vector256<double>`. Gain: 2 to 3 times on this pass **if it is not limited
by memory**, which I doubt with 16 threads. Identical: yes, with the same order per row. Not identical:
`sum + (a - b)`, or a multiply by `1 / whole`. Risk: medium, more code for the borders. Decide after M2 below.
Measured: **the doubt was wrong.** The row pass runs 7.7 times as fast on 8 threads as on one, so the CPU is its limit.
Alone, four rows at a time gain nothing clear in the whole filter; on top of C3 and C4 they add 27 ms.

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

Measured: demosaic is 3.9 and 4.9 times faster, below the 5 to 10 guessed. Linearise is 2.5 to 3.8 times faster for 16-bit
samples, through a table of all 65536 values, and 1.7 to 1.8 times for float samples.

`Prepare` is the largest CPU phase, but I cannot say how it divides. JPEG XL decoding may take most of it, and then these
changes give little. Measure first (M1). Measured: decoding takes 11 to 53% (section 5), so they do matter.

### 2b. Unsafe code and bounds checks

**B1. A typed, parallel, blocked turn (`OrientedImage.cs:47-57`, `DngDevelop.cs:115, 127-131`).**
Change: a Mige or upstream method for `(byte, byte, byte)` and `(ushort, ushort, ushort)` pixels, in blocks of about
64 x 64, in parallel. Why: per pixel there are two slices, a variable-length copy and index maths, on one thread, and a
90 degree turn reads one pixel per source row, which misses the cache. `Rotate16` also copies the result once more.
Gain: **0.1 to 0.2 s at 24 MP and 0.3 to 0.6 s at 60 MP**, for turned files only. Identical: yes, it only moves data. Risk: low.
Test: all eight orientations, odd sizes, one-pixel sizes. Safe spans with `MemoryMarshal.Cast` should be enough.
Measured: 193 to 14 ms at 24 MP (90 degrees, 8 bits), with safe spans. In whole conversions the present turn took 250 to
309 ms, more than estimated.

**B2. RGB to RGBX by byte shuffle (`SkiaBitmapFactory.cs:30-80`, `SkiaImageReader.cs:43-50`).**
Change: `Vector128.Shuffle` over 12 to 16 bytes, or 4-byte reads and writes, in parallel by rows. Gain: **20 to 30 ms** per
encode, about 2%. Identical: yes. Risk: low; the last pixels must not read past the source. Measured: 23 ms.

**B3. Bounds checks elsewhere.** Not proposed. See section 3.

### 2c. Shared memory and fewer copies

**C1. Cheap temporary PNG for AVIF (`AvifImageEncoder.cs:42`).**
Change: write the PNG with zlib level 0 or 1 through `SKPngEncoderOptions`, or write a small uncompressed PNG directly. Why:
the file is read once and deleted, yet Skia compresses 96 MB on one thread. Gain: **1 to 2 s**, more at 16 bits, by the usual
speed of zlib at its default level (30 to 80 MB/s). The share of the whole conversion is unknown, because `avifenc` itself
may take much longer. Identical: the pixels are, so the AVIF should be; compare the files. Risk: low. The temporary
file grows, to about 72 MB at 24 MP and 144 MB at 16 bits. This needs no pipe.
Measured: 1.6 s at 8 bits and 2.6 s at 16. **Level 1 with one filter beats level 0**, and its file grows by a fifth only.

**C2. The same for HEIC input.** `heif-dec` has `--png-compression-level` (`heif_dec.cc:136`). Level 0 or 1 saves perhaps
0.5 to 1.5 s at 24 MP. Identical: yes. One argument. Check first that the installed `heif-dec` accepts it.
Measured: it does. See section 5; only a small example file was at hand.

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
Measured: with C4, 34 to 40% of the filter at 24 MP and 28 to 45% at 61.6 MP, more than estimated. It needs one more
plane: 4 B/px, 96 MB at 24 MP. **Built without that plane:** see section 5d.

**C4. Wider strips in `Box`.** (Built, see section 5d.) `Strip` is 64 columns, so each strip steps through memory by a full row. Try 128, 256 and 512.
Gain: 0 to 20% of the column pass. Identical: yes. It is a change of one constant, so test it before C3.
Measured: **more: 40% of the column pass** at 24 MP and 34% at 61.6 MP with 512 columns.

**C5. Uninitialised arrays.** `GC.AllocateUninitializedArray` at `Luma.cs:22-24, 51, 89`, `SharpenStep.cs:70`,
`ChannelCurveStep.cs:65`, `CropStep.cs:124, 155`, `DehazeStep.cs:85`, `SkiaImageReader.cs:39` and `LibRawImageDecoder.cs:154`.
Not at `GaussianBlur.cs:63`, which adds to its result. Gain: 5 to 30 ms per file, since the clearing runs on one thread.
Part of it is page faults, which stay. Identical: yes, if every element really is written; check the rotated crop. Risk: low.
Measured: 11 ms for three float planes and an RGB image of 24 MP.

**C6. No copy of the input file for `dcraw_emu` and `heif-dec`.** Both decoders ignore `DecodeContext.SourcePath`. When it is
set, pass that path. Gain: one file copy, 20 to 100 MB, 20 to 200 ms depending on the disk and the virus scanner. Identical:
yes. Risk: low. Keep the copy for streams, and check paths with unusual characters. Measured: 20 ms for 41 MB.

**C7. Pipes instead of temporary files.** Possible for `cjpegli` and `cjxl` both ways, for `avifenc` input and `dcraw_emu` output.
Gain: unclear. Windows keeps small temporary files in its cache, so the time saved may be only the virus scan, 10 to
100 ms. Pipes move data in small blocks and can be slower. The real benefits are no files left after a crash and less
disk wear. Risk: medium. Input, output and error text must be handled at the same time or the process hangs. A named
shared-memory section is not possible: none of the tools accepts one. Identical: yes.

**C8. Fewer output copies.** Let the TIFF encoder write into one array of the exact size (saves 3 or 6 B/px), and let encoders write to a
stream. Gain: about 10 to 40 ms, and a lower peak. Identical: yes. A stream overload changes a public interface.
Measured, one array only: 9 ms at 8 bits, 32 ms at 16.

**C9. `SkiaImageReader` straight to RGBA.** Decode into the RGBA bitmap and skip the canvas pass: 4 B/px and one pass less.
Identical for opaque images. Half-transparent images can differ by rounding, so keep the present path for them.
Measured: **far more than the small gain expected:** 315 to 131 ms with the shuffle of B2, because the present
canvas pass and pixel loop take longer than the JPEG decoder itself (120 ms).

**C10. Upstream copies.** Crop as a view or in parallel (measured: parallel gains only 8 ms; skipping a crop to the whole image
saves all 45); quantise per tile, so the 12 B/px linear image is not needed; quantise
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
- **Look tables and tone curves.** Too small to matter for one image. (Measured: true of the tables, but not of finding them. With
  1031 installed look files, `CreativeLook.FromXmp` takes about 50 ms for every file; see section 4.)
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

## 4. Final ranking

This replaces the provisional ranking. The rule is that of section 5: identical output, and at least 5% of a whole conversion
it applies to, or at least 20 ms with very little code. Times are medians at 24 MP and 8 bits unless stated. "Share" is the
saving divided by the measured time of a whole conversion in one warm process, or by a sum of measured parts where marked *.

| Rank | Item | Now, ms | Prototype, ms | Saving | Share | Verdict |
|---|---|---:|---:|---:|---|---|
| 1 | C1 temporary PNG for AVIF: level 1, `Sub` filter | 4583 | 3001 | 1.58 s | 30% of an AVIF conversion* | **build** |
| 2 | C9 + B2 read JPEG and others into RGBA | 315 | 131 | 185 ms | 31% of JPEG to JPEG* | **build** (opaque images) |
| 3 | B1 blocked parallel turn, 90 degrees | 193 | 14 | 180 ms | 15% plain, 11% develop, turned files | **build** |
| 4 | C4 + C3 guided filter, both filters below | 664 | 426 | 237 ms | 12% develop* | **build**, C4 first |
| 5 | A3 white-balance gains | 227 | 44 | 182 ms | 8%* of a develop conversion with a changed white balance | **build** |
| 6 | C2 (and C6) arguments for `heif-dec` | about 615 | about 315 | 0.3 s on the example | not known | **build** |
| 7 | B2, C8 small copies in the encoders | 41; 44 (TIFF, 16 bits) | 17; 12 | 23 ms; 32 ms | 2.3% to JPEG; 3.3% to 16-bit TIFF | **build**, little code |
| U1 | A2 8-bit quantise by table | 110 | 20 | 90 ms | 10% plain, 4% develop | **offer upstream** |
| U2 | A8 linearise and demosaic, Bayer | 224 | 58 | 167 ms | 14% plain | **offer upstream** |
| U3 | C10 no copy for a crop to the whole image | 45 | not built | 45 ms | 5% plain | **offer upstream** |
| - | A1 parallel 16-bit quantise | 1354 | 112 | 1.24 s | - | done in dngSharp 0.2.3 |
| - | A4 four rows at a time | 426 | 400 | 27 ms on top of C3 + C4 | 1.3%* | drop: too much code for it |
| - | C5 uninitialised arrays | 41 | 30 | 11 ms | about 1% | drop |
| - | C8 at 8 bits | 16 | 7 | 9 ms | 1% | drop alone; comes with 16 bits |
| - | C10 crop in parallel | 45 | 38 | 8 ms | 1% | drop |
| - | C7 pipes | - | - | a tool starts in 19 ms | - | drop: under the 50 ms of section 5 |

- **C1:** 16 bits: 7.65 to 5.03 s. The share adds 0.77 s for the rest of a plain conversion.
- **C3 + C4:** the sum of the filter for colour noise (453 to 299 ms) and the one for local Highlights and Shadows (210 to
  127), timed apart from the steps. C4 alone saves 82 ms by changing one constant from 64 to 512.
- **C6:** the copy of a 41 MB input takes 20 ms, just at the limit. Do it with C2 or not at all.
- **C7:** decided on a stand-in: the time to start `avifenc --version`, not the gap between a written file and a working tool.
- **U3:** not a prototype: the saving is the whole time of the present copy, which would not be made.
- **Found on the way, no prototype:** `CreativeLook.FromXmp` searches the installed look files again for every file: about
  50 ms, 2.5% of a develop conversion. Keeping the table found would save it for all but the first file of a batch.
- **No verdict, not measured:** A5 (apart from the loops inside C3), A6, A7, and the 8-bit quantise on the GPU (C10), which A2
  makes less useful.

## 5. Measurements

### 5a. The plan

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

### 5b. How it was measured

- Mige at `b629aa3` with dngSharp 0.2.3, Release build, i7-10700F, RTX 3060, Windows 11, .NET 10.0.16, on 2026-12-27.
- A scratch program outside the repository (`<scratch>`) referenced the projects and took the assembly name `Mige.Tests`,
  so it could call internal code. For each candidate it held a copy with the change. For another round it needs: a timer around
  `DngRenderer.Prepare` with its `onStep` callback, an `IRawDecoder` that times the one it wraps, a stream that times its
  reads, and a comparison that runs old and new in turn.
- One process at a time. One or two untimed rounds, then old and new in turn. Tables give the median and the range in
  brackets, in ms. 3 runs for long series and large files, 5 or 7 for the others.
- Some series first ran while another program was busy. They were run again on a quiet PC, and only those results are used.
  From then on a round was to be repeated if other programs used more than two cores; the M6 series had no such check.
- Files: `IMG_0908-HDR` (24 MP, float, three planes, JPEG XL), `IMG_9235-HDR-Pano` (61.6 MP, the same kind),
  `IMG_0767-Enhanced-NR` (24 MP, Bayer, lossless JPEG, turned by 90 degrees) and the DNG SDK sample
  `03_jxl_bayer_raw_integer` (60 MP, Bayer, JPEG XL).
- **Not run:** M0. It was to settle the claims on bounds checks and FMA, and neither is proposed. C5 got a small run of its own
  instead of a comparison in M1. `ScaleStage3` was not timed apart from the plan.

### 5c. M1: how `Prepare` divides

| Part, ms | `IMG_0908`, 24 MP | `IMG_9235`, 61.6 MP | `IMG_0767`, 24 MP Bayer | sample 03, 60 MP Bayer |
|---|---:|---:|---:|---:|
| Before the first tile (reading the file is about a third to a half) | 22 | 45 | 14 | 14 |
| First to last tile, decoded in parallel | 266 | 470 | 150 (105-255) | 383 |
| After the last tile | 1 | 1 | 1 | 386 |
| Transparency mask | 42 | 94 | 0 | 0 |
| Linearise | 102 | 268 | 51 | 123 |
| Demosaic | 0 | 0 | 264 | 700 |
| Opcode list 3, with the crop to the active area | 0 | 0 | 60 | 1748 |
| Crop to the default area | 59 | 185 | 70 | 167 |
| **Total** | **504 (475-539)** | **1050 (1005-1079)** | **600 (534-766)** | **3483 (3431-3521)** |
| Linearise and demosaic, share | 20% | 25% | 52% | 24% |

- While tiles are decoded, the codec is busy for 66 to 89% of the thread time. The rest is the predictor, the change from
  interleaved to planar, clearing, and threads that wait. How it divides is not known.
- **For the two merged photos the default crop is the whole image, so its copy is wasted.**
- `IMG_0767` has no opcodes; its 60 ms are the crop to the active area, a second copy of the image.
- Sample 03 spends half its time on one opcode, and 386 ms after the last tile, where dngSharp undoes row and column
  interleaving on one thread. Section 1 lists the second but missed the opcodes. They were not looked into: no real photo of
  the four has any.

Phases of a conversion to TIFF, rendered on the GPU, in one warm process:

| Phase, ms | `IMG_0908` plain | `IMG_0908` develop | `IMG_9235` plain | `IMG_9235` develop | `IMG_0767` plain | `IMG_0767` develop |
|---|---:|---:|---:|---:|---:|---:|
| Prepare, read settings | 506 | 477 | 1022 | 977 | 524 | 500 |
| Plan, with Stage 3 edits | 0 | 189 | 0 | 76 | 0 | 88 |
| Render and quantise | 269 | 445 | 917 | 1014 | 296 | 306 |
| Turn | - | - | - | - | 300 | 250 |
| Crop | - | 13 | - | 29 | - | - |
| Colour noise reduction | - | 569 | - | 1296 | - | - |
| Local Highlights and Shadows | - | 288 | - | - | - | 287 |
| Sharpening | - | 93 | - | 280 | - | 109 |
| Encode and write | 90 | 94 | 234 | 222 | 85 | 86 |
| **Sum** | **867** | **2215** | **2153** | **3934** | **1235** | **1621** |

Whole conversions of `IMG_0908` through `ImageConverter`, 5 runs: plain to TIFF 915 (836-968), to JPEG 1022 (955-1119), to 16-bit
TIFF 975 (872-1140); develop to TIFF 2037 (1980-2229), to JPEG 2532 (2326-2690); with every slider of
`docs/16-bit-output-2026-12.md` 2942 (2695-3026). A single conversion in a new process takes longer: it also starts the GPU and
compiles the code. No file of the four has a changed white balance.

### 5d. M2: `Box`, one plane, radius 30

| Threads | Rows, 24 MP | Columns, strip 64 | Columns, strip 256 | Rows, 61.6 MP | Columns, strip 64 | Columns, strip 256 |
|---:|---:|---:|---:|---:|---:|---:|
| 1 | 166.0 | 51.5 | 34.5 | 428.3 | 133.2 | 88.7 |
| 4 | 42.0 | 28.1 | 20.0 | 107.7 | 69.0 | 50.3 |
| 8 | 21.5 | 22.3 | 17.0 | 54.5 | 55.4 | 43.7 |
| 16 | 13.3 | 22.6 | 15.1 | 34.3 | 58.1 | 46.5 |

With 16 threads and strips of 128, 512 and 1024 the columns take 19.0, 13.5 and 12.8 ms at 24 MP, and 55.9, 38.5 and 38.6 ms
at 61.6 MP. Eight threads are 7.7 times as fast as one on the rows and 2.3 times on the columns. So the plan's choice, C3 or
A4, has no single answer: rows are limited by the CPU, columns by memory. Both were built.

The whole filter, with `C4` at 512 columns. The prototype of C3 merges the passes and uses vectors for its loops:

| Variant | Two inputs, 24 MP | Own guide, 24 MP | Two inputs, 61.6 MP | Own guide, 61.6 MP |
|---|---:|---:|---:|---:|
| Present | 453 (445-467) | 210 (196-235) | 1171 (1160-1180) | 581 (554-585) |
| A4 alone | 444 (441-470) | - | 1184 (1145-1188) | - |
| C4 | 390 (385-417) | 192 (182-206) | 1064 (1038-1184) | 503 (493-514) |
| C4 + C3 | 299 (293-317) | 127 (118-140) | 848 (841-856) | 321 (319-328) |
| C4 + C3 + A4 | 279 (273-285) | 121 (109-137) | 789 (777-854) | 300 (293-304) |

"Two inputs" is colour noise reduction, "own guide" local Highlights and Shadows (its radius; an epsilon of 0.01). The two C3
variants for "own guide" also save the caller's copy of the input.

**Built since (#15).** Both filters together, old and new in turn, 5 runs, median (range) in ms. Unlike above, the times
include the copies of the inputs and fresh planes, so compare only within this table:

| Size | Before | C4 | C4 + C3 |
|---|---:|---:|---:|
| 1500 x 1000 | 39.1 (38.0-40.2) | 38.0 (36.2-39.0) | 30.9 (28.4-31.4) |
| 24 MP | 744 (738-771) | 671 (653-690) | 457 (444-460) |
| 61.6 MP | 1844 (1841-1859) | 1759 (1753-1770) | 1259 (1211-1266) |

- **C4:** a fixed 512 columns was best at 24 MP and above, but 10% slower at 1500 px and 20% at 750 px, where it leaves too
  few strips for the threads. The strip is now width / threads, from 64 to 512.
- **C3 needs no extra plane after all:** the result for each colour plane takes the place of its input, so five planes are
  in use beside the guide and the inputs, as before, and four for "own guide".
- The two running sums of a row pass share one `Vector128<double>`: 5% at 24 MP, more on small images.
- **First use:** without `AggressiveOptimization` the new row kernels ran unoptimised at first, and a single conversion
  gained nothing. With it, the first call in a process takes 476 ms instead of 787.
- **Whole conversions**, new process each: `IMG_0908` with `--xmp-develop` to TIFF, 5 runs, 3.97 (3.58-4.19) to 3.41
  (3.11-3.76) s, peak 2.9 GB of private bytes both; with Clarity, Texture, Dehaze and luminance noise reduction as well, 5.76
  (5.62-5.98) to 5.17 (4.93-5.34) s, peak 5.0 and 5.3 GB. A batch of 30 files, two at once, 3 runs: 58.0 (57.5-59.0) to 53.1
  (51.7-53.8) s, peak 13.4 (13.3-13.7) and 11.4 (10.6-12.6) GB. The outputs are equal.

### 5e. M3, M4, M5 and dngSharp's loops

| Loop | Size | Present | Prototype |
|---|---|---:|---:|
| 8-bit quantise: power, table | 24 MP | 110 (110-122) | 20 (20-22) |
| | 61.6 MP | 452 (450-464) | 56 (56-58) |
| 16-bit quantise: one thread, 0.2.3 | 24 MP | 1354 (1352-1362) | 112 (112-120) |
| | 61.6 MP | 6137 (6119-6171) | 455 (448-462) |
| Turn by 90 degrees, 8 bits | 24 MP | 193 (189-201) | 14 (13-15) |
| | 60 MP | 503 (503-516) | 30 (30-33) |
| Turn by 90 degrees, 16 bits | 24 MP | 248 (233-260) | 22 (22-23) |
| | 60 MP | 637 (613-637) | 52 (51-52) |
| Turn by 180 degrees, 8 bits | 24 MP | 110 (104-111) | 12 (10-12) |
| | 60 MP | 264 (262-269) | 25 (25-25) |
| Turn by 180 degrees, 16 bits | 24 MP | 146 (132-153) | 19 (19-21) |
| | 60 MP | 367 (341-368) | 48 (47-49) |
| White-balance gains | 24 MP | 227 (223-270) | 44 (44-46) |
| | 61.6 MP | 576 (574-589) | 115 (114-119) |
| Linearise, three float planes | 24 MP | 81 (81-139) | 45 (44-46) |
| | 61.6 MP | 201 (199-203) | 116 (114-116) |
| Linearise, Bayer, 16 bits | 24 MP | 55 (54-61) | 15 (14-53) |
| | 60 MP | 100 (95-104) | 41 (40-43) |
| Demosaic | 24 MP | 169 (167-182) | 43 (42-44) |
| | 60 MP | 625 (621-638) | 127 (124-129) |
| Crop, the prototype in parallel | 24 MP | 45 (45-46) | 38 (38-39) |
| | 61.6 MP | 115 (114-116) | 97 (95-97) |

The time of the power depends on the image: dark samples take the straight part of the sRGB curve and need none.

### 5f. M6: AVIF, `IMG_0908`, 3 runs, quality 90

| Temporary PNG | Depth | Encode the PNG | `avifenc` | Together | PNG |
|---|---|---:|---:|---:|---:|
| Present: level 6, all filters | 8 | 2096 (2094-2157) | 2480 (2260-2485) | 4583 (4426-4591) | 11.7 MB |
| Level 1, all filters | 8 | 798 (798-831) | 2607 (2596-2627) | 3437 (3398-3443) | 13.9 MB |
| **Level 1, `Sub` only** | 8 | 383 (381-398) | 2615 (2595-2635) | **3001 (2998-3023)** | 14.0 MB |
| Level 0, no filter | 8 | 582 (578-588) | 2579 (2569-2582) | 3225 (3218-3238) | 72.1 MB |
| Present | 16 | 3851 (3845-3873) | 3748 (3732-3760) | 7649 (7614-7659) | 41.8 MB |
| Level 1, all filters | 16 | 1906 (1895-1940) | 3906 (3899-3929) | 5844 (5826-5900) | 44.1 MB |
| **Level 1, `Sub` only** | 16 | 1035 (1020-1148) | 3965 (3960-3968) | **5034 (5017-5139)** | 44.1 MB |
| Level 0, no filter | 16 | 1185 (1183-1186) | 3778 (3764-3790) | 5080 (5061-5090) | 144.2 MB |

"Together" includes writing the PNG. The best filter was found on one image only. All 12 AVIF files of each depth are equal.

**C2.** `heif-dec` accepts `--png-compression-level`. On libheif's example file (two images of 1280 x 854), 4 runs of the whole
tool took 561 to 656 ms by default, 307 to 407 at level 1 and 208 to 328 at level 0; the pixels are equal. No photo from a
phone was at hand, so the gain at 12 or 24 MP is not known.

### 5g. M7: Skia, TIFF and files, 24 MP

| | Present | Prototype |
|---|---:|---:|
| RGB to RGBX, 8 bits | 41 (41-46) | 17 (17-20) |
| RGB to RGBX, 16 bits | 60 (59-61) | 35 (34-37) |
| TIFF, 8 bits, one array | 16 (16-16) | 7 (7-7) |
| TIFF, 16 bits, one array | 44 (43-50) | 12 (12-12) |
| `SkiaImageReader` on a JPEG | 315 (311-317) | 131 (129-131) |
| Three float planes and an RGB image, cleared or not | 41 (40-42) | 30 (29-36) |

Skia's JPEG decoder alone takes 120 ms, the JPEG encoder with its conversion 273. Copying a 41 MB input takes 20 (20-23) ms,
`avifenc --version` 19 (17-19). The plan of a develop render takes 57 ms for `IMG_0767` and 53 for `IMG_9235`, of which
`CreativeLook.FromXmp` 51 and 54; without look directories it takes under 1 ms.

### 5h. Is the output the same?

Every comparison passed. Besides the image of each timed run:

- **8-bit quantise:** all 2^32 float values, against dngSharp's own method: the 1,065,353,217 in 0..1, and everything above,
  negative, infinite and NaN. Only for the sRGB output, not the linear one of HDR profiles.
- **Turn:** all eight orientations, eight sizes from 1 x 1 to 200 x 33, both depths.
- **Guided filter:** 11 sizes from 1 x 1, six radii from 1 to 600, two epsilons, with values negative, above 1, denormal and
  NaN. A NaN had to be a NaN, not the same one.
- **Gains:** three and four planes, sizes from 1 x 1, with NaN and infinity. **Demosaic:** four patterns, sizes from 2 x 2, four
  origins. **Linearise:** the four files only; no linearisation table or per-row deltas.
- **RGBX, TIFF:** small sizes and the whole image. **JPEG reader:** one opaque JPEG with no orientation.

### 5i. Whole conversions with the changes built in

Measured 2026-12-28 with the Release command line, the state before the changes (`1b42d26`) against the one with all of
them (`2300a55`). Single files: 5 alternating runs, median (range), seconds. Batch: 3 alternating runs. All files of a
case are equal by SHA-256, and so are the notes.

| Case | Before | After | Change |
|---|---|---|---|
| JPEG to JPEG | 1.40 (1.16-1.53) | 1.12 (0.97-1.35) | -20% |
| DNG without edits to JPEG | 2.33 (2.27-2.67) | 2.41 (2.23-2.61) | none measurable |
| `--xmp-develop` to JPEG | 3.95 (3.65-4.31) | 3.78 (3.59-3.86) | -4%, ranges overlap |
| the same, turned photo | 3.75 (3.54-4.30) | 3.18 (3.11-3.65) | -15% |
| turned, `--set Temperature=4500` | 4.42 (4.11-4.51) | 3.46 (3.18-3.74) | -22% |
| `--xmp-develop` to TIFF, 16 bits | 4.28 (4.02-4.41) | 3.95 (3.54-4.08) | -8% |
| `--xmp-develop` to AVIF, 8 bits | 9.82 (9.48-11.01) | 7.98 (7.44-8.28) | -19% |
| `--xmp-develop` to AVIF, 16 bits | 14.10 (13.20-14.43) | 12.10 (11.28-12.44) | -14% |
| Batch of 30 files with `--xmp-develop`, two at once | 59.0 (58.8-61.3) | 51.0 (50.1-52.0) | -14% |

An unturned photo without edits uses none of the changed steps, except the copy before the JPEG encoder.

## 6. Problems seen while reading

These are not performance items, and none was reproduced.

- **A tool could hang the conversion** (confirmed and fixed in `621777c`). All five wrappers read the error text to its end before they read the normal output. A tool
  that writes more than the pipe holds to its normal output would wait forever, and so would Mige. See `AvifImageEncoder.cs:77-78`,
  `HeifImageDecoder.cs:107-108`, `JpegliImageEncoder.cs:75-76`, `JpegXlImageEncoder.cs:86-87` and `LibRawImageDecoder.cs:115-116`.
  The tools write little there today, so it is a risk, not a known failure. Pipes (C7) would make it real.
- **Photos may come out sideways** (confirmed for JPEG and WebP and fixed in `763caad`). `SkiaImageReader.cs:22` uses `SKBitmap.Decode`, which as far as I know ignores the EXIF orientation,
  and the encoders write no metadata. A turned phone JPEG would lose its orientation. Test with one such file.
- **`DngDevelop.Rotate16` passes 6 bytes per pixel** to a method with `int` sizes, so it fails above about 357 MP.

## 7. What is still not known

- How the time inside `ReadStage1` divides between the codec's neighbours: predictor, planar copy, clearing and waiting.
- Which opcode takes 1.7 s in sample 03, and whether real photos have such lists.
- The gain of C2 on a phone photo, and of C9 on WebP, PNG and images with an orientation or transparency.
- What A5, A6 and A7 would gain.
- Whether the JIT removes any bounds checks in these loops (M0). It decides nothing now.
