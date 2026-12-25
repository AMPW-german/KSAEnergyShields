# Two-sided shield surface

The surface shader currently chooses the nearest forward intersection before checking
the tint. A transparent entry patch therefore discards the whole layer for that pixel.

- [x] In `BubblePreview.cs` and `ShieldSurfacePass.cs`, collect layers inner to outer
  and draw exits outer to inner, then entries inner to outer. Keep custom markers on
  their existing single-intersection path.
- [x] In `ShieldSurface.comp`, test each selected intersection against scene depth
  and sample its own patch color. Do not composite the shared silhouette twice.
- [x] Update the README smoke test: view a stressed patch from both sides and look
  through a depleted patch toward the far wall, both with and without intervening hull.
- [x] Run the Release build, geometry suite, GLSL compilation, and SPIR-V validation.
- [ ] Confirm appearance in game when a suitable test flight is available.

Curve values, reserve behavior, and public APIs do not change. Opacity still applies
per wall; outside the bubble, an unoccluded far wall can show through a translucent
near wall.
