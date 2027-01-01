# Batch performance (December 2026)

Two TODO items were measured: overlapping GPU renders in batch mode, and passing a `DngHost` to bound the threads of
a conversion. Neither pays. The measurement found something else: **batch mode converted one file at a time**. It
now converts two at once, which takes 22 to 25% less time.

## Batch mode was serial

The CLI asked `BatchConverter` for `ProcessorCount / 2` workers (8 here), but the workers were bare async calls that
read an already full queue. Such a read never suspends, so the first worker converted every file on the calling
thread before the second one was created. The stage log shows each file starting when the one before it ended, and no
time spent waiting for the GPU lock. The workers now start with `Task.Run`, and `BatchConverterTests` fails without it.

This also applies to the "N at once" runs in `develop-fit-memory-2026-12.md`: they ran one file after another.

## Method

- i7-10700F (16 threads), 48 GB RAM, RTX 3060 12 GB, Windows 11; Release builds of `c4bf4c7`. Desktop programs, among
  them an idle Lightroom, stayed open.
- 24 DNGs from the reference set: 8 Bayer raws (26 MP) and 16 linear ones (24 MP), warm file cache, to JPEG, "plain"
  and with `--xmp-develop`. All colour renders ran on the GPU.
- Exploratory variants come from one instrumented scratch build with switches; "serial" is the old behaviour. The
  variants alternated, the order reversed on every other repetition, 3 repetitions (4 for the single file in the
  thread table). Tables give the median, with the
  range in brackets. Wall time includes process start. Memory is peak private bytes; free memory and `nvidia-smi`
  were sampled during each run.
- Raw numbers and scripts, in the session's scratch folder `m15-t3`: `runs.csv`, `decide.log`, `final.log`, `logs\`,
  `bench.py`, `patch.py`.

## Conversions at once

| | Plain, s | Peak, GB | CPU | Develop, s | Peak, GB | CPU |
|---|---:|---:|---:|---:|---:|---:|
| 1 (old behaviour) | 29.5 (28.4–29.6) | 5.6 (5.6–5.7) | 40% | 50.4 (50.0–52.1) | 6.4 (6.2–7.3) | 51% |
| **2** | **21.2 (20.7–21.5)** | **5.3 (4.9–6.4)** | 60% | **39.0 (38.7–39.7)** | **9.6 (9.4–11.0)** | 72% |
| 4 | 18.7 (18.3–19.2) | 10.1 (8.9–11.8) | 75% | 35.1 (34.7–36.7) | 15.6 (14.6–16.5) | 82% |
| 8 | 18.7 (18.2–18.8) | 13.2 (12.4–15.1) | 69% | 33.1 (32.7–33.7) | 20.5 (16.1–20.8) | 84% |

The real change (2 workers, no instrumentation) against `c4bf4c7`; batches 3 runs each, one 24 MP file 5 runs each:

| | Before, s | After, s | Peak before, GB | Peak after, GB |
|---|---:|---:|---:|---:|
| Batch, plain | 32.0 (31.0–35.6) | 24.1 (23.0–24.6) | 5.0 (5.0–5.2) | 6.5 (5.0–6.6) |
| Batch, develop | 52.9 (50.7–54.8) | 41.0 (40.0–41.4) | 5.9 (5.7–6.8) | 11.0 (10.1–11.8) |
| One file, plain | 2.40 (2.40–2.45) | 2.44 (2.40–2.60) | 1.8 | 1.8 |
| One file, develop | 3.52 (3.21–3.72) | 3.49 (3.24–3.60) | 2.2 | 2.2 |

**Decision: 2 at once.** Four are a further 10 to 12% faster and eight 12 to 15%, but four need 1.6 to 1.9 times the
memory of two, and eight 2.1 to 2.5 times. That matters on large files. Eight copies of the 61.6 MP
`IMG_9235-HDR-Pano.dng` with Clarity, Dehaze and local tone, **exploratory, one run each**:

| At once | Time, s | Peak private, GB | Lowest free memory, GB |
|---|---:|---:|---:|
| 1 (`c4bf4c7`) | 63.7 | 18.3 | 16.3 |
| 2 (instrumented build) | 53.2 | 24.6 | 12.9 |
| 3 (instrumented build) | 53.7 | 27.3 | 10.5 |
| 4 (instrumented build) | stopped after 22.4 | – | 5.9 (the limit set for the test was 6) |

**This panorama comparison is incomplete.** Windows stopped with bugcheck 0x0000000A on 2026-12-26 at 23:44, in
the final series. The first run of `c4bf4c7` had finished; the next in the series was the real change (2 at once,
committed afterwards) on these files, so the crash most likely came during or just before that run. The shipped build
had therefore not completed a batch of large files then; it has since, see below. The cause of the crash is not known: this PC had five earlier
bugchecks since 2026-12-10 and is suspected of having faulty memory. The runs were not repeated. The rows for
2 to 4 are from the instrumented build, earlier the same evening. One develop run with 8 at once and quantization
outside the lock (24 MP files) was also stopped at 5.9 GB free.

### The shipped build on the panoramas (2026-12-30)

**Completed, three runs each: two at once take 19% less time and 3.3 GB more memory than one.** Release build of
`4953e55` (dngSharp 0.2.3), the same eight copies and options (to JPEG, `--set Clarity2012=50 --set Dehaze=30
--set Highlights2012=-50 --set Shadows2012=50 --set HasCrop=False` on top of the file's own XMP), all rendered on the
GPU. One mige process at a time; the runs alternated (1, 2, 2, 1, 1, 2) with no untimed run before them. About 31 GB
was free before each run; the script would have stopped a run below 6 GB free, and never did. Median, range in brackets:

| At once | Time, s | Peak private, GB | Peak working set, GB | Lowest free memory, GB |
|---|---:|---:|---:|---:|
| 1 (`--jobs 1`) | 60.9 (58.3–60.9) | 20.4 (20.3–20.4) | 18.7 (18.7–18.8) | 11.8 |
| 2 (default) | 49.5 (47.9–50.6) | 23.7 (22.1–23.8) | 22.0 (20.7–22.1) | 8.9 |

Every run ended with exit code 0 and gave the same eight files (one SHA-256 over their hashes, `77b7dad7f972`, which is
computed differently from the hashes under "Output"). The System log had no error or warning during the runs. This
says nothing about the crashes: the PC had stopped again with bugcheck 0x0000000A two hours earlier (21:24), with
nothing of this measurement running.

One at a time now peaks 2 GB higher than `c4bf4c7` did in its single run (18.3 GB); the builds are four days of
changes and a dngSharp version apart, and the difference was not looked into.

`--jobs <n>` changes the number for one run: `--jobs 1` is the choice when large files run out of memory. Mige neither
looks at the free memory nor retries a failed file.

These numbers are for 8-bit renders on the GPU, which its lock lets through one at a time. Since dngSharp 0.2.3 16-bit
renders use the GPU, and this lock, too. Renders on the CPU have no such lock: those with `--gpu off`, without a device,
or of files the GPU declines or fails on, so two of them can run at the same time. Measured afterwards with 8 files of
24 MP at 16 bits and `--xmp-develop` (`docs/16-bit-output-2026-12.md`), two at once: 30.2 s (25.5–38.1) and a peak of
7.4 GB (6.9–11.3) on the CPU, 17.1 s (15.8–17.1) and 8.5 GB (8.1–9.2) on the GPU. One at a time took 54.2 s and 7.7 GB on
the CPU (one run), 20.3 s and 8.6 GB on the GPU, so with these files `--jobs 1` did not clearly lower the peak.

## The GPU: no pool of pipelines

Where the time goes, seconds summed over the 24 files (medians of the 3 runs):

| | Prepare, plan | Lock wait | Device, with transfers | Quantize (CPU, in the lock) | Post steps | Encode, write | Device busy | Lock held |
|---|---:|---:|---:|---:|---:|---:|---:|---:|
| Plain, 1 | 10.9 | 0.0 | 3.3 | 4.6 | 0.0 | 7.7 | 11% | 30% |
| Plain, 2 | 16.0 | 1.3 | 3.9 | 6.2 | 0.0 | 10.5 | 19% | 54% |
| Plain, 4 | 25.8 | 11.4 | 6.0 | 7.2 | 0.0 | 14.3 | 34% | 80% |
| Plain, 8 | 44.1 | 58.4 | 5.1 | 8.6 | 0.0 | 12.6 | 28% | 87% |
| Develop, 1 | 13.5 | 0.0 | 4.3 | 4.6 | 16.1 | 9.0 | 9% | 20% |
| Develop, 2 | 22.4 | 1.5 | 6.4 | 6.2 | 23.3 | 13.5 | 16% | 35% |
| Develop, 4 | 34.9 | 8.5 | 10.2 | 8.7 | 47.9 | 19.4 | 30% | 59% |
| Develop, 8 | 60.4 | 51.6 | 11.8 | 13.2 | 76.8 | 20.2 | 36% | 81% |

"Device busy" is the time in `GpuRenderPipeline.Render` over the batch's time, "Lock held" also counts opening the
device; `nvidia-smi` showed 7 to 13% use on average in these runs. **The device idles, and it does not limit the
batch; the work on the CPU does**, although at 1 and 2 at once not every core is busy all the time.

- With 2 at once, removing every wait for the lock could save at most 1.3 / 2 = 0.65 s of 20.7 (3%) plain, and 2%
  with develop.
- With 4 at once the same bound is 16% plain and 6% develop, so a pool of 2 pipelines (a device context each) was
  measured: 19.0 s (18.7–19.1) against 18.7 plain, 35.2 s (35.0–35.3) against 35.1 develop. No gain, and up to 2.5 GB
  of device memory in use instead of 1.9 (desktop included).
- Quantizing outside the lock, also with 4 at once: 17.4 s (17.3–17.7) plain, 33.8 s (33.6–34.1) develop: 7% and 4%,
  below the 10% asked of a change, and it would mean copying dngSharp's `GpuRenderBackend`.

## Threads: no `DngHost`

Mige passes no host, so dngSharp uses up to `ProcessorCount` threads in each parallel loop (`DngHost.MaxThreads`).
`DngHost.Allocator` is read nowhere in dngSharp, so a host cannot bound the memory. Nor would it
reach Mige's own `Parallel.For` loops or the GPU backend's quantizing; the scratch build bounded all of these.

| Threads per conversion | Batch of 4 at once, plain, s | Peak, GB | Batch of 4 at once, develop, s | Peak, GB | One file, plain, s | One file, develop, s |
|---|---:|---:|---:|---:|---:|---:|
| unlimited | 18.7 (18.3–19.2) | 10.1 | 35.1 (34.7–36.7) | 15.6 | 2.42 (2.41–2.45) | 3.46 (3.36–3.55) |
| 8 | 19.5 (18.7–19.6) | 8.2 (7.2–10.6) | 33.5 (33.2–35.0) | 15.5 | 2.70 (2.67–2.77) | 3.98 (3.73–4.04) |
| 4 | 23.9 (23.8–23.9) | 9.3 (7.6–10.4) | 36.5 (36.1–36.7) | 16.2 | 3.23 (3.17–3.23) | 4.77 (4.64–5.04) |
| 2 | – | – | – | – | 4.13 (4.08–4.23) | 6.83 (6.55–7.05) |

Single runs with 8 at once: 2 threads 36.2 s plain and 45.4 s develop, 4 threads 24.1 s and 34.4 s, unlimited 18.5 s
and 34.2 s. **No bound is 10% faster or clearly lower in memory in a batch, and each slows a single conversion**
(8 threads by 12 to 15%). The number of conversions at once is what bounds the memory. Threads with 2 at once were not
measured.

## Output

Every completed run of a setting gave the same files: one SHA-256 over the 24 outputs, for serial, 2, 4 and 8 at
once, two pipelines, bounded threads, `c4bf4c7` and the real change (plain `f8bb755ce98a`, develop `6021b2ee7bff`).
The single file's hashes also match (`b618f5d12ac8`, `e66127f422c9`), and the completed panorama runs' too
(`43396b386888`).

## Not measured

- 16-bit batches of files larger than 24 MP (`--bit-depth 16`); those of 24 MP are measured, see above.
- Batches of 61.6 MP files at 16 bits or rendered on the CPU, and machines with less memory: a batch of large files
  peaks higher with two at once (`--jobs 1` converts one at a time again).
- Batches rendered on the CPU at 8 bits, and those of files the GPU declines, such as ones with sRGB-encoded profile
  tables. At 16 bits with `--gpu off` they are measured, see above.
- Batches of other inputs, and of `jpegli`. Batches of 4 files to `avif` and `jxl`, with two encoder processes at once,
  ran without errors at 16 bits; the encoders' memory was not measured.
