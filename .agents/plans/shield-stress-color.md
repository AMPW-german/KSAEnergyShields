# Shield RGBA curves

The Main and Hit curves both map remaining charge to RGBA. A point patch samples both
curves using its local reserve; the rest of the shell samples both using total layer
reserve. The two scopes share the exact same curves and blend, with no opacity multiplier
for either scope. Equal remaining fractions produce equal RGBA before rim shading and
silhouette coverage.

- [x] Add a testable `ShieldColorCurve` that interpolates all four channels linearly
  between charge-sorted control points. Default Main to blue with alpha `0` at empty and
  `0.30` at full; default Hit to warm orange with alpha `0` at empty, `1` at `0.10` charge,
  and `0` at full. Blend RGB in proportion to the two sampled alphas, and use their sum
  capped at one for the output alpha. A transparent sample contributes no color, and
  two transparent samples leave a gap.
- [x] In `Mod.cs`, replace the old RGB and Bubble opacity controls with two live curve
  editors. Each row edits remaining charge and RGBA. Keep editable-color endpoints fixed
  at empty and full; allow adding, moving, and removing interior points to change the
  number of segments. Keep positions distinct and sorted, and initialize an added point
  from the existing interpolation so adding it alone doesn't change the appearance. Apply
  edits immediately to the active preview and retain them for new bubbles in the same
  session; do not add persistence or change the public custom-animation API.
- [x] In `BubblePreview.cs`, `ShieldSurfacePass.cs`, and `ShieldSurface.comp`, select the
  point or layer appearance before compositing. Evaluate the curves on the CPU; the shader
  consumes the resulting colors, not the editor points. Where point patches overlap, pick
  the patch with the least charge. Composite once per layer so a zero-alpha patch reveals
  the scene or layers behind it, even when the surrounding shell is opaque. Pass the existing
  bounded patch list through a per-frame shader buffer rather than expanding push constants.
  Preserve depth tests, silhouette coverage, nested layer ordering, and custom marker
  rendering. Custom animations keep receiving the Main curve's full-charge tint as their
  `HighlightColour`, with the existing opaque marker payload alpha.
- [x] Add tests for exact knots, interpolation across multiple segments with varying
  RGBA channels, and proportional blending including transparent and saturated results.
  Verify both scopes feed the same evaluator without multipliers. Run
  `dotnet test tests/Geometry.Tests.csproj -c Release`,
  `dotnet build KSAEnergyShields/KSAEnergyShields.csproj -c Release -p:CopyToLocalMods=false`,
  shader validation if available, and `git diff --check`.
- [x] Update the README and smoke test to cover adding, editing, and removing points,
  independent point and layer sampling, and an empty patch against an opaque shell.
- [ ] Verify the visuals in a test flight. The Release build, geometry tests, and shader
  compilation pass, but the game was not launched.
