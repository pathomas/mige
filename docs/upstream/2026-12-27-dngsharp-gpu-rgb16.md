# GPU backend cannot render 16-bit output (`IRenderBackend` has only `RenderRgb8`)

Draft issue for dngSharp. Found by reading the source; the change below has not been built or measured.

**Status:** released in dngSharp 0.2.3: `IRenderBackend.RenderRgb16` (a required member), its GPU backend, and a parallel
`Quantize16`.

**Version:** DngSharp.Dng.Sdk and DngSharp.Dng.Sdk.Gpu 0.2.2

## Problem

`DngRenderer.RenderRgb16` gives 16-bit sRGB on the CPU, but there is no way to get 16-bit output through
`IRenderBackend`, so a caller that wants 16-bit PNG or TIFF has to give up the GPU.

The GPU already computes the precision. `GpuRenderPipeline.Render` returns a linear float image, and
`GpuRenderBackend.RenderRgb8` reduces it to 8 bits on the CPU in its last line:

```csharp
var linear = pipeline.Render(n.Stage3, render);
return DngRenderer.Quantize8(linear, n.Mask);
```

A caller can assemble a 16-bit GPU render from `DngRenderer.BuildInputs`, `GpuRenderParams` and
`GpuRenderPipeline`, but then it has to repeat the mapping in `GpuRenderBackend` and keep it in step with every release.

## Expected

`IRenderBackend` offers a 16-bit render that gives the same result as `DngRenderer.RenderRgb16`, within the tolerance
already accepted between the CPU and GPU 8-bit renders.

## Suggested change

1. Add `ushort[] RenderRgb16(PreparedNegative n, RenderSettings s)` to `IRenderBackend`.
   - `CpuRenderBackend` calls `DngRenderer.RenderRgb16(n, s, host)`.
   - `GpuRenderBackend` shares everything up to `linear` with `RenderRgb8` and returns
     `DngRenderer.Quantize16(linear, n.Mask)`.
   - `CanRender` needs no change: what it declines does not depend on the output depth.
   - A new interface member breaks other implementers. A default implementation that throws
     `NotSupportedException` avoids that, but callers then need a way to ask first.
2. Quantise in parallel. `Quantize16.Gamma` runs on one thread, with `Stage3Renderer.SrgbGamma` for every sample, and
   `DngRenderer.Quantize16` accepts a `DngHost` that it never uses. The 8-bit path takes the host. Without this, the
   quantisation may use up much of the time the GPU saves (not measured).

## Tests

- GPU `RenderRgb16` against CPU `RenderRgb16` on the parity samples, with and without a transparency mask.
- A smooth ramp gives more than 256 distinct values through the GPU backend.
- `Quantize16` gives identical output with one thread and with several.
