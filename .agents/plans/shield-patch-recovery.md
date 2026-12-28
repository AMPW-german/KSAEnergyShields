# Shield patch recovery

A patch can spend only `min(layer remaining, max(0, nominal point capacity - local debt))`.
For example, a fresh 6 TJ patch on a layer with 4 TJ left shows 4 TJ available.
Absorbed energy still drains the layer and adds debt to the impacted patch. The cap
itself does not create debt or erase existing debt.

- [x] In `ShieldReserve.cs`, share the effective-available calculation between the
  point readout and absorption. Use that availability for point stress, keeping its
  denominator at nominal point capacity. Leave total reserve and recharge rules unchanged.
- [x] In `ShieldReserve.cs`, record when each surface sample last absorbed energy,
  alongside its existing debt. Recover each sample only after its local delay, counting
  only the part of a simulation step after the delay expires. A later hit restarts the
  delay only for touched samples, including those shared by overlapping patches.
  Contacts that absorb nothing do not restart either timer.
- [x] In `Mod.cs` and `BubblePreview.cs`, add a nonnegative local recovery delay in
  simulated seconds to the new-layer settings, defaulting to 2 and allowing 0. Capture
  it when spawning the first layer or adding another, without retuning existing layers.
  Show the applied delay and cap the point readout even before the first contact.
  Preserve the working-tree capacity, layer-count, and stretch settings.
- [x] Extend `tests/ShieldReserveTests.cs` to cover availability when layer charge is
  low or empty, debt surviving the cap, delayed and zero-delay recovery, overlapping
  versus untouched samples, and independent global recharge. Update the README's patch
  behavior and check it against the working-tree defaults.
- [x] Run `dotnet test tests/Geometry.Tests.csproj -c Release` and
  `dotnet build KSAEnergyShields/KSAEnergyShields.csproj -c Release -p:CopyToLocalMods=false`
  with the local KSA assemblies, then run `git diff --check`.
- [ ] Check the new-layer setting and readout in KSA. Not run in this session.
