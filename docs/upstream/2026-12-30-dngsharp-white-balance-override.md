# A render cannot use another white than the file's (`RenderSettings` has no white-balance override)

Draft issue for dngSharp, for Mige's [#26](https://github.com/pathomas/mige/issues/26). Found by reading the
source of 0.2.3; the change below has not been built or measured.

**Status:** posted 2026-12-31 as https://github.com/pathomas/dngSharp/issues/25. Released in 0.2.5 as
`RenderSettings.WhiteXy`, and used by Mige.

**Version:** DngSharp.Dng.Sdk and DngSharp.Dng.Sdk.Gpu 0.2.3

## Problem

A caller that wants to render a DNG with a white balance other than As Shot (Camera Raw's `Temperature` and `Tint`,
or a preset) has no supported way to tell the render.

`DngRenderer.BuildInputs` takes the white from `n.Shared` in four places, all through
`Stage3Renderer.SelectCameraWhite(profile, shared)`:

- `ResolveCameraToXyzD50`: the colour matrix, forward matrix and camera calibration interpolated at the white;
- `ResolveHueSatKelvin` and `ResolveWhiteXy`: the temperature and white the profile's HueSatMap is blended at;
- `ResolveCameraWhite`: the camera white the render clips to, and that highlight recovery uses.

`RenderSettings` has nothing that changes it. What a caller can do today:

1. **Gains on Stage 3** (`ProfileEdits.ApplyGains`, or a copy of it). This is what Mige does. The red and blue camera
   values are scaled so that the wanted white comes out neutral, but the render still resolves the as-shot white, so
   the three things above stay those of the as-shot light. With a dual- or triple-illuminant profile, a large move
   (a tungsten shot rendered as daylight, say) keeps the as-shot blend of the matrices and of the HueSatMap. It also
   costs a second Stage 3: 12 bytes per pixel, 739 MB for a 61.6 MP file, and the time to fill it.
   `ApplyGains` scales three planes only (the `four-colour-gains` item of the TODO). And `HighlightRecovery` reads
   Stage 3 with 1 as the file's white level (`ClipStart`, `ClipFull`), which scaled planes no longer have.
2. **Change the white in `DngShared`.** `SetAsShotWhiteXy` is public, but `PreparedNegative.Shared` is the object that
   every render of that negative reads, so setting it changes the negative for all of them, also one running on
   another thread. There is no public copy of `DngShared` and no `PreparedNegative.WithShared`. A caller can build
   both copies by hand, property by property, but such a copy silently loses every property a later release adds.

## Expected

A render setting names the white to render with. The render then does what native does for a file whose white tag
has that value: matrices, HueSatMap and camera white all follow it, on the CPU and the GPU, and `PreparedNegative`
is not changed.

## Suggested change

1. Add `XyCoord? WhiteXy = null` to `RenderSettings`. Null is today's render.
2. Give `Stage3Renderer.SelectCameraWhite` the override, and with it the four public methods that call it
   (`ResolveCameraToXyzD50`, `ResolveCameraWhite`, `ResolveWhiteXy`, `ResolveHueSatKelvin`), as an optional
   parameter after `shared`. A valid override wins over `AsShotNeutral` and `AsShotWhiteXy`. `BuildInputs` passes
   `s.WhiteXy` in its four calls.
3. Nothing else should need a change: both backends take their inputs from `BuildInputs`, so the GPU follows, and
   `GpuRenderBackend.CanRender` does not depend on the white.
4. Decide what an override means where there is no colour matrix to use it with (no profile, or a profile without
   `ColorMatrix`; today the camera-to-XYZ matrix is the identity there). Suggested: it is ignored, as the file's
   own white is. An output-referred file is the caller's business; Mige declines white balance for those.

A caller with a temperature and tint gets the chromaticity from `DngTemperature.GetXy()`, which is public, so no
second form of the setting is needed.

A smaller change that would also do, if a render setting is not wanted: a public `DngShared.Clone()` and a
`PreparedNegative.WithShared(DngShared)`. The caller then sets the white on its own copy.

## Tests

- An override equal to `Stage3Renderer.ResolveWhiteXy(profile, shared)` gives the bytes of a render without one, at
  8 and 16 bits. (When the file has `AsShotNeutral`, the white is solved from it, so equal bytes need the solved
  value to be passed back unchanged.)
- A render with override `w` gives the bytes of a render of the same data whose `DngShared` has
  `SetAsShotWhiteXy(w)` and no override. On a dual-illuminant sample, with `w` far from the as-shot white, so that
  the interpolation is tested.
- The same on a sample with a HueSatMap per illuminant.
- GPU against CPU with an override, within the tolerance the parity tests use.
- Two renders of one `PreparedNegative` with different overrides, run at the same time, each give the bytes of
  their single run.

## What Mige would do with it

`WhiteBalanceGains.For` and `WhiteBalanceGains.Apply` (the gains and the Stage 3 copy) go, and
`WhiteBalanceResolver`'s target white is passed as `RenderSettings.WhiteXy`. Mige's renders with a white balance
other than As Shot then change: that is the point, and none of them has been compared with Camera Raw yet (all 266
reference files are As Shot).
