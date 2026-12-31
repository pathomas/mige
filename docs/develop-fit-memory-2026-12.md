# DevelopFit memory analysis (M11, DngSharp.Dng.Sdk 0.2.2)

Analysis only: nothing in `H:\git\mige` or `H:\git\dngSharp` was changed. All measurements were taken on this
machine (16 logical CPUs, 48 GB RAM, RTX 3060 12 GB) with the frozen build `scratchpad\m11c5bin` and a probe that
links the same DLLs.

## Summary

1. **Proxy 4 mostly isn't used: most cases are held at full size.** The fit holds a case at full size
   whenever its proxy render is more than 1.0 mean ΔE from the downscaled full render. In the Part B/C runs that
   happened to **25 of 34** cases (m11c-tfit), **39 of 56** (m11c-hfit) and 4 of 7 in my small run. A full-size case
   holds **366 MB**, a proxy **27 MB**. So about 95% of the prepared memory is fallbacks, and that is why the 8 GB
   budget stopped at case 40. The main reason a proxy fails the check is **`SharpenStep`**. Taking it out of the
   proxy-versus-full comparison lowers the proxy error by 35 to 55%; the base render alone is usually under 0.6 ΔE.
2. **The process uses far more memory than the prepared data, and the difference is GC garbage, not native
   memory.** In a 7-case fit (about 1.55 GB live) private bytes peaked at **12.2 GB** (GPU or CPU, same figure).
   `DOTNET_GCConserveMemory=7` cut the peak to **5.2 GB** with the same results and +1% time. A compacting
   aggressive GC brings private bytes down to the live heap. Each full-size render allocates **about 2.1 GB** of
   short-lived arrays: about 1.8 GB in Mige's post steps and 0.34 GB in dngSharp's CPU render.
3. **The budget estimate counts Stage 3 only.** It leaves out the transparency mask and the held reference, so it
   is 25% low for a full-size case and 37% low for a proxy. It also says nothing about the GC overhead above.

## 1. What one prepared negative holds

Measured by reflection over the object graph: every array reachable from each `PreparedNegative` field is counted
once, with its length × element size. Shared objects are counted only against the full negative. All the files
measured are 24 MP (6000×4000), which is typical of the set. The HDR merges carry an 8-bit transparency mask; the
Enhanced-NR files do not.

| Buffer | Full size (proxy 1) | Proxy ×4 | Theoretical minimum at ×4 | Notes |
|---|---:|---:|---:|---|
| `Stage3` (linear camera RGB, Float32, planar) | **274.7 MB** | **17.2 MB** | 17.2 MB (W/4·H/4·3·4 B) | Already a cropped copy; no ActiveArea/raw buffers survive `Prepare` |
| `Mask` (transparency, UInt8 in the file) | 22.9 MB | **5.7 MB** | 1.4 MB as UInt8 / 2.9 MB as UInt16 | `ProxyNegative.BoxAverage` widens it to Float32, so only a 4× reduction |
| `SemanticMasks` | 0 | 0 | — | None in the files measured; when present they are resampled to the proxy frame |
| `Profile` (matrices, HueSat/look tables, tone curve) | 0.08 MB | shared | — | Negligible |
| `Xmp` packet | 0.012 MB | shared | — | Negligible |
| `Shared` (DngShared) | ~0 | shared | — | Negligible |
| **Negative total** | **297.6 MB** (274.8 MB without a mask) | **22.9 MB** (17.2 MB without a mask) | 18.6–20.1 MB | |
| Held reference (`DecodedImage` RGB8) | **68 MB** (64–69 MB) | **4.3 MB** | 4.3 MB | Only the proxy-size reference is kept for a proxy; a fallback keeps the full JPEG decoded |
| **Held per case** | **≈366 MB** | **≈27.2 MB** | ≈23–24 MB | |

Other observations:

- The proxy does **not** keep the full negative alive. The walk found only the tiny `Profile`, `Shared`, `Xmp` and
  `SemanticMasks` objects shared between them.
- After `Prepare` the retained heap is +277 to +348 MB, against 275 to 298 MB walked. The difference, at most about
  50 MB, is ArrayPool-retained buffers and other small objects.
- `Prepare` allocates about **0.9–1.0 GB** of transient memory per 24 MP file and takes 0.4–0.9 s.
- The settings and plan objects are small: `Plan` allocates 15 MB of transient memory per render.

Files: IMG_0914-HDR, IMG_1471-HDR, IMG_8251-HDR, IMG_0931-HDR-Enhanced-SR and IMG_0767-Enhanced-NR. The figures
are in `graph1.txt` and `graph2.txt`. The Enhanced-SR file's reference JPEG is 7873×11809 (266 MB decoded), while its
Stage 3 is 24 MP.

## 2. The budget estimate and measured reality

The code is in `tools/DevelopFit/Runner.cs`, `PrepareProxies`, lines 498–506:

```csharp
long factor = ReferenceEquals(held.Negative, negative) ? 1 : options.Proxy;
bytes += (long)negative.Stage3.Bounds.W * negative.Stage3.Bounds.H * 3 * sizeof(float) / (factor * factor);
if (bytes > limits.MemoryBudgetBytes) throw new UsageException(...)
```

It counts Stage 3 only, at factor 1 for a fallback. Here is how it compares with what is measured:

| | Estimate | Measured live | Ratio |
|---|---:|---:|---:|
| Proxy case (×4, with a mask) | 17.2 MB | 27.2 MB | 1.58 (−37%) |
| Full-size fallback | 274.7 MB | 366 MB | 1.33 (−25%) |
| Hold test, 10 cases (6 full and 4 proxy) | 1717 MB | 2389 MB heap (it includes the last case's transient full negative, about 370 MB) | ≈1.2–1.4 |
| Hold test, private bytes, default GC | — | **5619 MB** | 3.3× the estimate |
| 7-case fit (4 full, 3 proxy): estimate 1.15 GB, live ≈1.55 GB | — | private peak **12.2 GB** (default GC) / **5.2 GB** (ConserveMemory=7) | 10.6× / 4.5× |

How the observed failure comes about: at a 72% fallback rate the estimate averages 0.72 × 275 + 0.28 × 17 = 203 MB
per case, and 8 GB / 203 MB = **40 cases**. That is exactly where m11b-fit (case 40 of 70) and m11b-fit2 (case 41)
stopped.

## 3. Other resident memory during a fit

- **Reference images.** A proxy holds the 4.3 MB proxy reference, and the full reference is dropped. A fallback
  holds the full 68 MB RGB8 reference. Nothing is kept as Lab or float: `ColorMetrics.Compare` converts per row and
  allocates only about 1–5 MB per call.
- **Render buffers per candidate.** This is the dominant transient, allocated anew for every case of every
  candidate (`alloc.txt`, CPU render of IMG_0914-HDR):

  | Phase | 24 MP full size | Proxy ×4 |
  |---|---:|---:|
  | `DevelopRenderer.Plan` | 15 MB | 15 MB |
  | `DngRenderer.RenderRgb8` (CPU, dngSharp) | 344 MB | 22 MB |
  | `CropStep` | 67 MB | 4 MB |
  | `ColorNoiseStep` | **788 MB** | 49 MB |
  | `LocalToneStep` | **517 MB** | 32 MB |
  | `SharpenStep` | **427 MB** | 27 MB |
  | **Total per render** | **2158 MB** | 154 MB |

  On the GPU path the dngSharp part shrinks to the 69 MB result array, and the post steps (on the CPU) stay the
  same. There is no white-balance Stage 3 copy in these files (`WB copy False`). When a file has white-balance
  gains, `ProfileEdits.ApplyGains` adds a full Stage 3 copy, 275 MB, per render.
  (Since dngSharp 0.2.5 a white balance needs no copy.)
- **Scores.** `scores.csv` and the list of `ImageComparison` objects are negligible.
- **GC heap against native memory.** With an aggressive compacting GC after each case, private bytes equal the live
  heap to within 2–4% (2476 MB private against 2387 MB heap for 10 held cases). So native memory (SkiaSharp, libjxl,
  ILGPU and CUDA host memory) is negligible. Everything above the live heap is committed but free GC memory: the
  gen0 and LOH budgets and free regions left by the 2 GB of garbage per full-size render. LOH fragmentation shown by
  `GCMemoryInfo.FragmentedBytes` is only 50–800 MB. The bulk is free space the default workstation GC keeps
  committed because 48 GB of RAM is available.

  | 10 held cases (`hold`) | Heap | Private | Committed |
  |---|---:|---:|---:|
  | Default (workstation, concurrent) | 2389 MB | 5619 MB | 5498 MB |
  | `DOTNET_GCConserveMemory=7` | 2382 MB | 4750 MB | 3236 MB |
  | `DOTNET_gcServer=1` | 2381 MB | 4780 MB | 3636 MB (peak 5778) |
  | `DOTNET_GCHeapHardLimit=0x700000000` | 2389 MB | 5560 MB | 5454 MB (no effect) |
  | Aggressive compacting GC after each case | 2387 MB | **2476 MB** | 2390 MB |

  The aggressive compacting GC takes 120–240 ms with about 0.5 GB live.

  | 7-case fit (real DevelopFit, `--limit 2`, Contrast2012 group) | Prepare phase peak / mean | Fit phase peak / mean | Mean candidate time |
  |---|---:|---:|---:|
  | GPU, default GC | 4.7 / 3.7 GB | **12.2** / 6.8 GB | 9.6 s |
  | CPU (`--gpu off`), default GC | 4.6 / 3.7 GB | 12.2 / 7.2 GB | 13.6 s |
  | GPU, `DOTNET_GCConserveMemory=7` | **1.9** / 1.6 GB | **5.2** / 3.6 GB | 9.7 s |

  All three runs reached the same fitted value and the same final MeanDeltaE of 4.2148.

## 4. Does proxy 4 reduce every large buffer by 16×?

- **Stage 3:** yes, by 16×. The proxy is built from the prepared Stage 3, and the full negative is released after
  the proxy decision.
- **Transparency mask:** no, only by 4×. It is widened from UInt8 to Float32: 22.9 → 5.7 MB.
- **Reference:** yes, by 16× for proxies (68 → 4.3 MB).
- **Semantic masks:** resampled to the proxy frame (none in the files measured).
- **Raw mosaic and Stage 1/2:** never retained. `Prepare` drops them, and `ImageCrop.Crop` copies the crop.
- **The real exception is the fallback.** About 70–74% of the cases in the Part B/C fits are kept wholly at full
  size: negative and reference, 366 MB each. That is where the memory goes.
- **During preparation** each case also briefly holds the full negative, the full reference, the full render and
  about 1 GB of `Prepare` garbage, whatever the proxy factor.

**Why the proxies fail** (`steps.txt`, `steps2.txt`, `steps-x2.txt`). This is the mean ΔE of the proxy render
against the downscaled full render after each post step, uncropped and aligned:

| File | Base render | +ColorNoise | +LocalTone | +Sharpen (what the check sees) | Proxy without Sharpen vs full with it | Same at ×2 (with / without Sharpen) |
|---|---:|---:|---:|---:|---:|---:|
| IMG_0914-HDR | 1.134 | 0.988 | 0.976 | **1.898** | 1.250 | 1.060 / 1.215 |
| IMG_0947-HDR | 1.450 | 1.303 | 1.292 | **2.217** | 1.607 | 1.174 / 1.440 |
| IMG_8914-HDR | 0.546 | 0.578 | 0.593 | **2.016** | 1.182 | 1.250 / 1.654 |
| IMG_1864-HDR | 0.424 | 0.457 | 0.471 | **1.567** | **0.834** | 1.007 / 1.214 |
| IMG_8494-HDR | 0.315 | 0.358 | 0.368 | **1.270** | **0.676** | 0.764 / 0.877 |
| IMG_0989-HDR | 0.401 | 0.428 | 0.424 | **1.236** | **0.793** | 0.798 / 1.024 |
| IMG_8251-HDR (passes) | 0.118 | 0.245 | 0.245 | 0.567 | — | — |

Sharpening adds 0.4–1.4 ΔE to the proxy error. A sharpened proxy is not the downscale of a sharpened full image:
at factor 4 the box average all but cancels the full-size sharpening.

## 5. Ranked proposals

Per-case figures are for 24 MP files. "Cases at 8/16 GB" is what the budget check would allow, given as the
current estimator / an honest estimator (Stage 3 + mask + reference). The current mix is about 72% fallbacks,
which today allows **40 / 80** cases (honest: 30 / 60).

| # | Proposal | Saving | Cases at 8 / 16 GB | Effort | Fidelity risk | dngSharp? |
|---|---|---|---|---|---|---|
| 1 | **Stream the fallback cases.** Keep only the case (path and settings) and re-`Prepare` it for each candidate; keep its full reference (68 MB), or reload the JPEG too. Proxies stay held. | 298 MB per fallback (366 → 68 MB), or 366 MB if the JPEG is reloaded | Keeping the full reference: 56.5 MB per case on average, so 145 / 290 cases (the whole set of 266 is ≈15 GB). Holding the reference as JPEG bytes (#8): ≈15 MB per case, whole set ≈3.9 GB. Reloading the JPEG: whole set ≈2.0 GB. | Small to medium (Runner `Prepared` plus `Evaluate`) | **None.** `Prepare` is deterministic, so the render is bit-identical. | No |
|   | *Time cost* | +0.4–0.9 s per fallback per candidate for `Prepare`, +0.3–0.4 s for the JPEG. A GPU full-size case costs about 2.1 s per candidate, so +30–60% per fallback, about +25–40% on a fit with 70% fallbacks. | | | | |
| 2 | **Make proxies pass more often.** For example, leave `SharpenStep` out of the proxy renders (DevelopFit only; keep it for sharpening fits), and/or try factor 2 when factor 4 fails. | 339 MB per case converted (366 → 27 MB). Measured: 3 of 6 failing files drop under 1.0 without Sharpen. | If half the fallbacks convert (72% → 36%): 74 / 148 (honest 55 / 110). If all convert: the whole set, ≈7.2 GB live. | Small | **Medium.** The proxy render is no longer DngDevelop's render with the same steps, though the same ≤1.0 ΔE check still guards each case. Unsuitable for Detail.* fits. | No |
| 3 | **GC configuration.** `System.GC.ConserveMemory=7` in DevelopFit's runtimeconfig (or `DOTNET_GCConserveMemory=7`), plus one `GC.Collect(2, Aggressive, blocking, compacting)` with `LargeObjectHeapCompactionMode.CompactOnce` after preparation (120–240 ms). | Process peak 12.2 → 5.2 GB (−57%) and mean 6.8 → 3.6 GB in the 7-case fit; private bytes ≈ live after the explicit GC (5.6 → 2.5 GB in the 10-case hold). | No change to the estimate. Process memory falls from ≈ live + 10 GB to ≈ live + 3.5 GB, which is what makes a 16 GB budget actually fit in RAM. | Trivial | None (results identical; +1% time) | No |
| 4 | **Compact full-size Stage 3 as Half** (float16) for fallbacks that remain: expand it into one reusable Float32 `SimpleImage` per size before each render (`PreparedNegative.WithStage3`). | 137 MB per fallback (366 → 229 MB); 8.6 MB per proxy | 81 / 162 if the estimate counts Half (honest 48 / 96) at 72% fallbacks | Medium | **Low but not zero.** Relative input error ≤ 2⁻¹¹. Not bit-exact, so a few 8-bit codes will move. The fit would no longer render exactly what DngDevelop renders. ushort is worse: it clips the HDR values above 1. | No |
| 5 | **Pool the post-step scratch** (`ColorNoiseStep` 788 MB, `LocalToneStep` 517 MB, `SharpenStep` 427 MB, `CropStep` 67 MB per 24 MP render): ArrayPool or per-size scratch for the float planes in `PostPixels`, `GuidedFilter` and `GaussianBlur`, still never mutating the input. | About 1.7 of the 2.16 GB allocated per full-size render (about 110 of 154 MB per proxy render) | No change to held memory; cuts the GC churn behind the overhead in #3 (mostly redundant with #3) | Medium (several steps; Mige.Codecs.Dng) | None if the arithmetic is unchanged; the golden tests guard it | No (the 344 MB in dngSharp's CPU render would need dngSharp) |
| 6 | **Honest budget estimate:** count `Stage3.Buffer` + `Mask.Buffer` + `Reference.Pixels` (+ semantic masks), and say in the message that the GC needs headroom. | None; it stops a 25–37% underestimate | The count falls to the honest figures, so `--memory-budget` means what it says | Trivial | None | No |
| 7 | **Proxy mask as UInt16** (or UInt8) instead of Float32 in `ProxyNegative.BoxAverage` (`MaskCompositor` accepts UInt8/UInt16/Float32). | 2.9 MB per proxy with a mask (27.2 → 24.4 MB, −11%); 4.3 MB as UInt8 | Matters once proxies dominate: all-proxy 300 → 335 cases at 8 GB | Trivial | Practically none with UInt16 (error < 1e-5); UInt8 quantises alpha to 1/255 | No (check that the GPU backend accepts a UInt16 mask) |
| 8 | **Hold the fallback's reference as JPEG bytes** (≈10 MB) and decode it per candidate | 58 MB per fallback | Estimate unchanged (40 / 80); honest 35 / 71. On its own it is small; it matters combined with #1. | Small | None | No |
| — | Downscale before `Prepare` | None to held memory: the full negative is already released for proxies. It would only cut the ≈1 GB `Prepare` transient and time. | — | Large | Unknown: the proxy would then differ from the current Stage 3 average | **Yes** (`Prepare` is monolithic). Out of bounds. |
| — | Server GC, `GCHeapAffinitize` | Server GC: 5.6 → 4.8 GB private in the hold test, the same peak, more threads; Affinitize applies only to Server GC | — | — | — | No; not recommended over #3 |
| — | `GCHeapHardLimit` (the current 0x700000000) | None. It is a cap, not a reduction: identical numbers at 28 GB. A lower cap only turns overcommit into OutOfMemory. | — | — | — | No |

**Recommended order:**

1. **#3 and #6.** Both are minutes of work. #3 halves the real footprint at once, and #6 makes the budget truthful.
2. **#1.** It removes the case limit without changing a single rendered bit, at about +30% fit time.
3. **#2,** if fit time matters more than strict proxy fidelity: it lowers both memory and time.
4. **#4, #5, #7 and #8** are secondary.

With #1 (references held as JPEG bytes, #8) and #3, the whole Contrast2012 group (70 cases) needs about 1 GB of prepared data. The whole set needs about 3.9 GB, which fits comfortably in an 8 GB budget.

## Reproduce

The harness is `<scratch>\memprobe\`:

- `Program.cs` and `memprobe.csproj` reference the DLLs of `scratchpad\m11c5bin`. Copy the libjxl and SkiaSharp
  native DLLs next to the exe.
- `sample-fit.ps1` runs the frozen DevelopFit and samples `WorkingSet64` and `PrivateMemorySize64` once a second.

```powershell
cd <scratch>\memprobe
dotnet build -c Release -o bin; Copy-Item ..\m11c5bin\runtimes\win-x64\native\*.dll bin\
$T='H:\git\dngSharp\tests\testdata'
bin\memprobe.exe graph 4 $T\IMG_0914-HDR.dng $T\IMG_0767-Enhanced-NR.dng      # per-buffer table, full and proxy, render allocations
bin\memprobe.exe steps 4 $T\IMG_0914-HDR.dng ...                              # proxy error after each post step (also: steps 2)
bin\memprobe.exe alloc 1 $T\IMG_0914-HDR.dng; bin\memprobe.exe alloc 4 ...    # allocation per render phase, prepare/JPEG time
bin\memprobe.exe hold 4 10 (Get-Content files10.txt)                          # hold 10 cases as the fit does (proxy if dE <= 1)
$env:DOTNET_GCConserveMemory='7'; bin\memprobe.exe hold 4 10 ...              # likewise with DOTNET_gcServer=1, DOTNET_GCHeapHardLimit, MEMPROBE_AGGRESSIVE=1
.\sample-fit.ps1 run; .\sample-fit.ps1 cpu --gpu off                          # the real fit, sampled
$env:DOTNET_GCConserveMemory='7'; .\sample-fit.ps1 gpu-conserve7
```

The fit in `sample-fit.ps1` is: `DevelopFit H:\git\dngSharp\tests\testdata --out <scratch> --group-contains
Contrast2012 --sdr-only --exclude-setting LensProfileEnable --limit 2 --proxy 4 --fit Tone.ContrastStrength
--iterations 1` (7 cases).

Raw outputs are in the same folder: `graph*.txt`, `steps*.txt`, `alloc.txt`, `hold-*.txt`, `fit-*.samples.csv` and
the `fit-*` folders.

Caveats:

- `hold` decides proxy against full on uncropped downscales, so its ΔE values differ from the fit's (which
  realigns crops). The memory figures are unaffected.
- The fallback rates are from the summaries of m11c-tfit, m11c-hfit and the 7-case run.
- All the files measured are 24 MP, so a different sensor size scales every figure by its pixel count.

## M12 result

M12 (`docs/superpowers/plans/2026-12-25-m12-fit-memory.md`) did proposals #3, #6, #1 with #8, and #2:

- **Task 1 (#3, #6).** `System.GC.ConserveMemory=7` in DevelopFit's runtimeconfig; one compacting, aggressive
  collection after preparation; the budget counts Stage 3, masks and the decoded reference (`HeldCases.HeldBytes`).
- **Task 2 (#1 with #8).** A case held at full size is streamed: only its settings and reference JPEG bytes are kept,
  and it is prepared and decoded again for every render. Scores are identical.
- **Task 3 (#2).** Proxies render with `Sharpness` 0 outside detail runs (identity part `proxy-sharpening on|off`).

Deferred: #4 (Half Stage 3), #5 (pooled post-step scratch) and #7 (UInt16 proxy mask), now in `TODO.md`.

### Memory

Measured with `scratchpad\m12-sample.ps1` (the `sample-fit.ps1` method: `WorkingSet64` and `PrivateMemorySize64`
once a second) on a Release build of `8afd97a` (`scratchpad\m12bin`). Both runs rendered on the GPU (`--gpu` auto:
`Cuda device 'NVIDIA GeForce RTX 3060'`, backend part `GPU (Cuda: NVIDIA GeForce RTX 3060)`), and neither printed a
GPU fallback note, so the streamed full-size cases rendered on the GPU like the held ones.

The phases are split by `progress.log`: the **scan** runs from process start to the `started` line (it reads the
XMP of all 266 DNGs, about 62 s), **prepare** to the last `prepared` or `duplicate` line, **fit** to the first
closing `rendered` line, and **closing** to `finished`. The "before" rows are the section 3 runs' raw samples
(`memprobe\fit-run`, `memprobe\fit-gpu-conserve7`) split the same way. Section 3 called the first minute of samples
the prepare phase, which was in fact mostly the scan; its whole-run peak (12.2 GB) and mean candidate time are
unchanged by the split.

Private bytes, peak / mean, GB. 7-case fit: `--group-contains Contrast2012 --sdr-only --exclude-setting
LensProfileEnable --limit 2 --proxy 4 --fit Tone.ContrastStrength --iterations 1`.

| 7-case fit | Scan | Prepare | Fit (13 candidates) | Closing | Whole run | Mean candidate | Proxies exact / full |
|---|---:|---:|---:|---:|---:|---:|---:|
| Before, default GC | 4.7 / 3.9 | 10.5 / 5.9 | 11.9 / 7.2 | 9.4 / 8.5 | **12.2** / 6.4 | 9.6 s | 3 / 4 |
| Before, `DOTNET_GCConserveMemory=7` only | 1.8 / 1.5 | 5.1 / 3.1 | 5.0 / 3.9 | 5.0 / 4.6 | 5.2 / 3.3 | 9.7 s | 3 / 4 |
| **M12** | 1.8 / 1.5 | **3.1 / 2.2** | **3.3 / 2.1** | 3.0 / 2.6 | **3.3 / 2.0** | **6.8 s** | 5 / 2 (streamed) |

The M12 fit reached the same fitted value (`Tone.ContrastStrength` 0.980633) and the same closing full-size
MeanDeltaE, 4.2148, and its `results.csv` matches Task 3's run column for column.

The whole Contrast2012 group, `--group-contains Contrast2012 --sdr-only --exclude-setting LensProfileEnable --proxy 4
--sweep Tone.ContrastStrength=0.207:0.207:0.207`, no `--limit`, default 8 GB budget. Before M12 it could not run:
the budget stopped the Contrast2012 fits at about case 40 (section 2).

| Whole group, one-value sweep | Scan | Prepare | Sweep (1 candidate) | Whole run |
|---|---:|---:|---:|---:|
| Private bytes, peak / mean | 1.8 / 1.7 GB | 6.7 / 3.8 GB | **7.0 / 6.2 GB** | **7.0 / 3.9 GB** |
| Time | 62 s | 495 s | 85 s (84.5 s candidate) | **642 s (10.7 min)** |

- 125 cases: 121 compared (115 files scored, 6 duplicates scored once), 3 excluded (local adjustments), 1 skipped
  (the Enhanced-SR reference size differs). MeanDeltaE 4.5651.
- **21 streamed** (`full:proxy mean dE <v> > 1`, values 1.041 to 1.834) and 100 exact proxies. The streamed cases'
  reference JPEGs total 376 MB (17.9 MB each on average), and the 100 proxies about 2.7 GB at 27 MB each, so the
  budget counts about 3.1 GB.
- Peak working set 6.7 GB. The process stays about 3–4 GB above what it holds during the sweep: the short-lived
  buffers of the render in progress (cases render one at a time; about 2.2 GB allocated per full-size render) and
  the committed but free GC space they leave.

No `DOTNET_GCHeapHardLimit` was needed, so `docs/develop-fit.md` no longer suggests one.

### Proxies without sharpening (Task 3)

| Run | Exact / full before | Exact / full after | Fitted value before → after | Closing full-size MeanDeltaE before → after | Fit time |
|---|---:|---:|---:|---:|---:|
| 7-case fit (`--limit 2`) | 3 / 4 | 5 / 2 | 0.980633 → 0.980633 | 4.2148 → 4.2148 | — |
| `--limit 16` (37 cases) | 11 / 25 | 32 / 4 | 0.407091 → 0.616115 | 4.6408 → 4.6413 | 18.9 → 9.3 min |

On the whole group, 100 of 121 proxies pass (83%), against about 28% in the M11 Part B/C fits (section "Summary").
A proxy without sharpening is a stand-in: in the `--limit 16` fit it moved the fitted value by 0.21 while the closing
full-size MeanDeltaE moved by 0.0005, because the objective is flat there. The fit's closing full-size run is the
judge.

Raw outputs: `scratchpad\m12-t4-fit7`, `scratchpad\m12-t4-group` (each with `.samples.csv`, `.stdout.txt`,
`.stderr.txt`), `scratchpad\m12-phases.py` (the phase split), and Task 3's `scratchpad\m12-t3-fit16-before` and
`scratchpad\m12-t3-fit16`.

## M13 result

M13 (`docs/superpowers/plans/2026-12-26-m13-fit-memory-2.md`) did the three deferred proposals:

- **Task 1 (#5).** A per-render `PlaneScratch` scope in `DngDevelop` lends the non-escaping temporaries of
  `GuidedFilter`, `GaussianBlur`, `LocalContrastStep` and `DehazeStep` to the steps after them. Renders are
  bit-identical. A six-step chain (ColorNoise, LuminanceNoise, Dehaze, Clarity/Texture, LocalTone, Sharpen) at
  1200×800 allocates 139.4 MB instead of 246.9 MB (56.5%). The scope keeps the planes it has lent alive until the
  render ends (about 5 planes, about 480 MB at 24 MP). Since M14 it keeps at
  most 2 (see "Batch-mode peak with PlaneScratch").
- **Task 2 (#7).** A proxy's transparency mask is UInt16, not Float32 (5.7 → 2.9 MB per 24 MP proxy with a mask, 2.9 MB
  saved; 94 of the group's 100 proxies have one). The GPU backend takes it.
- **Task 3 (#4).** A proxy's Stage 3 is held as `Half` and expanded into one reused Float32 image of the session
  before each render; that image is not counted by the budget. A value outside Half's range keeps the case in
  Float32 (none did in either run). Identity part `proxy-stage3 half|float`. Saves 8.6 MB per 24 MP proxy.

### Memory

Measured as in M12 (`scratchpad\m13-sample.ps1`, a copy of `m12-sample.ps1` pointed at `scratchpad\m13bin`, a
Release build of `5d4fb55`; phases split by `progress.log` with `scratchpad\m12-phases.py`), with the same two
commands as "M12 result", one after the other. Both runs rendered on the GPU (`Cuda device 'NVIDIA GeForce RTX
3060'`) with no GPU fallback note. Private bytes, peak / mean, GB.

| 7-case fit | Scan | Prepare | Fit (13 candidates) | Closing | Whole run | Mean candidate | Proxies exact / full |
|---|---:|---:|---:|---:|---:|---:|---:|
| M12 | 1.8 / 1.5 | 3.1 / 2.2 | 3.3 / 2.1 | 3.0 / 2.6 | 3.3 / 2.0 | 6.82 s | 5 / 2 (streamed) |
| **M13** | 1.8 / 1.5 | **2.6 / 2.1** | 3.3 / 2.0 | 3.3 / 2.7 | **3.3 / 1.9** | 6.95 s | 5 / 2 (streamed) |

The fit reached the same fitted value (`Tone.ContrastStrength` 0.980633) and the same closing full-size MeanDeltaE,
4.2148, and its `results.csv` is identical to M12's. The run took 204 s (M12: 202 s). Its peak is set by the two
streamed full-size cases and the closing full-size run, which M13 changes only through #5, so it barely moves; the
budget counts 103 MB (5 proxies at 15.0 MB on average, 2 streamed references of 27.6 MB together), against 157 MB
with M12's Float32 proxies.

| Whole group, one-value sweep | Scan | Prepare | Sweep (1 candidate) | Whole run | Time |
|---|---:|---:|---:|---:|---:|
| M12 | 1.8 / 1.7 | 6.7 / 3.8 | 7.0 / 6.2 | 7.0 / 3.9 | 642 s (sweep candidate 84.5 s) |
| **M13** | 1.8 / 1.5 | **5.0 / 3.3** | **5.6 / 4.6** | **5.6 / 3.3** | 636 s (sweep candidate 84.1 s) |

- Peak working set 5.1 GB (M12: 6.7 GB).
- The same 125 cases, 121 compared, 115 files scored, MeanDeltaE 4.5651 as in M12. The same 100 exact proxies
  and 21 streamed cases; no proxy decision changed (the closest, IMG_0815-Enhanced-NR, went from `1 > 1` to
  `1.001 > 1`). The streamed cases' scores are identical. 45 of the 100 proxies' MeanDeltaE moved, by at most
  0.0003.
- **The budget counts 1.86 GB** (`HeldBytes` summed over the 121 compared cases by `scratchpad\m13heldprobe`: the
  100 proxies 1.49 GB, 15.3 MB each on average; the 21 streamed references 376 MB). The same cases held as in M12
  count 2.96 GB (26.6 MB per proxy), so M12's "about 3.1 GB" was a slight overestimate from 27 MB a proxy.
- During the sweep the process sits about 2.7 GB above what the budget counts on average and 3.7 GB at the peak
  (M12: about 3.2 and 4.1 GB). The held data fell by 1.1 GB, the sweep's mean by 1.65 GB and its peak by 1.5 GB;
  the part beyond the held data is most likely #5's smaller churn (not measured on its own).
- Time is unchanged (−1%).

Raw outputs: `scratchpad\m13-t4-fit7`, `scratchpad\m13-t4-group` (each with `.samples.csv`, `.stdout.txt`,
`.stderr.txt`, `.summary.txt` and `.held.txt`, the per-case `HeldBytes`), `scratchpad\m13-t4-run.ps1` (the two
commands) and `scratchpad\m13heldprobe`.

## Batch-mode peak with PlaneScratch

**Correction (2026-12-27):** batch mode then converted one file at a time, whatever the worker count (see
`batch-performance-2026-12.md`). "N at once" below means N files one after another in one process, which is why the
wall times grow in step with N. The comparison was not repeated with conversions that overlap.

The question (M14): CLI batch mode was meant to run ProcessorCount/2 conversions at once. The `PlaneScratch` scope of each keeps
every plane returned to it on the thread that opened it, for the next rent of exactly the same length, until it is
disposed after the last post step (as of `bde7e8f`; it now keeps at most 2); a rent on another thread just allocates.
Does keeping those planes raise the peak on large files, compared with allocating each one?

**Method.** Two Release builds of `bde7e8f`: as is ("lent"), and with a `PlaneScratch` that lends nothing
("allocated": `Rent` always allocates, `Return` does nothing). A single conversion gives the same JPEG with both. The
input is `IMG_9235-HDR-Pano.dng`, the largest of the reference set (14128×4362, 61.6 MP), the same file under N names,
so N files were meant to run N at once; the machine has 16 logical processors, so 8 was the intended maximum. Options: `--format jpg
--set Clarity2012=50 --set Dehaze=30 --set Highlights2012=-50 --set Shadows2012=50 --set HasCrop=False`, on top of the
file's own XMP; the control sets the first four to 0, but still has the Sharpness 40 and ColorNoiseReduction 25 of
that XMP, so its steps can rent planes too. Rendered on the GPU (`--gpu` auto, RTX 3060). Peaks are the system's own
counters for the process (peak working set and peak private commit), GB; the free memory was sampled every 0.1 s and
never fell below 17.7 GB.

Fewer than 8 at once, every run as peak working set / peak private bytes (GB) / wall time (s):

| At once | Lent | Allocated | Control, lent |
|---:|---|---|---|
| 1 | 8.1/8.2/10, 8.1/8.2/10 | 8.1/8.3/10 | 4.3/4.6/6 |
| 2 | 8.1/9.2/17 | 13.6/13.8/18 | 8.2/8.6/12 |
| 3 | 14.1/14.3/26, 14.4/14.6/27 | 16.4/16.7/26, 17.6/17.8/27 | – |
| 4 | 15.7/16.1/34 | 16.4/17.7/33 | 14.6/15.0/22 |
| 5 | 18.1/19.7/41 | 16.5/17.7/42 | – |
| 6 | 18.0/19.7/50 | 16.9/17.7/49 | 14.6/15.8/30 |

The peak hardly grew beyond 5 at once, but that rests on single runs at 4, 5 and 6.
All 8 at once, mean / median / range:

| Build | Runs | Peak working set | Peak private bytes | Mean wall time, s |
|---|---:|---:|---:|---:|
| **Lent (as is)** | 18 | 16.56 / 17.98 / 11.66–18.10 | 18.00 / 19.61 / 12.81–19.74 | 64.7 |
| **Allocated** | 14 | 17.16 / 17.30 / 16.44–17.74 | 17.79 / 17.77 / 17.60–18.11 | 65.5 |
| Control, lent | 2 | 14.54 / 14.54 / 14.52–14.57 | 15.77 / 15.77 / 15.75–15.79 | 39.5 |
| Control, allocated | 2 | 12.16 / 12.16 / 11.82–12.51 | 13.34 / 13.34 / 12.98–13.69 | 39.2 |

Every run, in the order run (alternated, except that the first three of each ran lent, allocated ×2, lent ×2,
allocated, and that the second group of lent runs alternated with the remedies below):

- **Lent:** 18.0/19.6/64, 18.0/19.7/65, 16.3/17.5/66, 17.0/18.2/65, 18.0/19.7/64, 18.0/19.7/67, 18.0/19.6/66;
  11.7/12.8/64, 11.7/12.8/67, 18.0/19.6/65, 18.0/19.6/65; 16.4/17.6/63, 16.3/17.5/63, 18.0/19.6/63, 17.0/18.2/62,
  18.1/19.7/63, 18.0/19.6/69, 11.7/12.8/63.
- **Allocated:** 17.6/17.9/65, 17.1/17.6/65, 16.4/17.8/65, 16.4/17.7/66, 17.6/17.8/65, 16.4/17.7/67, 16.4/17.8/66;
  17.2/17.7/64, 17.4/17.6/65, 17.5/17.8/65, 17.7/18.1/65, 17.2/17.6/64, 17.6/17.8/66, 17.6/18.1/69.
- **Control, lent:** 14.5/15.8/41, 14.6/15.8/38. **Control, allocated:** 12.5/13.7/40, 11.8/13.0/39.

**Conclusion: a typical lent run peaked about 1.8 GB higher, so a scope now holds at most 2 idle planes** (the user's
decision, 2026-12-26; see the end of this section). The median private peak is 19.61 GB lent and 17.77 GB allocated.
12 of the 18 lent runs are above the highest allocated run (18.11 GB), and 10 of them are at 19.6–19.7 GB. Wall time
is the same.

The rule for changing the code, a peak higher by more than the spread between runs, did not settle it. It is not met
on the mean: 18.00 against 17.79 GB of private bytes, and a working set 0.6 GB lower. The result depends on how it is
read:

- **The statistic.** Three lent runs at 12.8 GB pull the lent mean back; the median does not hide the difference.
- **Whose spread.** The allocated runs span 0.5 GB. The lent runs span 6.9 GB, mostly because of the same three low
  runs. The median difference is well over the first and well under the second.
- **The control.** On its own it would meet the condition: the lent private peak was higher in both pairs, by 2.1 and
  2.8 GB, with at most 0.7 GB between runs of one build. It is only two runs each.

**Remedies, measured on scratch builds only** (8 at once, with the sliders):

| Build | Runs | Peak working set | Peak private bytes | Mean wall time, s |
|---|---:|---:|---:|---:|
| Release everything between steps | 4 | 15.60 / 16.30 / 11.78–18.02 | 15.86 / 16.59 / 12.00–18.26 | 64.9 |
| Keep at most 2 idle planes | 8 | 16.99 / 17.78 / 11.50–17.83 | 17.41 / 18.18 / 12.37–18.23 | 65.0 |
| Trim to 2 idle planes between steps | 4 | 17.88 / 17.91 / 17.70–18.02 | 18.63 / 18.70 / 18.20–18.90 | 65.4 |

- **Release everything:** 18.0/18.3/65, 14.9/15.3/66, 11.8/12.0/65, 17.7/17.9/64. It fails `Lent_planes_allocate_less`
  (80% of the unlent allocations; the limit is 70%).
- **At most 2 idle:** 17.8/18.2/64, 17.8/18.2/65, 17.8/18.2/66, 17.8/18.2/64, 17.7/18.0/65, 11.5/12.4/64,
  17.8/18.2/66, 17.7/17.9/65. It allocates 66% and passes the `PlaneScratch` tests.
- **Trim to 2:** 17.8/18.2/66, 18.0/18.9/65, 18.0/18.9/65, 17.7/18.5/66. It allocates 64% and passes them too.

The cap of 2 idle planes brings the median private peak to 18.2 GB (19.6 GB as is, 17.8 GB allocated) at no cost in
time. In the control one run with it peaked at 15.0 GB (15.8 GB as is, 13.3 GB allocated), so there it removes less of
the difference.

**The cap is in the code** (`PlaneScratch.MaxIdle`). Three runs of the real build, 8 at once with the sliders:
17.7/18.0/65, 17.8/18.1/66, 17.7/17.9/67. They are few, but agree with the scratch build's median of 18.2 GB. The
seven-step chain at 1200×800 now allocates 66% of what it does unlent (54% without the cap). The same file converted
to PNG with Clarity, Dehaze, local tone and grain is identical before and after, on the GPU and on the CPU.

The remedies were small patches to `bde7e8f`: a scope for each step in `DngDevelop.ApplyPostSteps` (release), a
`Return` that drops the plane when the scope already holds 2 (cap), and dropping all but 2 held planes after each step
(trim). The patches, the builds, the measuring script and the 0.1 s samples were deleted after the runs, so the
figures of each run above are what is kept.
