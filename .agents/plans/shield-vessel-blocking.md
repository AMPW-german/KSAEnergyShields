# Shield vessel blocking and bomb verification

Status: proposed; implementation pending approval.

## Behavior

- Add an `Allow ordinary vessels through` checkbox to Energy Shields Preview. Default
  off so the bubble blocks inbound vessels when it has enough charge. This is a live,
  session-only setting, independent of KSArmory. Turn it on to restore current vessel
  behavior for docking or formation flight; it does not disable weapon protection.
- Use the existing local and total reserves for ordinary vessel contacts. Spend the
  kinetic energy of the inward normal component of the incoming vessel's velocity
  relative to the moving shield. A fully absorbed contact stops the inward motion
  without a bounce; tangential motion continues. An overwhelmed layer passes the
  vessel inward with reduced inward speed, where another layer can catch it.
- Ignore the shield's own vessel and allow vessels already inside to depart. Spawning
  or resizing a bubble around a vessel does not eject it. Leave terrain, stock collision
  damage, KSArmory fuze rules, paintball, and radiation behavior unchanged.

## Investigation and implementation

- [ ] Establish a baseline with the installed builds. Check that the preview reports
  beam, projectile, and blast interception as active and that paintball is off. Drop a
  store from a different vessel toward a fully charged bubble. Record the first event
  (shell entry, hull, terrain, or fuze), local and total reserve change, burst position,
  and hull damage. Compare an exterior detonation against a shielded and an unshielded
  vessel. A visible explosion alone does not establish a blast bypass.
- [ ] Follow any confirmed bomb or blast bypass through the existing shared hooks:
  KSArmory `Ksa/WeaponSystem.cs`, `Ksa/CombatDefense.cs`, `Sim/Slug.cs`, and, for an
  atmospheric front, `Ksa/BlastArrivals.cs`. Dropped stores already reach projectile
  defense; blast transmission is separate. Fix a reproduced gap at its source rather
  than routing bombs through the new stock-vessel barrier. Check that full absorption
  prevents hull effects, including the whole-craft fallback, and partial absorption
  reaches downstream damage and pressure effects only once. Preserve behavior with no
  registered provider and avoid changing the adapter contract if a fix does not need it.
- [ ] In the base mod, add vessel contact handling beside `ShieldPreview.cs` and
  extend the swept geometry in `ShieldShape.cs`. Sweep previous and current samples
  in shield-relative space at matched simulation epochs. Use a conservative vessel
  extent rather than just its center, and process nested layers from outside to inside.
  Check for a complete crossing even if both endpoints are outside. Discard stale
  samples on load, destruction, shield replacement, or other discontinuities.
- [ ] Validate a safe KSA sim-step hook against the current game assemblies before
  writing motion state. KSArmory's `AttitudeHook` and `VehicleCommand.TryShove` show
  the pre-worker mutation window; a GUI hook runs after the next solver is queued.
  Apply the response and position correction together so a fully stopped vessel
  remains outside the layer. Do not modify a solver-owned state from the GUI thread
  or debit reserve for a correction the game cannot apply. Verify loaded and on-rails
  cases before claiming coverage for both.
- [ ] Wire the checkbox and lifetime cleanup in `KSAEnergyShields/Mod.cs`. Reset
  crossing history when pass-through is toggled. Keep optional KSArmory adapter
  registration independent and document the default, toggle, and overload behavior
  in `README.md`.

## Verification

- [ ] Add focused geometry and response tests for fast crossings, vessel extent,
  a moving ellipsoid, exits and initial overlaps, glancing contact, depleted or
  nested layers, and pass-through leaving charge unchanged. Run
  `dotnet test tests/Geometry.Tests.csproj -c Release`. If KSArmory code changes,
  demonstrate the regression against the old code and run `tools/test.sh` and
  `tools/check-all.sh` from KSArmory.
- [ ] Stage a Release build with `dotnet build -c Release -p:CopyToLocalMods=false`
  and `-p:KSArmoryDll=<matching DLL>` for the integrated test. Check startup and
  unload with and without KSArmory.
- [ ] In an authorized KSA test session, fly stock craft into a charged sphere and
  a stretched bubble, repeat with the toggle on, and check that an already-inside
  craft can leave. Verify reserve and residual motion for overloaded and nested
  layers. Repeat with the HUD hidden and different sim step sizes. Separately
  exercise an armed drop, an unarmed drop, and an exterior blast; compare charge,
  actual hull effects, and an unshielded control. Record which scenarios were flown
  and any unsupported physics states.
