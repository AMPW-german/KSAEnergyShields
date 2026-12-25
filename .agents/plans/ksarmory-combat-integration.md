# KSArmory combat integration

Status: approved and implemented; in-game verification pending. This changes both mods,
not the shield renderer.

## Scope and decisions

- Protect the existing preview bubble from KSArmory's damaging optical beams, projectile
  impacts (including duds), and external blast, fragments, and their secondary structural
  effects. Cover the shared paths used by guns, missiles, rockets, and bombs, not individual
  weapon definitions. No generator parts or changes to stock KSA collisions, terrain,
  third-party damage, laser designation, or paintball behavior.
- **Capacity (recommended):** Spend the same local and total joule reserves as beams, outer
  to inner. A full stop prevents downstream damage; depletion passes residual load through.
  An all-or-nothing stop would preserve projectile behavior until a layer can pay in full,
  but would discard the existing layered absorption model.
- **Fuzes (recommended):** A stopped armed impact-fuzed round bursts at the shell under
  its existing fuze rules; a stopped inert or unarmed round does not. An armed round
  bursting at the shell can still overload it. A timed or proximity fuze that wins before
  contact still bursts outside and its effects cross the shield normally. The alternative
  is to neutralize stopped explosives without a burst, which makes explosive impacts
  cheaper for the shield to handle and bypasses fuze behavior. The protected craft's own
  outgoing rounds and explosions that originate inside a layer do not hit that layer from
  the inside; an exterior burst from the craft's own shot can still load it.
- **Radiation (recommended separate follow-up):** Structural damage from nuclear bursts
  is in scope. Prompt dose, fallout, and belts go through `DoseRateHook`/`Radioactivity`,
  not blast arrivals. Leave their dose unchanged in this pass rather than treating a
  recurring crew dose sample as deposited shield energy. Include radiation only with a
  distinct attenuation and capacity model agreed up front.
- **Compatibility (approved):** Require `CombatDefense` v1 beside `BeamDefense` v1 for
  all combat coverage. Older or absent KSArmory builds leave the bubble visual only.

## Work

- [x] **Contract:** In KSArmory `src/KSArmory/Ksa/`, add the optional provider/registration
  beside `BeamDefense.cs`. Separate side-effect-free contact queries from absorption at the
  winning contact. Return residual load and contact information to the caller. Resolve
  entries by distance, reject invalid contacts, and preserve the existing no-provider
  path. Keep KSA types out of `Sim/`; put only sweep data and resolution seams there.
- [x] **Swept impacts:** In KSArmory, trace and extend the collision flow through
  `WeaponSystem.UpdateRounds`, `Sim/RoundDriver.cs`, and the `Slug` and `Interceptor`
  paths that consume it. Compare shield contact with terrain, hull, airborne targets,
  and fuze events in the same substep; a bubble hit with no hull behind it must still
  count. Sample the shield in the same frame and epoch as the collision; do not reuse
  the beam's end-of-step pose for a substep segment. Absorb kinetic energy relative to
  the shielded craft and convert residual energy back to speed; carry the residual
  through armour, penetration, dud and direct-hit paths. Prevent a stopped round from
  reaching hull, tank, or whole-craft fallback logic. Route a shield-triggered burst
  as an exterior burst, not a confirmed hull strike, with consistent effect placement.
- [x] **Area effects:** Estimate incident pressure and fragment energy for one projected
  patch per protected craft. Use the transmission in `Sim/BlastDamage.cs` calculations
  and the residual charge for deferred `Ksa/BlastArrivals.cs` dents and shove.
- [x] **Arrival timing:** When an atmospheric front outside the fireball would cross a
  shield, defer its pressure component to the moving shell. Fragment damage retains the
  existing detonation-time sample. Later per-part arrivals do not spend reserve again.
- [x] **Optional adapter and release:** Extend `integrations/KSArmory/`,
  `ShieldPreview.cs`, `OptionalBeamAdapter.cs`, and status in `Mod.cs`. Reuse the existing
  ellipsoid and reserve model; supply a correctly timed pose and local hit direction to
  geometry and absorption without altering rendering. Register only supported APIs and
  dispose them on unload. Fix the adapter reference so the documented `KSArmoryDll`
  override actually works. Update `.github/workflows/build.yml` and packaging as needed:
  CI currently builds the base project only. Verify the final archive includes the
  adapter(s) but no KSArmory or game DLLs. Document supported version combinations and
  a smoke-test matrix in both repos.

## Verification

- [ ] Add KSArmory regression tests for first-event ordering, a shield-only crossing,
  layer overflow, a moving craft with different substep and frame epochs, and armed
  versus inert stops. For area damage, cover external versus internal bursts, vacuum
  fragments, pressure-front arrival, no double charge across multiple parts or damage
  consumers, and whole-craft fallback without a readable part tree. Confirm the tests
  would catch the old bypasses. Run `tools/test.sh` and `tools/check-all.sh` in KSArmory.
- [ ] Run `dotnet test tests/Geometry.Tests.csproj -c Release` with matching KSA
  assemblies. Build and inspect a staged Release package against the fresh KSArmory DLL
  with `CopyToLocalMods=false`. Check startup, status, reload and unload with full,
  outdated and absent KSArmory configurations.
- [ ] In an approved Kitten Space Agency test session, exercise a gun, a missile, a
  rocket, a dropped or timed explosive, and a beam. Compare charged, locally depleted,
  nested, and absent shields; check exterior pressure and fragmentation, an interior
  burst, outgoing fire, hull misses, and an unaffected nearby craft. Verify charge and
  damage outcomes with the HUD hidden and at non-default simulation step sizes.
