# 16-bit output, measured (December 2026)

Task 9 of `docs/superpowers/plans/2026-12-27-16-bit-output.md`, steps a to f, run on 2026-12-27. **Every step passed.**
8-bit files are byte-identical to those before the 16-bit work, 16-bit renders on the GPU and the CPU agree within 1
code of 65535 before the post steps, and 8-bit conversions are not slower. Step g (a batch of 61.6 MP files) was run
later, on 2026-12-30, at 8 bits; see `docs/batch-performance-2026-12.md`.

## Method

- i7-10700F (16 threads), 48 GB RAM, RTX 3060 12 GB, Windows 11; desktop programs stayed open. Release builds.
- "Before" is `2e2ec24` with dngSharp 0.2.2. "After" is `ea6f2c5` with 0.2.3, whose production code is that of `970186d`.
- One conversion process at a time. Timed runs come after an untimed one and alternate; tables give the median with the
  range in brackets. The CPU batches ran after the GPU ones, without an untimed run of their own. Wall time includes process start. Memory is the peak of the mige process, as Windows counts it.
- "Develop options" are the `--set` list of step b in the plan: every post step but the channel curves, with a crop.
- After each step the System log was checked for hardware errors, bugchecks and unexpected restarts: none.

## Results

| Step | Result | Limit | |
|---|---|---|---|
| a. Test gate | 1716 passed, 0 failed, 0 skipped; Release speed tests passed (M9 post steps 2.415 s) | 0 skipped; 4 s | pass |
| b. 8-bit TIFFs, before against after | 72 conversions, all 36 pairs byte-identical | identical | pass |
| c. 16-bit against 8-bit, CPU, plain | at most 1 code of 255 | 1 | pass |
| c. 16-bit, GPU against CPU, plain | at most 1 code of 65535 | 16 | pass |
| d. 8-bit speed | 5.21 s against 5.34 s before | 5% slower | pass |
| e. 16-bit batch on the GPU, 1 and 2 at once | equal hashes in all 7 runs | equal | pass |
| f. Two encoder processes at once | AVIF 12 bits, JPEG XL 16 bits, all 8 files | 12 and 16 | pass |

## Which samples the GPU takes

**All 31, plain, and the five of step b with the develop options; none declined.** `mige benchmark` cannot be limited to
one format, so a scratch program called the code behind its second table (`RenderBenchmark.Measure`) on each sample at
16 bits, without the conversions and with one warm-up render. That code calls the backend directly and gives a time only
if the GPU did every render itself. `14_hdr_sdr_profiles` is taken because the profile it renders with is not its HDR one.
The GPU conversions of steps b and c also gave no fallback note.

## 16-bit against 8-bit, on the CPU

The 16-bit files are reduced with `round(v / 257)`. Plain, 30 of the 31 samples are then equal to the 8-bit file in every
sample; in `02_jxl_linear_raw_float` 0.0085% differ, by 1. The plan expected about 0.2% from rounding twice, but this
reduction rounds at the same limits as the 8-bit quantise (257 is odd), so it adds no difference. The 16-bit files are not
padded 8-bit ones: in `04_PGTM2_per_profile`, 99.9% of the values are not a multiple of 257.

With the develop options, in codes of 255. There is no limit: the 8-bit chain rounds after every step.

| Sample | Mean | P99 | Maximum |
|---|---:|---:|---:|
| `01_jxl_linear_raw_integer` | 1.07 | 5 | 15 |
| `03_jxl_bayer_raw_integer` | 1.06 | 5 | 16 |
| `04_PGTM2_per_profile` | 0.37 | 1 | 3 |
| `12_ImageStats_WeightedAverage` | 1.03 | 5 | 15 |
| `16_synthetic_rgbtables_background` | 0.41 | 2 | 4 |

## 16-bit, GPU against CPU

Plain, all 31 samples: maximum 1 code of 65535, P99 0, mean at most 0.0031; five are equal in every sample (09, 10, 11,
14 and 19). With the develop options, in codes of 65535:

| Sample | Mean | P99 | Maximum |
|---|---:|---:|---:|
| `01_jxl_linear_raw_integer` | 0.080 | 2 | 18 |
| `03_jxl_bayer_raw_integer` | 0.064 | 2 | 18 |
| `04_PGTM2_per_profile` | 0.002 | 0 | 4 |
| `12_ImageStats_WeightedAverage` | 0.031 | 1 | 15 |
| `16_synthetic_rgbtables_background` | 0.015 | 1 | 4 |

On the eight photos of the batch below, with their own Camera Raw settings: mean at most 0.27, P99 at most 3, maximum 59
(0.23 of an 8-bit code).

## Speed

8 bits, `IMG_0908-HDR.dng` (24 MP), develop options, `--gpu cuda`, to TIFF, 5 runs each:

| | Time, s |
|---|---:|
| Before | 5.34 (4.93-5.68) |
| After | 5.21 (4.80-5.80) |

The ranges overlap and are wider than the difference, so this shows no slowdown, not a gain. All files are identical. An
earlier comparison of the M9 post steps alone agrees (24 MP, medians of three interleaved runs): 2.63, 2.68 and 2.47 s
before, 2.61, 2.44 and 2.88 s with the 16-bit code on dngSharp 0.2.2.

16 bits, the same file and options, one run of `mige benchmark --bit-depth 16 --gpu cuda`:

| Colour render (median of 3) | CPU | GPU | Speed-up |
|---|---:|---:|---:|
| `IMG_0908-HDR.dng` | 1.40 s | 0.476 s | 2.9x |

| Whole conversion, rendered on the GPU | TIFF | PNG | JPEG XL | AVIF |
|---|---:|---:|---:|---:|
| Bits | 16 | 16 | 16 | 12 |
| Time, s (one each) | 3.11 | 7.35 | 5.96 | 9.43 |

## Batch at 16 bits

Eight files of 24 MP with `--xmp-develop`, to TIFF: two Bayer (`IMG_0767-Enhanced-NR`, `IMG_0815-Enhanced-NR`) and six
linear (`IMG_0908-HDR`, `IMG_0956-HDR`, `IMG_1403-HDR`, `IMG_1489-HDR`, `IMG_8143-HDR`, `IMG_8500-HDR`). The GPU takes all.

| | Runs | Time, s | Peak private, GB | Peak working set, GB | Lowest free, GB |
|---|---:|---:|---:|---:|---:|
| GPU, 1 at once | 3 | 20.3 (18.6-23.9) | 8.6 (8.6-8.6) | 7.8 (7.8-7.8) | 24.1 |
| GPU, 2 at once | 3 | 17.1 (15.8-17.1) | 8.5 (8.1-9.2) | 7.8 (7.4-8.8) | 25.0 |
| CPU, 1 at once | 1 | 54.2 | 7.7 | 7.6 | 23.5 |
| CPU, 2 at once | 3 | 30.2 (25.5-38.1) | 7.4 (6.9-11.3) | 7.3 (6.8-11.2) | 21.5 |

- **Two at once on the CPU had the highest peak, 11.3 GB, but only in one of three runs.** The other two stayed below the
  GPU batches. With this spread, three runs do not show what it needs at most.
- `--jobs 1` did not lower the peak on the GPU with these files. It was lower with 61.6 MP files at 8 bits (20.4
  against 23.7 GB, medians of three runs, `docs/batch-performance-2026-12.md`).
- The GPU files are the same at 1 and 2 at once, and the CPU files too. CPU and GPU files differ, as above.

## External encoders at 16 bits

Four of these files (`IMG_0767`, `IMG_0908`, `IMG_1403`, `IMG_8143`) with `--jobs 2`; the process list showed two
encoders at the same time in both batches. The depth is read from the file headers (`av1C` and `pixi`; the JPEG XL image
metadata).

| | Time, s | Depth | Peak private of mige, GB (without the encoders) |
|---|---:|---|---:|
| AVIF | 32.9 | 12 bits, all 4 | 9.0 |
| JPEG XL | 20.3 | 16 bits, all 4 | 8.5 |

An earlier check, on `01_jxl_linear_raw_integer` (60 MP, commit `61c5921`, Debug build): by their headers the PNG, TIFF
and JPEG XL are 16-bit and the AVIF 12-bit, and the PNG reduced to 8 bits is within 1 code of the 8-bit GPU render on the
30 rows compared.

## Not measured

- Batches of 61.6 MP files (step g) at 16 bits. At 8 bits step g was run on 2026-12-30: 49.5 s and 23.7 GB with two at
  once, 60.9 s and 20.4 GB with one (`docs/batch-performance-2026-12.md`).
- What the parallel 16-bit quantise of dngSharp 0.2.3 saves: 0.2.2 was not timed at 16 bits.
- A whole 16-bit conversion of one file rendered on the CPU; the memory of the encoder processes.
- The pixels of the PNG, AVIF and JPEG XL files of steps d and f: only the depth of the AVIF and JPEG XL files was read.
