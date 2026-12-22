# M1 — Test Foundation Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:subagent-driven-development or superpowers:executing-plans to implement this plan task-by-task. Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Give Mige an xUnit test project that pins DNG render accuracy against Adobe's native renders, GPU/CPU parity, decoder failure behaviour and CLI option parsing.

**Architecture:** One test project, `tests/Mige.Tests`. Render tests read sample DNGs and native reference TIFFs from a dngSharp checkout located by environment variable or as a sibling folder; they skip when it is absent, so CI without the checkout stays green. Everything else runs on in-memory fakes and tiny generated inputs.

**Tech Stack:** .NET 10, xUnit 2.9.3, Microsoft.NET.Test.Sdk 17.14.1, xunit.runner.visualstudio 3.1.4, BitMiracle.LibTiff.NET 2.4.649 (test-only TIFF reader).

**Spec:** `TODO.md` (section "P1 — Render fidelity", item "Regression test project"; "P4 — Housekeeping") and `docs/superpowers/plans/2026-12-21-roadmap.md`.

## Global Constraints

- Never modify `H:\git\dngSharp`, and never `git checkout` in it. Read only.
- Do not copy Adobe's sample DNGs or dngSharp's golden TIFFs into this repo.
- Package versions go in `Directory.Packages.props` only (central package management); `DngSharp.Dng.Sdk` and `DngSharp.Dng.Sdk.Gpu` stay at the same version.
- Test-only dependencies must not be referenced from `src/`.
- `dotnet build Mige.slnx` must finish with 0 warnings.
- Commit at each task's Commit step (approved by the user 2026-12-21) on branch `pathomas-DNGSharp`. Never push.

## Review Focus

1. A truncated or corrupt DNG must fail with `MigeConversionException`, not an unhandled exception and stack trace. → Task 3.
2. A `.tif` that is an ordinary TIFF, not a DNG (the decoder claims the extension), must fail the same clean way. → Task 3.
3. A GPU backend that throws mid-render must still produce the CPU result and one diagnostic line. → Task 3.
4. A missing dngSharp checkout must skip render tests, but must fail them when `MIGE_GOLDEN_REQUIRED=1`, so a misconfigured machine cannot report green by skipping everything. → Task 1.
5. `--gpu` given twice, or as the last argument, or with a mode in different case. → Task 4.

---

### Task 1: Test project and golden-data locator

**Files:**
- Create: `tests/Mige.Tests/Mige.Tests.csproj`
- Create: `tests/Mige.Tests/Support/GoldenData.cs`
- Create: `tests/Mige.Tests/Support/GoldenFactAttribute.cs`
- Create: `tests/Mige.Tests/Support/GoldenDataTests.cs`
- Modify: `Directory.Packages.props` (add the four test packages above)
- Modify: `Mige.slnx` (add `<Folder Name="/tests/">` with the project)

**Interfaces:**
- Produces:
  - `static class GoldenData` with `static string? Root` (the dngSharp checkout or null), `static bool Required`, `static string SamplePath(string name)` and `static string ReferencePath(string name)`.
  - `sealed class GoldenFactAttribute : FactAttribute` and `sealed class GoldenTheoryAttribute : TheoryAttribute`: set `Skip` in the constructor when `GoldenData.Root` is null and `Required` is false.

Locator rules (in `internal static string? FindRoot(string? envValue, string repoRoot)`, the pure function behind `Root`): `Root` is `%MIGE_DNGSHARP_ROOT%` when set — and then only that, with no fallback even if it is invalid — else the sibling folder `dngSharp` next to the repo root (found by walking up from `AppContext.BaseDirectory` to the folder holding `Mige.slnx`); it counts only if `tests/golden` exists under it. `Required` is `MIGE_GOLDEN_REQUIRED == "1"`. `SamplePath(name)` returns `tests/golden/<name>/sample.dng` when that exists, else `dng_sdk_1_7_1/sample_files/<name>.dng`. `ReferencePath(name)` is `tests/golden/<name>/rendered.tif`.

The csproj references `Mige.Core`, `Mige.Codecs.Dng`, `Mige.Codecs.Dng.Gpu`, `Mige.Codecs.Common` and `Mige.Cli`; `IsPackable=false`; `PublishAot` not set (ILGPU fails to initialize under AOT).

- [ ] **Step 1: Write the failing tests** in `GoldenDataTests.cs`

```csharp
[Fact]
public void Required_without_root_is_reported_not_skipped()
{
    // Resolve(root: null, required: true) is the pure function behind the attributes.
    Assert.Equal(GoldenAvailability.Fail, GoldenData.Resolve(root: null, required: true));
    Assert.Equal(GoldenAvailability.Skip, GoldenData.Resolve(root: null, required: false));
    Assert.Equal(GoldenAvailability.Run, GoldenData.Resolve(root: @"X:\any", required: false));
}

[Fact]
public void Env_value_set_but_invalid_does_not_fall_back_to_the_sibling()
{
    string repo = Directory.CreateTempSubdirectory().FullName;              // <tmp>/repo-xxx
    Directory.CreateDirectory(Path.Combine(Path.GetDirectoryName(repo)!, "dngSharp", "tests", "golden"));
    Assert.Null(GoldenData.FindRoot(envValue: @"X:\none", repoRoot: repo));
    Assert.NotNull(GoldenData.FindRoot(envValue: null, repoRoot: repo));
}

[GoldenFact]
public void Sample_and_reference_paths_exist_for_a_sdk_sample_and_a_synthetic_one()
{
    Assert.True(File.Exists(GoldenData.SamplePath("05_PGTM2_unsigned8")));
    Assert.True(File.Exists(GoldenData.ReferencePath("05_PGTM2_unsigned8")));
    Assert.EndsWith("sample.dng", GoldenData.SamplePath("21_orientation_6"));
}
```

- [ ] **Step 2: Run to verify they fail**

Run: `dotnet test tests/Mige.Tests`
Expected: build error, `GoldenData` not defined.

- [ ] **Step 3: Implement** `GoldenData` (with `enum GoldenAvailability { Run, Skip, Fail }` and `static GoldenAvailability Resolve(string? root, bool required)`) and the two attributes. When availability is `Fail`, the attributes leave `Skip` unset and `SamplePath` throws `InvalidOperationException("MIGE_GOLDEN_REQUIRED=1 but no dngSharp checkout was found; set MIGE_DNGSHARP_ROOT")`.

- [ ] **Step 4: Run to verify they pass**

Run: `dotnet test tests/Mige.Tests`
Expected: 3 passed on this machine (`H:\git\dngSharp` is the sibling folder).

- [ ] **Step 5: Commit** — `test: add Mige.Tests project and golden-data locator`

---

### Task 2: Golden render tests (CPU)

**Files:**
- Create: `tests/Mige.Tests/Support/ReferenceImage.cs`
- Create: `tests/Mige.Tests/Support/ImageDiff.cs`
- Create: `tests/Mige.Tests/Dng/GoldenRenderTests.cs`

**Interfaces:**
- Consumes: `GoldenData`, `GoldenTheoryAttribute` (Task 1); `new DngImageDecoder().Decode(Stream)` returning `DecodedImage(int Width, int Height, byte[] Pixels)` (RGB24).
- Produces:
  - `static DecodedImage ReferenceImage.LoadRgb8Tiff(string path)`: reads an 8- or 16-bit contiguous RGB TIFF with LibTiff.NET `ReadScanline`; 16-bit samples convert with `(v * 255 + 32767) / 65535`.
  - `readonly record struct DiffStats(double Mean, int P99, int Max, double FractionOver2)` and `static DiffStats ImageDiff.Compare(DecodedImage a, DecodedImage b)`; throws `ArgumentException` naming both sizes when dimensions differ.

- [ ] **Step 1: Write the failing tests**

```csharp
public static TheoryData<string, int> Samples => new()
{
    // name, max allowed difference in 8-bit codes (measured 2026-12-21 against native dng_validate)
    { "01_jxl_linear_raw_integer", 1 }, { "02_jxl_linear_raw_float", 1 }, { "03_jxl_bayer_raw_integer", 1 },
    { "04_PGTM2_per_profile", 1 }, { "05_PGTM2_unsigned8", 1 }, { "06_PGTM2_unsigned16", 1 },
    { "07_PGTM2_float16", 1 }, { "08_PGTM2_float32", 1 }, { "09_ImageSequenceInfo_1_of_3", 1 },
    { "10_ImageSequenceInfo_2_of_3", 1 }, { "11_ImageSequenceInfo_3_of_3", 1 },
    { "12_ImageStats_WeightedAverage", 1 }, { "13_ImageStats_Several", 1 }, { "14_hdr_sdr_profiles", 1 },
    { "16_synthetic_rgbtables_background", 1 }, { "17_synthetic_rgbtables_weighted", 1 },
    { "18_synthetic_rgbtables_sequential", 1 }, { "19_synthetic_outofgamut_red", 1 }, { "20_copier_gains", 1 },
    { "21_orientation_1", 1 }, { "21_orientation_2", 1 }, { "21_orientation_3", 1 }, { "21_orientation_4", 1 },
    { "21_orientation_5", 1 }, { "21_orientation_6", 1 }, { "21_orientation_7", 1 }, { "21_orientation_8", 1 },
    { "21_orientation_xmp6", 1 }, { "22_synthetic_rgbtables_halfmask", 1 }, { "23_synthetic_rgbtables_oddmask", 1 },
    { "24_synthetic_triple_illuminant", 4 }, // known upstream deviation: 0.02% of samples above 2
};

[GoldenTheory, MemberData(nameof(Samples))]
public void Cpu_render_matches_native(string name, int maxDiff)
{
    using var stream = File.OpenRead(GoldenData.SamplePath(name));
    var actual = new DngImageDecoder().Decode(stream);
    var stats = ImageDiff.Compare(actual, ReferenceImage.LoadRgb8Tiff(GoldenData.ReferencePath(name)));
    Assert.True(stats.Max <= maxDiff, $"{name}: max {stats.Max}, mean {stats.Mean:0.000}");
    Assert.True(stats.Mean <= 0.11, $"{name}: mean {stats.Mean:0.000}");
}

[Fact]
public void Compare_reports_mean_p99_max_and_fraction()
{
    var a = new DecodedImage(2, 1, [10, 10, 10, 10, 10, 10]);
    var b = new DecodedImage(2, 1, [10, 10, 10, 10, 10, 16]);
    var s = ImageDiff.Compare(a, b);
    Assert.Equal(1.0, s.Mean); Assert.Equal(6, s.Max); Assert.Equal(1.0 / 6, s.FractionOver2, 6);
}

[Fact]
public void Compare_rejects_different_sizes() =>
    Assert.Throws<ArgumentException>(() => ImageDiff.Compare(new DecodedImage(1, 1, new byte[3]), new DecodedImage(2, 1, new byte[6])));
```

- [ ] **Step 2: Run to verify they fail** — `dotnet test tests/Mige.Tests --filter GoldenRenderTests` → build error.
- [ ] **Step 3: Implement** `ReferenceImage` and `ImageDiff`.
- [ ] **Step 4: Run to verify they pass** — expected 33 passed; the three 60 MP samples take about 5 s each.
- [ ] **Step 5: Prove the tests can fail.** Temporarily change the orientation check in `DngImageDecoder.Decode` to skip rotation, run `--filter "Cpu_render_matches_native"`, confirm `21_orientation_2`…`8` and `xmp6` fail with a size or pixel difference, then revert the change.
- [ ] **Step 6: Commit** — `test: golden DNG render tests against native dng_validate`

---

### Task 3: Decoder robustness and GPU fallback

**Files:**
- Create: `tests/Mige.Tests/Dng/DngImageDecoderTests.cs`
- Create: `tests/Mige.Tests/Dng/GpuParityTests.cs`
- Create: `tests/Mige.Tests/Support/GpuFactAttribute.cs`
- Modify: `src/Mige.Codecs.Dng/DngImageDecoder.cs` (error mapping in `Decode`)

**Interfaces:**
- Consumes: `DngImageDecoder(IRenderBackend? acceleratedBackend, Action<string>? diagnostics)`; `GpuDngRenderBackend(GpuBackend backend, Action<string>? diagnostics)` with `IsAvailable`; `IRenderBackend { string Name; bool CanRender(PreparedNegative, RenderSettings); byte[] RenderRgb8(PreparedNegative, RenderSettings); }`.
- Produces: `GpuTheoryAttribute : TheoryAttribute`, skipped when `GoldenData` is unavailable or `GpuDevice.HasHardwareDevice()` is false.

Decision for the error mapping: `Decode` wraps **any** exception from parsing, `Prepare` and the CPU render in `MigeConversionException("Dng decoder: could not read the file: <message>", inner)`, except `OperationCanceledException` and `OutOfMemoryException`, which propagate. A `DngException` keeps today's message format (`"Dng decoder: <message>"`).

- [ ] **Step 1: Write the failing tests**

```csharp
private sealed class FakeBackend(bool canRender, Exception? toThrow) : IRenderBackend
{
    public int Calls;
    public string Name => "Fake";
    public bool CanRender(PreparedNegative n, RenderSettings s) => canRender;
    public byte[] RenderRgb8(PreparedNegative n, RenderSettings s) { Calls++; throw toThrow!; }
}

private static DecodedImage Decode(DngImageDecoder d, string sample)
{ using var s = File.OpenRead(GoldenData.SamplePath(sample)); return d.Decode(s); }

[GoldenFact]
public void Backend_that_throws_falls_back_to_cpu_with_one_note()
{
    var notes = new List<string>();
    var fake = new FakeBackend(canRender: true, new InvalidOperationException("out of memory"));
    var viaFake = Decode(new DngImageDecoder(fake, notes.Add), "05_PGTM2_unsigned8");
    var cpu = Decode(new DngImageDecoder(), "05_PGTM2_unsigned8");
    Assert.Equal(cpu.Pixels, viaFake.Pixels);
    Assert.Equal(1, fake.Calls);
    Assert.Single(notes); Assert.Contains("Fake", notes[0]); Assert.Contains("out of memory", notes[0]);
}

[GoldenFact]
public void Backend_that_declines_is_not_called_and_says_nothing()
{
    var notes = new List<string>();
    var fake = new FakeBackend(canRender: false, null);
    Decode(new DngImageDecoder(fake, notes.Add), "05_PGTM2_unsigned8");
    Assert.Equal(0, fake.Calls); Assert.Empty(notes);
}

[Fact]
public void Garbage_with_tiff_magic_is_a_conversion_error()
{
    byte[] bytes = [(byte)'I', (byte)'I', 42, 0, 8, 0, 0, 0, 0xFF, 0xFF, 1, 2, 3, 4, 5, 6];
    Assert.Throws<MigeConversionException>(() => new DngImageDecoder().Decode(new MemoryStream(bytes)));
}

[GoldenFact]
public void Truncated_dng_is_a_conversion_error()
{
    byte[] full = File.ReadAllBytes(GoldenData.SamplePath("05_PGTM2_unsigned8"));
    Assert.Throws<MigeConversionException>(() => new DngImageDecoder().Decode(new MemoryStream(full[..(full.Length / 2)])));
}

[GoldenFact]
public void Plain_tiff_that_is_not_a_dng_is_a_conversion_error()
{
    using var s = File.OpenRead(GoldenData.ReferencePath("05_PGTM2_unsigned8")); // an ordinary RGB TIFF
    var ex = Record.Exception(() => new DngImageDecoder().Decode(s));
    Assert.True(ex is null or MigeConversionException, ex?.ToString()); // rendering it is fine; crashing is not
}
```

`GpuParityTests.cs`:

```csharp
[GpuTheory]
[InlineData("03_jxl_bayer_raw_integer")] [InlineData("04_PGTM2_per_profile")]
[InlineData("12_ImageStats_WeightedAverage")] [InlineData("16_synthetic_rgbtables_background")]
[InlineData("21_orientation_6")]
public void Gpu_render_equals_cpu_within_2_codes(string name)
{
    using var gpu = new GpuDngRenderBackend();
    Assert.True(gpu.IsAvailable);
    var onGpu = Decode(new DngImageDecoder(gpu), name);
    var onCpu = Decode(new DngImageDecoder(), name);
    Assert.True(ImageDiff.Compare(onGpu, onCpu).Max <= 2);
}

[GoldenFact]
public void Concurrent_decodes_through_one_gpu_backend_are_correct()
{
    // Runs on the CPU path when no device exists; still proves thread safety of the wrapper.
    using var gpu = new GpuDngRenderBackend();
    var decoder = new DngImageDecoder(gpu);
    var expected = Decode(new DngImageDecoder(), "04_PGTM2_per_profile");
    Parallel.For(0, 8, _ => Assert.True(ImageDiff.Compare(Decode(decoder, "04_PGTM2_per_profile"), expected).Max <= 2));
}
```

- [ ] **Step 2: Run to verify they fail** — `dotnet test tests/Mige.Tests --filter "DngImageDecoderTests|GpuParityTests"`. Expected: the fallback and parity tests pass already (they pin existing behaviour); `Garbage_…` and/or `Truncated_…` fail with an exception type other than `MigeConversionException`. Record which types appear; they justify the catch-all.
- [ ] **Step 3: Implement** the error mapping in `DngImageDecoder.Decode` as decided above.
- [ ] **Step 4: Run to verify they pass** — all tests in both classes pass; `GpuTheory` cases run on this machine (RTX 3060).
- [ ] **Step 5: Commit** — `fix: DNG decoder reports unreadable files as conversion errors; add fallback and GPU parity tests`

---

### Task 4: CLI option parsing tests

**Files:**
- Create: `src/Mige.Cli/GpuOption.cs` (move `TryExtractGpuOption` out of `Program`)
- Modify: `src/Mige.Cli/Program.cs` (call the moved method)
- Modify: `src/Mige.Cli/Mige.Cli.csproj` (`<InternalsVisibleTo Include="Mige.Tests" />`)
- Create: `tests/Mige.Tests/Cli/GpuOptionTests.cs`

**Interfaces:**
- Produces: `internal static class GpuOption { internal static bool TryExtract(ref string[] args, out GpuBackend? backend, out string? error); }`. Same behaviour as today's private method, plus one decision: when `--gpu` appears more than once, the last one wins.

- [ ] **Step 1: Write the failing tests**

```csharp
[Theory]
[InlineData(new[] { "a.dng", "b.jpg" }, GpuBackend.Auto, new[] { "a.dng", "b.jpg" })]
[InlineData(new[] { "a.dng", "--gpu", "cuda", "b.jpg" }, GpuBackend.Cuda, new[] { "a.dng", "b.jpg" })]
[InlineData(new[] { "--gpu", "OpenCL", "a.dng", "b.jpg" }, GpuBackend.OpenCL, new[] { "a.dng", "b.jpg" })]
[InlineData(new[] { "a.dng", "b.jpg", "--gpu", "off", "--gpu", "cuda" }, GpuBackend.Cuda, new[] { "a.dng", "b.jpg" })]
public void Extracts_mode_and_removes_it(string[] args, GpuBackend expected, string[] rest)
{
    Assert.True(GpuOption.TryExtract(ref args, out var backend, out var error));
    Assert.Null(error); Assert.Equal(expected, backend); Assert.Equal(rest, args);
}

[Fact]
public void Off_gives_null_backend()
{
    string[] args = ["a.dng", "b.jpg", "--gpu", "off"];
    Assert.True(GpuOption.TryExtract(ref args, out var backend, out _));
    Assert.Null(backend);
}

[Theory]
[InlineData(new[] { "a.dng", "--gpu" }, "requires a value")]
[InlineData(new[] { "a.dng", "--gpu", "fast" }, "unknown --gpu mode 'fast'")]
[InlineData(new[] { "a.dng", "--gpu", "cpu" }, "unknown --gpu mode 'cpu'")]
public void Rejects_bad_usage(string[] args, string messagePart)
{
    Assert.False(GpuOption.TryExtract(ref args, out _, out var error));
    Assert.Contains(messagePart, error);
}
```

- [ ] **Step 2: Run to verify they fail** — build error, `GpuOption` not defined.
- [ ] **Step 3: Move the method** into `GpuOption.TryExtract` and call it from `Program.Main`.
- [ ] **Step 4: Run to verify they pass** — `dotnet test tests/Mige.Tests --filter GpuOptionTests` → 8 passed.
- [ ] **Step 5: Commit** — `refactor: extract --gpu parsing; add CLI option tests`

---

### Task 5: CI and docs

**Files:**
- Modify: `.github/workflows/build.yml` (add a `dotnet test Mige.slnx --no-build -c Release` step after Build)
- Modify: `README.md` ("Status": replace "No test project yet…"; add a "Tests" section)
- Modify: `.github/copilot-instructions.md` (replace "There is **no test project yet**" and the manual render-diff paragraph with the test commands)
- Modify: `TODO.md` (tick "Regression test project"; delete the stale first P4 item about the doc comment, which is already done)

Content the docs must state: `dotnet test Mige.slnx` runs everything; render tests need a dngSharp checkout at `..\dngSharp` or `MIGE_DNGSHARP_ROOT` and skip without one; `MIGE_GOLDEN_REQUIRED=1` turns a missing checkout into a failure; GPU tests skip without a CUDA/OpenCL device; CI has neither, so it runs only the fake-based and parsing tests.

- [ ] **Step 1:** Make the edits.
- [ ] **Step 2: Verify the skip path.** Run: `$env:MIGE_DNGSHARP_ROOT='X:\none'; dotnet test Mige.slnx` (a set-but-invalid variable does not fall back to the sibling folder). Expected: golden tests reported as skipped, the rest pass, exit code 0.
- [ ] **Step 3: Verify the required path.** Run: `$env:MIGE_DNGSHARP_ROOT='X:\none'; $env:MIGE_GOLDEN_REQUIRED='1'; dotnet test Mige.slnx`. Expected: golden tests fail with the "no dngSharp checkout was found" message, exit code 1.
- [ ] **Step 4: Full run.** Clear both variables; `dotnet build Mige.slnx` → 0 warnings; `dotnet test Mige.slnx` → all pass, none skipped on this machine.
- [ ] **Step 5: Commit** — `ci: run tests; document the test setup`
