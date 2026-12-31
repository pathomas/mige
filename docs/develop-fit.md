# DevelopFit: measuring and fitting the Camera Raw sliders

`tools/DevelopFit` renders a folder of DNGs with `--xmp-develop`, compares
each render with Camera Raw's own JPEG of the same file, and reports the
difference per file and per slider group. It can also sweep or fit the
coefficients in `DevelopTuning.Known`. It renders through `DngDevelop`, the
same code `mige --xmp-develop` runs.

The measured starting point is in
[`develop-baseline-2026-12.md`](develop-baseline-2026-12.md).

## The reference folder

Every `*.dng` in the folder (not its subfolders) is a case; its reference is
`<name>.jpg` next to it. `*.cpu.test.jpg` and `*.gpu.test.jpg` are ignored.
The settings are the ones the decoder would use (sidecar `<name>.xmp`, else
the embedded XMP).

The tool only reads the folder, and refuses an `--out` inside it. The usual
set is `H:\git\dngSharp\tests\testdata`, which must never be written to.

- **Group:** the active sliders among `Exposure2012`, `Contrast2012`,
  `Highlights2012`, `Shadows2012`, `Whites2012`, `Blacks2012`, `Vibrance`,
  `Saturation`, `Temperature`, `Tint`, then the families `ToneCurve` (any of
  the four point curves), `Parametric`, `HSL` and `CropAngle`, then `Look`,
  then `Defaults`, joined with `+`; `none` otherwise. The settings are the
  decoder's, so a floating-point DNG that Camera Raw never processed (no
  `crs:ProcessVersion`) gets Camera Raw's defaults under its own settings; its group then ends in
  `Defaults` (for the reference set's crop-only HDR merges, the whole group),
  and `Look` appears only for a look of the file's own, not the defaults'
  Adobe Color.
- **Excluded:** files with local adjustments Mige cannot reproduce
  (`MaskGroupBasedCorrections`, `GradientBasedCorrections`,
  `CircularGradientBasedCorrections`, `PaintBasedCorrections`,
  `RetouchAreas`, `RemoveAreas`, `PointColors`, `LensBlur`). They are left
  out of every mean and every fit; a plain run still renders and compares
  them.
- **Size:** a difference of one pixel per axis is compared on the overlap.
  Anything larger (a Super Resolution export at twice the size) is
  `Skipped`, with the sizes as the reason.

## Running it

```powershell
dotnet build Mige.slnx -c Release
$fit = 'tools\DevelopFit\bin\Release\net10.0\DevelopFit.exe'
$set = 'H:\git\dngSharp\tests\testdata'
```

```
DevelopFit <set-folder> --out <folder> [--files <glob>] [--limit N] [--group <name>]
           [--group-contains <name>] [--exclude-name <text>]... [--sdr-only]
           [--exclude-setting <crs name>]... [--where Name=value]... [--set Name=value]...
           [--gpu auto|on|off] [--tune Name=value]... [--look-dir <dir>]...
           [--sweep Name=from:to:step] [--fit Name[,Name...] [--iterations N] [--objective deltae|detail]]
           [--proxy F] [--keep-duplicates] [--resume <folder>] [--save-renders] [--strict] [--tone-report]
           [--linear-negative-exposure] [--recover-highlights]
```

**Run:** every case at full size, at the default coefficients (or those given
with `--tune`):

```powershell
& $fit $set --out C:\temp\fit\run --gpu auto
```

**Sweep:** one coefficient over a range, everything else fixed:

```powershell
& $fit $set --out C:\temp\fit\sweep --limit 3 --sweep Tone.ContrastStrength=0:2:0.5
```

**Fit:** one or more coefficients, then a full-size run with the fitted
values:

```powershell
& $fit $set --out C:\temp\fit\fit --limit 3 --fit Tone.ContrastStrength --iterations 2
```

The names come from `DevelopTuning.Known`; an unknown name is an error that
lists the known ones. The `Tone.*` coefficients act only on files with a tone
slider (`Contrast2012`, `Highlights2012`, `Shadows2012`, `Whites2012`,
`Blacks2012`) rendered with an SDR profile.

Selecting cases:

- `--files <glob>` matches file names (`*` and `?`, ignoring case), for
  example `IMG_09*`.
- `--group <name>` keeps one group, spelled as in the report.
- `--group-contains <name>` keeps the groups that have `<name>` as one of
  their "+" parts, for example `Contrast2012`.
- `--exclude-name <text>` leaves out the files whose name contains `<text>`,
  ignoring case. Repeatable. It is applied after `--group-contains` and before
  `--exclude-setting`; check the count the run prints.
- `--where Name=value` keeps the files whose effective setting `Name` (sidecar
  or embedded XMP, then `--set`) is `value`, compared as text, trimmed and
  ignoring case, for example `--where WhiteBalance=Daylight`. Repeatable; all
  must hold. A file without the setting is left out. The name is a `crs:`
  name without the prefix and is not checked, so check the count the run
  prints.
- `--sdr-only` leaves out the files that render as HDR output. The HDR status
  is only known from the plan, so this **prepares every candidate file** (all
  those the other options keep, before `--limit`) once more. A file that
  cannot be prepared is kept, and shows as `Failed`.
- `--exclude-setting <crs name>` leaves out the files where that setting is
  active (`CameraRawDefaults.IsActive`: present and not at its default), for
  example `LensProfileEnable`, so that something Mige does not apply is not
  fitted into other coefficients. Repeatable. The name is a `crs:` name
  without the prefix; a misspelled one excludes nothing, so check the count
  the run prints.
- **`--limit N` is applied after all the other filters, and is per group, not a total:** it keeps up to N cases of each
  "+" group, evenly spaced over the group's files in name order. With many
  groups, `--limit 48` can select far more than 48 files.

Other options:

- `--set Name=value` overrides one Camera Raw setting in every file, as
  `mige --set` does, for example `--set WhiteBalance=As Shot` (quote the
  argument) or `--set Exposure2012=0.5`. Repeatable; a later one of the same
  name wins. It takes the names and values `mige --set` takes
  (`CameraRawSet`): the sliders, the crop, `WhiteBalance` and the sharpening
  and colour noise reduction modifiers and the parametric split points;
  anything else is a usage error. The
  overrides do not change a file's group or whether it is excluded.
- `--gpu auto` (the default) renders on the GPU when there is one; `on` fails
  without one; `off` uses the CPU. A case the GPU failed on, or was not tried
  for after an earlier render ran out of device memory, renders on the CPU and
  is named on stderr.
- `--look-dir` adds a folder of Camera Raw profiles, searched before the
  installed ones.
- `--save-renders` writes the full-size renders to `<out>\renders\*.png`
  (not with `--sweep`).
- `--keep-duplicates` (sweep or fit) scores every case, duplicates too (see
  "Duplicate cases" below).
- `--resume <folder>` (fit only) starts from the scores in `<folder>\scores.csv`
  (see "Resuming a fit" below).
- `--tone-report` (plain run or sweep, not with `--fit`) adds the tone
  columns to `results.csv` and writes `tone.md` (see "Tone report" below).
- `--linear-negative-exposure` turns on the dngSharp mode of the same name
  for every case.
- `--recover-highlights` turns on the dngSharp mode of the same name for every
  case.
  For a case whose develop exposure (`Exposure2012` plus `--set`) is already
  negative, `--recover-highlights` changes nothing (recovery is already on), but
  `--linear-negative-exposure` does: it renders the whole exposure linearly, as
  `--tune Tone.NegativeExposureLinearShare=1` does, instead of the default split
  (0.65 of it as a linear gain, the rest native).
- `--compare <folder>` (plain run only) compares the run with an earlier one
  and writes `compare.md` (see "Comparing with an earlier run" below).
- `--memory-budget <GB>` (default 8) is the most prepared data, in units of
  2^30 bytes, that a sweep or fit holds: each held case's Stage 3, masks and
  decoded reference, and each streamed case's reference JPEG (see "Memory
  limit"). A run that needs more stops with a usage error. It changes no
  score, so it is not part of a fit's identity: a `--resume` may use another.
  A plain run holds one negative at a time and ignores it.
- `--strict` exits 1 when a case failed. Without it, a file that cannot be
  rendered is a `Failed` row and the run carries on. Usage errors exit 2.

A fit moves one coefficient at a time (golden-section search over its
`Min`..`Max`, down to 1% of the range), `--iterations` times over the list
(default 2). A value changes only when the objective strictly improves.
`--objective` chooses what is minimised:

- `deltae` (default): the mean of the files' `MeanDeltaE`.
- `detail`: the mean of the files' `|ln DetailRatio|`, over the files with a
  finite ratio above 0. A candidate whose mean `MeanDeltaE` exceeds that of
  the fit's starting values by more than 0.05 is refused (it scores +infinity),
  so detail is not bought with colour or tone. It is for sharpening, which ΔE
  barely sees; run it with `--proxy 1`.

A detail fit, here of the sharpening gain:

```powershell
& $fit $set --out C:\temp\fit\detail --sdr-only --limit 3 --proxy 1 --exclude-name -Enhanced-NR --fit Detail.SharpenGain --objective detail
```

It leaves out the `-Enhanced-NR` files because they have denoising baked into
the reference.

## Duplicate cases

After the cases are prepared, a sweep or fit compares them at the starting
values. A case whose group and whose `MeanDeltaE`, `P99DeltaE`, `MeanAbs`,
`DetailRatio`, width and height all equal those of an earlier case (in name
order) is a duplicate: it would only be scored twice, and count twice in every
mean. It is left out of the sweep or the fit, and listed as `duplicate of
<name>` in `progress.log`, on the dashboard and in `fit.md`. The reference set
has such files: `IMG_9570-HDR-2`, `IMG_9633-HDR-2` and `IMG_9645-HDR-2`
render exactly as their originals. `--keep-duplicates` turns this off.

A plain run keeps every case. The full-size run that ends a fit still renders
the duplicates, but excludes them from the means (`excluded: duplicate of
<name>` in `Reason`, listed under "Excluded" in `summary.md`), so its figures
are over the cases the fit scored. A sweep's `results.csv` still has a plain
row for each (it is written before the duplicates are known); its
`summary.md` leaves them out of the means in the same way.

## Watching a long fit

Every run (plain, `--sweep` or `--fit`) writes two files into `--out` as it
goes:

- `progress.log`: one line per event, each with its time, flushed at once:
  `started`, `prepared [i/n] <name>: <status> MeanDeltaE <x>` for each case a
  sweep or fit prepares, `rendered [i/n] ...` for each case of a full-size run,
  `duplicate <name>: duplicate of <name>`, `scored pass <p> <Name=value,...>:
  objective <x>, MeanDeltaE <y>, <s> s, computed|cached` for each distinct
  candidate (`scored sweep ...` for a sweep value; pass 0 is the start),
  `<start|pass p> ended ...`, and finally `finished: ...` or `failed:
  <message>`.
- `dashboard.html`: the mode, command line, start, last update and elapsed
  time, the phase (`preparing i/n`, `pass p of N`, ...), the process working
  set, the best objective and values so far, a chart of the objective of each
  scored candidate in order (the best ringed; hover a point for its values),
  and a table of the cases with their starting `MeanDeltaE`, the duplicates and
  any failure. It is self-contained and reloads itself every 10 s.

To watch a long fit, open `<out>\dashboard.html` in a browser, or follow the log:

```powershell
Get-Content C:\temp\fit\fit\progress.log -Wait
```

The dashboard is written to `dashboard.html.tmp` and moved over the old one,
so a browser never reads half a page. If it cannot be replaced (a program
holding it open), the run carries on, says so once on the error output, and
tries again at the next event.

## Resuming a fit

A fit writes `scores.csv` into `--out`, one row per candidate as soon as it is
scored, flushed. Its first line is `# identity <hex>`: a SHA-256 over the set
folder, the selected case names in order, the proxy factor, the objective, the
fitted names, every `--tune`, `--set`, `--where`, `--exclude-name` and
`--exclude-setting` value, `--keep-duplicates`, the `--look-dir` folders,
`--linear-negative-exposure` and `--recover-highlights` (when given),
`proxy-sharpening on` or `off` (see "Proxies"), `proxy-stage3 half` or
`float` (how a proxy holds its Stage 3; see "Memory limit"), every `DevelopTuning.Known`
name with its `Default`, `Min` and `Max` (a candidate's key holds only the overrides), the render backend actually used
(`CPU`, or the GPU device), the build (MVID) of the `DevelopFit`,
`Mige.Codecs.Dng`, `Mige.Codecs.Dng.Gpu` and DngSharp assemblies, and the
commit (as in `summary.md`, but without `-dirty`: editing a tracked file, such
as a doc, during a long fit must not refuse its resume, and the MVIDs and the
registry already change with the code). So a resume after any change to the
code, the defaults or the device is refused, rather than mixing scores. Each
of those parts follows on a line of its own, `# part <part>`, so that a
refused resume can say which differ; the hash alone is the check. Then come
the columns `key,objective,meanDeltaE,complete,seconds`, where `key` is the
candidate's tuning as `Name=value;...`.

`--resume <folder>` loads that folder's `scores.csv` before the cases are
prepared. A candidate found there is not rendered again; the log shows it as
`cached`. The new `scores.csv` starts with the loaded rows, so a resumed fit
can be resumed in turn, and `<folder>` may be the same as `--out`; the new
file is written next to the old one and then moved over it, so a crash
meanwhile loses nothing. After a fit that stopped, run the same command
again with `--resume <out>`. `--iterations` may differ: a fit with more
passes renders only the new candidates.

It is a usage error when the file is missing, and when its identity differs:
`--resume: <folder> was scored with different <groups>`, where `<groups>` names
those whose parts differ, of `cases` (the set folder and the case names),
`options`, `tuning` (the registry), `assemblies` (the MVIDs and the commit),
`backend` and `look dirs`; an older `scores.csv` without `# part` lines gives
`cases or options`. `--iterations` is not part of the identity.

A fit into an `--out` whose `scores.csv` already holds scores is a usage error
unless `--resume` names that same folder, so that a forgotten flag cannot throw
away hours of work: add `--resume <out>`, or use another `--out`. That includes
`--resume <other> --out <out>`, which would replace `<out>`'s scores with
`<other>`'s.

These refusals come before the cases are prepared and before anything is
written: a refused fit leaves every file in `--out`, `progress.log` and
`dashboard.html` included, as it was.

A crash can cut the last row of `scores.csv` short. `--resume` drops such a
row and scores that candidate again; a damaged row anywhere else is a usage
error, `--resume: <file> line <n> is not a score row`. Damaged also means a row
that parses but that no fit writes: two rows run together, a key that is not
`Name=value;...` with known names and finite values, a NaN objective, a
negative objective or ΔE, a NaN or infinite ΔE for a complete candidate, a
finite objective for one that is not complete, or a time that is negative, NaN
or infinite.

## Output

Everything goes to `--out`, as UTF-8 with invariant-culture numbers.

| File | Contents |
|---|---|
| `progress.log` | One line per event, flushed at once (see "Watching a long fit"). |
| `dashboard.html` | The live dashboard, replaced after each event. |
| `scores.csv` | Fit only: every candidate scored, for `--resume`. |
| `results.csv` | One row per selected case, flushed as it is written, so an interrupted run or sweep keeps the rows it reached. A fit writes it only in its final full-size run. |
| `summary.md` | Command, commit, date, the per-group table, and lists of skipped, failed, excluded and uncompared files, proxy fallbacks, unapplied settings and sidecar notes. Written at the end. |
| `sweep-<Name>.csv` | Sweep only: one row per value with the means over the cases. |
| `tone.md` | With `--tone-report` only: the tone metrics per group (see "Tone report"). Written at the end. |
| `compare.md` | With `--compare` only: the changes against the earlier run (see "Comparing with an earlier run"). Written at the end. |
| `fit.md` | Fit only: the objective, the duplicates left out, then per pass the values, the objective and the mean `MeanDeltaE`, and the `--tune` arguments that reproduce the result. |

A fit interrupted before its final run leaves `progress.log`, `dashboard.html`,
`scores.csv` and `fit.md`, with the passes
completed so far and no `--tune` line (nothing at all during the first pass):
no `results.csv` or `summary.md`. A run that starts replaces `progress.log`
and `dashboard.html` of an earlier run in the same `--out` (a refused fit does
not start, see "Resuming a fit"); each other file of the earlier run stays as
it was until the new run writes that file.

In `results.csv`, `Status` is `Compared`, `Skipped`, `Failed`, `NoReference`
or, in a sweep, `Excluded`: a sweep does not render excluded cases. A plain
run and the final run of a fit render and compare them like any other, so
they show as `Compared` (or `Skipped`, `Failed`, `NoReference`), and only
`excluded:` in `Reason` marks them. They are never part of a mean.

`Reason` holds, joined with "; ":

- why the case was skipped or failed;
- `excluded: ...` for an excluded case;
- any **sidecar note** (what was wrong with the sidecar or XMP when the
  settings were read), repeated in `summary.md` under "Sidecar notes";
- `not applied: ...`, the active Camera Raw settings the render left out;
  `summary.md` counts the files per name under "Not applied". Such a case is
  still compared and counted;
- `unrecognised: ...`, Camera Raw settings Mige does not know.

The last two are empty for a case that was not rendered.

`Overrides` lists the `--set` settings as `Name=value`, joined with `;`; the
command line in `summary.md` shows them too.

`Tuning` lists the overrides: the coefficients set with `--tune`, and in a
fit's final run also every fitted name, even one left at its default. A swept
value is not listed; it is in `sweep-<Name>.csv`. The `Commit` line in `summary.md` ends in `-dirty` when tracked
files had uncommitted changes.

After a sweep, `results.csv` and `summary.md` describe the **starting
values** on proxies. After a fit they describe the **full-size** run with the
fitted values.

Metrics (lower is better, except `DetailRatio`, where 1 is the target):

- `MeanDeltaE`: mean CIEDE2000 over pixels.
- `P99DeltaE`: 99th percentile of CIEDE2000, to 0.1.
- `MeanAbs`: mean absolute 8-bit code difference over pixels and channels
  (the M2 metric).
- `DetailRatio`: render over reference Laplacian energy on luminance.

A group's figure, and "all", is the mean over its compared, non-excluded
files.

## Tone report

`MeanDeltaE` punishes a render wherever it does not line up with its
reference pixel for pixel (uncorrected lens distortion, resampling, the
reference's sharpening), and a flatter render scores better there whatever
its tone. `--tone-report` measures tone in ways that do not need the two to
line up. It is valid with a plain run and with `--sweep`; with `--fit` it is a
usage error, because a fit's renders are proxies of changing candidates.
Without it, every report is exactly as it would be otherwise.

With it, `results.csv` gains these columns after `Reason`:

```
CoarseDeltaE,BlockFactor,LumaShift,ContrastRatio,Q10,Q20,Q30,Q40,Q50,Q60,Q70,Q80,Q90
```

They are empty for a case that was not compared (skipped, failed, no
reference). Each is computed over the same top-left overlap as `MeanDeltaE`,
with L* from the same sRGB to CIELAB conversion:

- `BlockFactor`: `k = max(1, round(max(W, H) / 200))`, so an image whose
  longest side is under 300 px has 1.
- `CoarseDeltaE`: the mean CIEDE2000 between the two images, each first
  reduced by averaging every `k×k` block of 8-bit codes, rounded to the
  nearest code. A partial last row or column of blocks is dropped. At `k` 1
  it equals `MeanDeltaE`.
- `LumaShift`: mean L* of the render minus mean L* of the reference (above 0:
  the render is brighter).
- `ContrastRatio`: the standard deviation of the render's L* over that of the
  reference's (above 1: the render has more contrast). Empty when the
  reference is flat (a standard deviation below 1e-9).
- `Q10` to `Q90`: the render's L* minus the reference's at the quantiles 0.1
  to 0.9, read from L* histograms with bins 0.1 wide over [0, 100]: the
  lower edge of the bin where the running count first reaches the quantile.

`tone.md` has one table row for each of these groups that has cases: `all`,
`tone sliders` and `no tone sliders` (any of Exposure2012, Contrast2012,
Highlights2012, Shadows2012, Whites2012 or Blacks2012 active in the effective
settings, the `--set` overrides on top), `LensProfileEnable` and `no
LensProfileEnable` (the same test), `Hdr` and `not Hdr` (the render is HDR
output), and `HDREditMode` and `no HDREditMode` (`crs:HDREditMode`, an HDR
edit, active by the same test). Each row gives the
file count and the means of `MeanDeltaE`, `CoarseDeltaE`, `LumaShift`,
`ContrastRatio` (a flat reference left out) and `Q10` to `Q90`, over the
compared, non-excluded cases. After a plain run it is of the full-size
renders. After a sweep it is of the **last value swept**, on the proxies
(duplicates left out), while `results.csv`'s tone columns, like its other
metrics, are of the starting values.

## Comparing with an earlier run

`--compare <folder>` reads `<folder>\results.csv` (the columns `Name`,
`Status` and `MeanDeltaE`, found by name) before the run starts, so `<folder>`
may be `--out` itself. A folder without that file is a usage error, before
anything is rendered, and so is `--compare` with `--sweep` or `--fit`.

After the run, `compare.md` in `--out` gives the command, both folders, the
number of files compared in both runs, the files `Compared` in the earlier run
but not in this one (their number, then their names), and one row per group
that has files compared in both: `all`, `tone sliders`, `no tone sliders`, `HDREditMode` and `no
HDREditMode`, by this run's settings (as in "Tone report"). Only the files
this run aggregates count, the set of `summary.md` and `tone.md`: excluded
files are left out, though they are `Compared`. After the table, "Changed
outside the group" names the files behind each row's `OutsideChanged`, at most
20 a group.

A file's change is its `MeanDeltaE` in this run minus that in the earlier one
(below 0 is better).

| Column | Meaning |
|---|---|
| `Files` | The group's files. |
| `MeanBefore`, `MeanAfter` | Their mean `MeanDeltaE` in the earlier run and in this one. |
| `MeanChange`, `MedianChange` | The mean and median change (an even count: the mean of the middle two). |
| `Worse`, `Better` | Files that changed by more than 0.5, up or down. |
| `Unchanged` | Files with an absolute change below 0.0001. |
| `WorstName`, `WorstChange` | The file with the highest change. |
| `BestName`, `BestChange` | The file with the lowest change. |
| `OutsideChanged` | Files **not** in the group with an absolute change of 0.0001 or more. |
| `Pass` | `pass` or `fail`, by the acceptance rule below. |

### Acceptance rule

The spread guard. A candidate run C is accepted against a base run B on a
target group when all of the following hold on the files that are `Compared`
in both runs:

- the group's mean MeanDeltaE falls by at least 0.02;
- the median per-file change is ≤ 0;
- the files worse by more than 0.5 ΔE are no more than the files better by
  more than 0.5 ΔE;
- every file outside the group is unchanged (|change| < 0.0001).

Of those files, `compare.md` judges the ones this run aggregates (above).

`compare.md` prints these figures and a `pass`/`fail` line for each group. The
rule is set before any run, and it decides. A rejected change is reverted in
its own commit, and the docs record the rejection.

## Proxies

A sweep or fit renders each file many times, so it works on **proxies**:
the prepared negative downscaled by `--proxy` (default 4; 1 means full size)
and a reference downscaled to match. A cropped file's proxy is rendered
uncropped and then cut on a grid aligned with the full-size crop, and its
reference is downscaled with the matching offset.

Each proxy is checked before it is used, at the default coefficients. The
`Proxy` column says `exact`, or `full:<reason>` when the case is rendered at
full size instead:

| Reason | Meaning |
|---|---|
| what `ProxyNegative.Unsupported` says | The negative cannot be downscaled faithfully. |
| `angled crop` | The proxy is cut straight from the uncropped render, which would drop `CropAngle`. |
| `the crop is smaller than a proxy pixel` | No proxy pixel lies wholly inside the crop. |
| `proxy <skip reason>` | The proxy render and the downscaled full render could not be compared (their sizes differ). |
| `proxy mean dE <value> > 1` | They differ by more than `RunnerSettings.DefaultProxyErrorLimit`, 1.0 mean ΔE. |
| `proxy render failed: <message>` | Making or rendering the proxy threw. |

`Proxy` is empty in a plain run, which uses no proxies, and for a case that
was excluded, had no reference, or was skipped or failed before a proxy was
chosen. `summary.md` lists the `full:` cases under "Proxy fallbacks".

**Proxies render without sharpening** (`Sharpness` 0, whatever the file or
`--set` says), both in the check and in every candidate, unless the run sweeps
or fits a `Detail.*` parameter or uses `--objective detail`. A proxy is the box
average of the full image, and the average all but cancels full-size
sharpening, so a sharpened proxy is not the downscale of a sharpened full
render: sharpening was the main reason a proxy failed the 1.0 ΔE check. The
full-size cases and the closing full-size run keep it. `scores.csv`'s identity
records which way the proxies rendered (`proxy-sharpening on|off`) and how
they hold their Stage 3 (`proxy-stage3 half|float`, see "Memory limit").

`exact` means "within that limit", not identical to full size:

- The check is made once, at the default coefficients, not at the values a
  sweep or fit tries.
- A proxy is a stand-in. Without sharpening it scores a little differently
  from the full render, so it can move a fitted value: in M12, on the
  Contrast2012 group with `--limit 16` (37 cases), turning proxy sharpening
  off took the exact proxies from 11 to 32, halved the fit time
  (18.9 → 9.3 min) and moved the fitted `Tone.ContrastStrength` from 0.407 to
  0.616, while the closing full-size MeanDeltaE changed only from 4.6408 to
  4.6413. The objective is flat there; the closing full-size run is the judge.
- Downscaling removes fine detail, so proxies cannot judge sharpening, noise
  reduction, texture or other small-radius filters. Use `--proxy 1` for
  those.
- Judge the result by a full-size run; a fit ends with one.

## Memory limit

A sweep or fit prepares every case before it renders any candidate, and stops
with the usage error `the prepared cases need more than <N> GB (reached at
case <i> of <n>)` when what it keeps passes 8 GB, or what `--memory-budget`
gives. What counts is what a case really keeps:

- **A proxy** holds its downscaled Stage 3 as float16 (`Half`, width ×
  height × 3 × 2 bytes), its masks (the transparency mask as UInt16, any
  semantic masks) and its downscaled decoded reference: about 15.5 MB for a
  24 MP HDR merge at factor 4 (27 MB in M12, with a Float32 Stage 3 and mask).
  Before each render the Stage 3 is expanded into one Float32 image, which the
  session reuses while the cases rendered one after another have the same
  size; that one image is not counted by the budget. A Stage 3 with a NaN or a
  value beyond float16's range (magnitude above 65504) keeps Float32; nothing
  marks such a case, whose `Proxy` stays `exact`. Float16 is not bit-exact
  (relative error at most 2⁻¹¹), so a proxy's pixels move by a code here
  and there and its score (MeanDeltaE) moves slightly as a result: on the 7-case Contrast2012 fit the fitted value, the closing
  MeanDeltaE and every case's score to 4 decimals were identical to M12's,
  and the unit test's 24×16 (384-pixel) test proxy stays within 0.01 MeanDeltaE (a single
  1-code change moves a mean that small by that much). The identity records
  `proxy-stage3 half`. The UInt16 mask's error is below 1e-5, and the GPU
  backend takes it.
- **A full-size case** (a `full:` row, or every case at `--proxy 1`) is
  **streamed**: only its settings and its reference JPEG's bytes (about
  18 MB for the set's 24 MP references) are kept, and it is prepared and
  decoded again for every render.
  `Prepare` is deterministic, so the scores are identical to holding it; the
  cost is time. The memory analysis estimates about 0.4–0.9 s of `Prepare` and
  0.3–0.4 s of JPEG decode per full-size case per candidate (+30–60% on that
  case, about +25–40% on a fit where most cases are full size; estimate, section 5
  of `docs/develop-fit-memory-2026-12.md`). M12 did not measure this cost
  separately.

Proxies that pass the check without sharpening (see "Proxies") are the
common case, so the budget is rarely the limit now: M12 measured the whole
Contrast2012 group (`--sdr-only --exclude-setting LensProfileEnable`, 121
cases, 21 of them streamed) as a one-value sweep within the default 8 GB, in
10.7 minutes. If it is reached, narrow the selection (`--limit`, `--group`,
`--files`), raise `--proxy` or raise `--memory-budget`. A plain run holds one file at a time.

The process needs more than the budget: each render allocates short-lived
buffers (before M13, about 2.2 GB for a 24 MP full-size render and 0.15 GB for
a proxy). Since M13 the post steps reuse their scratch planes within a render
(`PlaneScratch`: `GuidedFilter`, `GaussianBlur`, Clarity/Texture, Dehaze and grain
lend their temporaries to the steps after them), which takes a seven-step chain
from about 285 to about 155 MB of allocations at 1200×800 with bit-identical output.
Since M14 the scope keeps at most two idle planes, to lower the peak of a batch, and
the chain allocates about 190 MB. DevelopFit's
runtimeconfig sets `System.GC.ConserveMemory` to 7, and one compacting
collection runs after preparation. The process still runs above the budget.
On the whole Contrast2012 sweep (M13) the budget counted 1.86 GB of held data
(2.96 GB in M12, with Float32 proxies); during the sweep the process averaged
4.6 GB and peaked at 5.6 GB of private bytes, so about 2.7 GB above what the
budget counts on average and 3.7 GB at the peak (the render in flight, the
free GC space renders leave, and the one expansion image). Over the whole run,
scan and preparation included, it averaged 3.3 GB. Size `--memory-budget`
with that headroom in mind. The 7-case Contrast2012 fit peaked at 3.3 GB of
private bytes in M13 (12.2 GB before M12). See `docs/develop-fit-memory-2026-12.md`,
"M12 result" and "M13 result". No heap limit is needed;
`DOTNET_GCHeapHardLimit` only caps the heap and turns overcommit into an
out-of-memory failure.

## Adopting a fit

Fitted values become the `Default` of their entries in
`DevelopTuning.Known` (`src/Mige.Codecs.Dng/Develop/DevelopTuning.cs`), and
the fit's `fit.md` goes into the commit message. Run the full set afterwards
and compare with the baseline.

## Export kit: single-slider Camera Raw exports

Some checks and fits need Camera Raw exports of one slider at a time, which the
reference set does not have ([#8](https://github.com/pathomas/mige/issues/8):
the shapes of Vibrance, sharpening edge masking, grain, Texture, Dehaze and the
crop angle). `export-kit` prepares the files, so that the only work in Camera
Raw is to save them:

```powershell
dotnet run --project tools\DevelopFit -c Release -- export-kit <base.dng>... --out <folder>
```

For each base DNG and each case it writes into `<folder>`:

- `<base>-<case>.dng`: a copy of the base whose XMP (tag 700 of IFD 0) holds
  only the case's settings: `crs:ProcessVersion`, `HasSettings`, the As Shot
  white balance, every slider of `CameraRawDefaults.KnownSliders` at its
  default, and the case's values. Nothing of the base's own edits is kept (no
  look, no HDR editing, no curve). The image data is not touched or moved.
- `<base>-<case>.xmp`: a sidecar with the same packet, for a Camera Raw that
  reads sidecars of DNGs; Mige reads it first too.
- `README.txt`: the Camera Raw steps below.

The cases (`ExportKitCases.All`): `base` (no slider), `vibrance+50`,
`vibrance+100`, `sharpen-mask0`, `sharpen-mask50`, `sharpen-mask100`
(Sharpness 100 with `SharpenEdgeMasking` 0, 50, 100), `grain25`, `grain50`,
`grain100` (size 25, frequency 50), `texture-50`, `texture+50`, `texture+100`,
`dehaze-50`, `dehaze+25`, `dehaze+50`, `dehaze+100`, `angle+5` and `angle-10`
(`CropAngle` with the crop corners at a quarter and three quarters of the
width and height; the crop is the turned rectangle between those corners).

Each base costs 18 times its size. Pick a few sharp, colourful files with
fine detail, and a hazy one for Dehaze. A base is only read: the kit refuses an
`--out` that is the folder of a base, and never overwrites a file (one that is
already there is reported, the rest is written, and the exit code is 1). A
BigTIFF, a file that is not a TIFF, or one over 2 GB is reported and left out,
also with exit code 1.

In Camera Raw:

1. Open all the `.dng` files of the folder (in Bridge: select them, "Open in
   Camera Raw"). Do not change any setting.
2. Select all in the filmstrip and "Save image": JPEG, quality 12, sRGB,
   8 bits, full size, no output sharpening, same folder, the document name as
   the file name, so that every `<name>.dng` gets its `<name>.jpg`.

The folder is then a reference folder like any other:

```powershell
$env:MIGE_DEVELOP_EXPORTS = '<folder>'
& $fit $env:MIGE_DEVELOP_EXPORTS --out <scratch>\exports
dotnet test tests\Mige.Tests --filter "FullyQualifiedName~SliderShapeExportTests"
```

`SliderShapeExportTests` skips while `MIGE_DEVELOP_EXPORTS` is unset or names
no folder, also with `MIGE_GOLDEN_REQUIRED=1`. For every case
with a slider that has its JPEG, it renders the file twice, with the case's
settings and with them at their defaults (for an angle case: the same crop,
not turned). It has no threshold: it pins the direction of the effect and that
it is of the right order.

It compares the change a slider makes, not the pictures. Mige's render of a
file differs from Camera Raw's before any slider moves, on a real file by more
than a slider adds (on the first real pair, Texture +50 moved the mean ΔE2000
by 0.02 on a base 5.6 apart), so a render with the slider can be further from
the export than one without it although the slider is right. Each case is set
beside the `base` export of the same file, which must be in the folder:

- **Vibrance and Dehaze** (`change difference`): Camera Raw's change is the
  case export minus the base export, Mige's the render with the settings minus
  the render without, in 8-bit codes. The mean absolute difference of the two
  changes must be below the mean absolute size of Camera Raw's change, which
  is what a render that ignores the slider would score.
- **Grain, Texture and sharpening** (`fine detail change`): the factor by
  which fine detail grows (the mean distance of the luma from the mean of its
  four neighbours), in Camera Raw from base export to case export and in Mige
  from one render to the other. The logarithm of Mige's factor must be nearer
  Camera Raw's than 0 is. Grain needs this because Camera Raw's pattern is not
  Mige's; the others because a detail slider hardly shows in a mean.
- **Crop angle** (`MeanDeltaE`): the pictures are compared, because the angle
  moves every pixel and changes the size of the output. The export must have
  the size of Mige's turned crop, which pins the model. The straight crop has
  another size, so it is compared by its middle.

Save the JPEGs at the highest quality: a strongly compressed export loses the
fine detail these measures read. The export must have the size of Mige's render, within 1 pixel per
axis, or 2 for an angle case, and must be sRGB. The settings are read as the
decoder reads them, so if Camera Raw wrote other values into the sidecar or the
file when it saved, the case fails and says which.

Camera Raw rewrites a DNG when it saves it and deletes the sidecar, so after an
export the settings are read from the file.

### Fitting against the exports: `shape`

A plain run, sweep or fit scores the mean ΔE2000 between render and export,
which on these files is ruled by how the two renders of the base differ. To set
a coefficient against single-slider exports, use the measures of the shape
test instead:

```powershell
& $fit shape $env:MIGE_DEVELOP_EXPORTS --only sharpen
& $fit shape $env:MIGE_DEVELOP_EXPORTS --only vibrance --tune Color.VibrancePower=2 --sweep Color.VibranceStrength=1.1,1.4,1.7
```

It prints one line per case with its JPEG (`--only` keeps the cases whose name
contains the text), at the default coefficients, with `--tune` values on top,
and once per value of `--sweep`. The smaller the first figure of a line, the
closer Mige's change is to Camera Raw's. A fine detail line also gives the two
factors, over the whole picture and in four parts of it from flat to edge (by
the gradient of the base export), which is what an edge mask changes. It
renders at full size on the CPU, twice per case and value, and fits nothing by
itself: pick the value from the lines.
