# KSAEnergyShields

Part-backed energy shields and a separate developer preview for Kitten Space Agency.

A [Kitten Space Agency](https://kittenspaceagency.com) (KSA) code mod built on
[KSAModTools](https://github.com/AMPW-german/KSAModTools) and
[StarMap](https://github.com/StarMapLoader/StarMap).

## Layout

- `KSAEnergyShields/KSAEnergyShields.csproj` — the mod project (imports `tooling/msbuild/KsaMod.props` / `KsaMod.targets`)
- `KSAEnergyShields/Mod.cs` — StarMap entry point and bubble preview controls
- `KSAEnergyShields/BubblePreview.cs` — craft-attached preview and hit animation host
- `KSAEnergyShields/ShieldSurface.comp` — translucent, depth-aware sphere and ellipsoid rendering
- `integrations/KSArmory/` — optional combat adapter bundled inside the Energy Shields mod
- [Architecture plan](docs/PERRY-RHODAN-MOD-PLAN.md) — layered shields, KSArmory interoperability, and Perry Rhodan content
- `tooling/` — KSAModTools submodule (MSBuild props/targets and CI actions)
- `.github/workflows/build.yml` — CI: builds, packages and releases the mod

## Build locally

Requires the .NET 10 SDK and the KSA game files — either a local install
(default `C:\Program Files\Kitten Space Agency`, override with `KSA_DIR` /
`KSADir`) or a KSADLLs snapshot via `KSA_DLL_REPO_DIR` with
`UseKsaNuGetPackages=true`. StarMap.API is referenced from a StarMap install
in your KSA mods folder (`StarMap/StarMap.API.dll`, override with `KSA_MODS_DIR`).

```sh
dotnet build -c Release -p:KSArmoryDll=/path/to/KSArmory.dll
```

The build requires a KSArmory DLL with `CombatDefense` v1, `BeamDefense` v1, and `IAreaCombatDefense`. It packages the mod into
`Release/KSAEnergyShields/` and copies it into your local KSA mods folder automatically.
Set `CopyToLocalMods=false` to skip installation, or set `ModPackageDirectory` to
stage the complete package in a different directory without replacing the default package.
The release workflow uses the latest KSArmory release, so publish a KSArmory build
with `IAreaCombatDefense` before releasing this adapter.

## Powered shield generators

Find **Compact Radial Shield Generator** (800 W, 39 kg) and **Frigate Shield Ring**
(6 kW, 785 kg; 2 m profile, 0.50 m stack length) under **Shield Generators**.
Debug builds also include a two-slot ring. Install a battery and a source of
electricity, then enable the generator in its part info. New generators default off.
Resume simulation after enabling it; each slot reports the last settled power status and
draw in the generator panel. A brownout means the connected batteries did not pay the
full upkeep. An insufficient-capacity warning means the requested geometry exceeds
the enabled generators' power caps even with charged batteries.

- Each slot owns an independent layer or contributes to a group. Create a group
  from an existing layer or join it from another part. A group is one bubble and
  pays one upkeep bill. All slots on the same part share its electrical cap.
- New independent layers fit outside the current stack. Edit size, X/Y/Z stretch,
  and position together; the panel previews semiaxes, area, upkeep and each
  contributor's share. An outer layer must clear the inner layer by at least
  0.10 m on every axis. Leaving a group opens a draft for just that slot.
- Upkeep is 2 W per square metre of actual shell area unless the part definition
  overrides it. The field stays offline if it cannot pay maintenance in full.
  Extra draw buys actual absorption, at 1,000 shield joules per electric joule by
  default. An online field can still pass through unpaid load. No charge is stored
  in a generator or patch.
- Part shields debit aerodynamic pressure loads during unconstrained KSA
  integration. Atmospheric drag and structural pressure use the paid reduction;
  pressure that remains reaches the craft. Constrained aerodynamic pressure and
  thermal reentry are unsupported.
- Radiation and optional KSArmory interception reserve electricity against measured
  battery charge and unused generator headroom from the last settled resource
  interval. The reservation is debited at the next positive solver commit. No
  predicted generation is credited. If other consumers empty the circuit first,
  the panel reports the unpaid amount and deferred protection is suspended for the
  new interval. Protection already returned cannot be undone.
- Enabled intent, slot assignments, shape and profile overrides are saved; power
  budgets and visual stress are not. A shared layer's profile travels with its
  members. Docking can leave overlapping layers that must be resized or reordered;
  undocked craft draw only from their own electrical networks.

Part definitions use a `ShieldGenerator` component with a required case-sensitive
`HitAnimationId` and positive `<MaxPower W="..." />`. `KSAEnergyShields.Default`
selects the built-in effect. Unknown animation IDs fall back with a warning.
The XML Main curve samples remaining interval headroom against gross accessible
cap; Hit samples paid electrical load utilization, not battery charge. Both accept
strictly ascending `Point` elements with `X`, `R`, `G`, `B`, and `A` in `[0,1]`,
including configurable alpha at the 0 endpoint. See the
[generator plan](.agents/plans/shield-generator-parts.md) for the full format.

### Powered part smoke test

Check both attachment types in the editor, then launch with no optional adapter.
Save and reload while enabled and grouped. With generation off, compare the battery
delta against the part-info draw over a known simulated interval. Pause, then
resume or warp, and check that the empty battery drops the shell until power is
restored. Test two independent layers, then group them and verify only one upkeep
bill; undock a member and check that the two craft no longer share a circuit. In
unconstrained flight, enable pressure absorption and compare paid work and residual
loads against the disabled case. Where the Radiation rule is enabled, compare
crew/avionics dose and the deferred draw for the same exposure with the parts
enabled and disabled. Check radiation in the standalone profile and interception
in a profile with the optional adapter. Render a powered stack of more than eight layers;
unlike the developer preview, powered layers have no fixed gameplay cap.

## Developer bubble smoke test

Build with `dotnet build -c Release -p:CopyToLocalMods=false -p:KSArmoryDll=/path/to/KSArmory.dll`
to stage the mod under `Release/KSAEnergyShields/` without replacing the installed copy. Enable the mod in a KSA
profile launched through StarMap. In flight, open **Energy Shields Preview** and click
**Spawn bubble on [craft]**. Each vehicle can have its own bubble and shield charge. At `1.0x`
the bubble is spherical. Set the new-bubble stretch before spawning, then expand that craft's
shield entry to edit its shape or add layers. Orbit the camera and move it through the shell:
its rim should stay smooth, the craft should remain visible under the tint, and from inside the
far wall should still be visible where the hull does not occlude it.
Open **Main color curve** and change the full-charge RGBA to check that alpha `0` hides
the shell and alpha `1` makes it opaque. Repeat with a stretched layer and with the HUD
hidden. The oval's long axis should rotate with the craft. Spawn bubbles on two vehicles and
verify both remain active; remove one and confirm the other's shield remains. Leave flight and
verify that a disposed craft's bubble does not reappear.

When KSArmory is disabled or unavailable at runtime, combat interception is unavailable but
dynamic-pressure shielding remains active. Set **New bubble dynamic pressure absorption**
before spawning, or edit the percentage on an existing shield. The setting is 0–100% of
dynamic pressure; blocked airflow spends layer reserve and adds drag opposite the flight
direction. Atmospheric density and static pressure are left to KSA, so they still vary normally.
The reduced pressure is also used for KSA's structural dynamic-pressure limit.
The shield preview remains visual and uses no generator part or KSA collider. Thermal reentry
protection is deferred until a usable KSA heating model exists.

For each physics step, the shield spends 1% of the absorbed share of
`q × projected area × speed × dt`, while applying `q × projected area` drag scaled by the full
absorbed share. A depleted reserve passes the unabsorbed dynamic pressure through to the craft.

## Preview radiation shielding

When KSA's Radiation simulation rule is enabled, bubbles automatically block all modeled
radiation dose to their own craft's crew and avionics while they can pay for it. This includes
stellar and cosmic radiation, belts, particle events, and any dose another mod adds to KSA's
sampler. It does not require KSArmory and does not alter the ambient radiation field, stock
radiation gauges, or other craft.

KSA provides dose rather than incident particle energy. In **Energy Shields Preview**,
set **Radiation power (MJ / (s * Sv))** to a positive value (default `1`). It applies to
all bubbles for the current mod session. Power scales with the unshielded dose expected
over a fixed one-second reference: at the default, a field of `0.001 Sv/s` costs
`0.001 MJ/s` (1 kW). The mod integrates that power over simulated time, so splitting the
same dose into more updates does not increase the energy bill, nor does carrying more crew.

Charge is drawn from the outermost layer inward, even without crew. Radiation uses total
reserve, not point patches or hardening. If the stack can't pay in full, the unpaid fraction
passes through to KSA's normal hull shielding and dose handling. It does not undo dose
already received. The preview panel displays the latest passed fraction and energy spent.

To smoke-test it, spawn a bubble while flying through an active radiation belt with the
Radiation rule enabled. With charge available, the ambient gauge should keep reading
nonzero, the bubble should report 0% passed, and crew and avionics dose should stop rising.
Pause and confirm charge stops changing. Resume, then remove the bubble or exhaust its stack
and verify dose can accumulate again. Repeat without KSArmory enabled.

## Preview color curves

The **Main color curve** and **Hit color curve** map remaining charge to RGBA. Add or remove
interior points to change the number of linear segments. Each point has a color editor;
interior points also have a charge slider. Empty points have fixed zero alpha. Edits apply
immediately and carry over to new bubbles during the session.

Each layer samples both curves at its total remaining charge. The default hit effect samples
those same curves at the contact's local remaining charge. The two sampled colors
contribute RGB in proportion to their alphas, and the sum of
their alphas, capped at `1`, sets the opacity. By default, Main is blue with `0.30` alpha at
full charge; Hit is orange with alpha `1` at 10% remaining and `0` at empty and full.
Default patches stay centered on their contacts. On stretched shields, the footprint
and fade contours are circular in the stretched patch map. The radius is fitted to the
requested surface area. A charged patch fades from its local hit tint across the whole
footprint, and overlapping tints blend in premultiplied color. On spherical shields,
the original fade and strongest-hit overlap rule are unchanged. A depleted patch keeps
a fully transparent core and a feathered edge, even over another patch. Each wall
uses its own charge and opacity, so a gap can reveal another layer or the opposite wall
where the hull does not block it. The reserve uses its original equal-area patches.

## Custom hit animations

A StarMap mod can reference `KSAEnergyShields.dll` and declare an assembly import:

```toml
[[StarMap.ModDependencies]]
ModId = "KSAEnergyShields"
ImportedAssemblies = ["KSAEnergyShields"]
```

Implement `IShieldHitAnimation` and call
`ShieldPreview.RegisterHitAnimation("YourMod.YourEffect", craft => new YourEffect())`
from the mod's all-mods-loaded hook. Keep the returned registration and dispose it on
unload. Pick the registered effect under **New bubble hit animation** before spawning.
Registration and disposal belong on the main thread. Each bubble gets its own effect
instance; unregistering prevents new instances but does not change a spawned bubble.

`Draw` receives a frame for each live hit, with its craft-local and camera-relative
positions in metres, outward normal in the render frame, merged absorbed joules, layer
radius, real-time age and the Main curve's full-charge tint. `LifetimeSeconds` sets how long an
unrefreshed hit remains available (up to 60 seconds). Use the supplied canvas during
`Draw` to submit zero or more translucent world-space markers; do not retain it.
Powered part templates select the same registered IDs via `HitAnimationId`. In that
path the hit age is simulated time and the capacity field is a visual work reference,
not a stored reserve.

## Preview KSArmory interception

Supply a KSArmory DLL that includes both defense APIs to build the complete test package:

```sh
dotnet build -c Release -p:CopyToLocalMods=false -p:KSArmoryDll=/path/to/KSArmory.dll
```

Enable KSArmory and KSAEnergyShields in the same StarMap profile. The adapter is part of
KSAEnergyShields; disable or remove the old `KSAEnergyShields.KSArmory` mod if present.
KSArmory is an optional StarMap dependency. With no KSArmory, or an older build without
the area-defense interface, the bubble still supports radiation and dynamic pressure,
but combat interception is unavailable. The preview panel reports the available combat support.

Charged layers absorb damaging beams, incoming projectiles, and external blast and
fragments. Each layer spends reserve before passing the remainder inward. A projectile
that gets through retains only its remaining kinetic energy.
An armed explosive stopped on contact detonates just outside the layer; an inert or
unarmed round stops without a burst. The blast has to spend the shield's remaining
charge separately. Outgoing projectiles, laser designation, paintball, and stock collisions
do not spend shield charge. Radiation dose, including fallout when supplied to KSA's sampler,
is handled separately by radiation shielding.

Area effects are sampled over the exposed shield surface, not treated as a point.
A footprint no larger than the configured patch uses both local and total capacity.
A broader footprint spends total layer capacity only and does not create a patch.
Existing hardened zones reduce the reserve cost only for the portion they overlap.
The layer readout shows the latest footprint, blocked energy, and charge spent.

An enclosing shield also protects other craft whose exterior part bounds lie fully inside
it. It is charged once per burst component, not once per craft. A burst originating inside
a layer bypasses that layer. Partially enclosed craft and craft outside but behind the shield
do not get cover from it. Fragments, fireballs, and effects without a propagating air front
are judged at detonation. Outside the fireball, an atmospheric pressure front spends
reserve as it reaches each moving layer, including layers owned by an enclosed craft.
Later layers, dents, and shove use the residual pressure even if an earlier layer was
depleted.

### Smoke test

Spawn the bubble while controlling the target craft, then switch to a second craft with a
YAL-1 turret. With paintball off and the simulation running, use the weapon's **FIRE** control,
not the laser-designator control.

1. Aim just clear of the hull but through the bubble. Compare the point patch and shell with
   their respective reserve readouts: each should show the curve values for its own charge.
   Move the beam fully clear and check it stops draining.
2. Use **Add outer layer**, then hold the beam at one point through the stack. The outer layer
   should spend its point reserve first, then pass some exposure to the inner layer even if
   it still has total charge. Sweeping to a fresh area should let the outer layer absorb again.
3. Stop firing and watch the layers recover in simulated time. Pause to check that recharge
   stops. Designation alone must not drain charge. With KSArmory disabled, the preview should
   still spawn and report that combat interception is unavailable.
4. Set **New layer patch area** to 50% and spawn a thin, stretched shield. Check that
   the patch on the flank and the patch near the extended end each span roughly half
   the shell, with tint fading equally far in both stretched map directions. Orbit
   the view to check that the zone stays fixed on the surface.
5. Make the shell opaque at its current charge. On three layers, line up exhausted
   patches and look through their cores; any intact wall behind them should still be visible
   where the hull does not occlude it. Overlap patches at different local charges and check
   that the tints blend on a stretched shield with no fill inside depleted cores. Repeat contacts at one
   spot and check that its core stays clear until recovery. Add, edit, and remove points in
   both curves and check that the appearance updates without respawning the bubble.
6. Fire a gun through an extended end of the bubble with clear space behind it, then at
   the hull. Check that the bubble stops both shots before the hull is touched. Add a
   second layer and repeat at a depleted spot to check that the remaining load reaches it.
7. Test a guided missile and an unguided rocket or dropped bomb. Compare a shield impact
   with a timed or proximity burst outside the bubble. Check the reserve, hull damage,
   and adjacent unshielded craft on the same blast. Repeat with paintball on and with
   an outgoing shot from the shielded craft.
8. In air, detonate a charge outside the fireball range of a moving shielded craft.
   Check that the pressure drains charge when the front reaches the craft, not at
   detonation, and that the subsequent hull dents do not drain it again. Repeat with
   nuclear cloud visuals disabled.
9. Put a second craft fully inside the bubble. Compare shield drain with and without
   the guest for the same outside burst, then try an inside burst and a guest leaving
   before a deferred front arrives. Use the footprint and debit readouts to compare
   close effects and broad fronts with the same patch size.

The preview supports up to eight nested layers on one craft. A stack shares one shape
(a sphere or an ellipsoid with independent stretches along craft X, Y and Z), so its layers
stay nested as the craft rotates.
Point patches represent the same fraction of actual surface area on either shape. Each new layer has
10 MJ total capacity and 3 MJ nominal capacity around a contact, within the selected
**New layer patch area** (1–100% of its surface). The readout shows the energy available
at each layer's most recent contact, capped by the layer's remaining energy. Hits still
deplete the local patch as well as the layer when they fit within a patch.

**New layer hardening delay** and **ramp** each default to 0.5 simulated seconds.
A localized hit that is blocked starts a zone; repeat hits keep it active without
restarting the ramp. Hardening ends after 2 simulated seconds without a blocked
localized hit in that zone. The **hardened damage multiplier** defaults to `0.75`:
at full hardening the zone spends 0.75 MJ of reserve to block 1 MJ of incoming energy.
For a localized zone, the reduction is strongest at the contact and fades to zero at the
edge with the same radial falloff as the hit tint, measured after stretching the
patch map.

**New layer patch recovery delay** defaults to 2 simulated seconds, or set it to 0 for
immediate local recovery. Each hit that absorbs energy restarts the delay only in the
affected area. After the delay, local depletion halves every 8 simulated seconds.
Separately, the total reserve recharges at 0.5 MJ per simulated second after 2 seconds
without absorption. Capacity and recharge are test values; pressure shielding spends
`q × projected area × speed × dt × absorption fraction × 0.01`. The 0.01 factor is a
game-balance discount on shield energy only; the pressure reduction and resulting drag
remain at the selected percentage. At 200 m/s, 1.2 kg/m³ and 80 m², full absorption costs
76.8 kJ per 20 ms step instead of the physical-work estimate of 7.68 MJ; at 1% absorption,
that is 768 J per step, so a 10 MJ reserve lasts about 4.3 minutes under those conditions.
The developer preview cannot spawn on a vessel with powered generator parts.

## CI

`.github/workflows/build.yml` ships with automatic triggers disabled
(`workflow_dispatch` only) so it does nothing until secrets are configured.
To enable it, uncomment the `push`/`pull_request` triggers and set up:

| Secret / variable | Purpose |
| --- | --- |
| `KSADLLRepo` (secret) | `owner/repo` of a private KSA DLL snapshot repo (game DLLs + `ksa-versions.csv` + `KsaNuGet.props`; KSAModTools' `scripts/update_ksa_dlls.py` generates one) |
| `KSA_DLL_TOKEN` (secret) | PAT with read access to that repo — simpler alternative to the App below |
| `APP_ID` + `APP_PRIVATE_KEY` (secrets) | GitHub App credentials for the DLL repo, alternative to `KSA_DLL_TOKEN` |
| `KSARMORY_RELEASE_OWNER` (variable, optional) | GitHub owner of the `KSArmory` repository whose latest release supplies `KSArmory.dll`; defaults to `LaurensDeV`. The release must include the defense APIs. |
| `SPACEDOCKUSERNAME` (variable) | your SpaceDock username |
| `SPACEDOCKAUTH` (secret) | your SpaceDock API token |
| `SPACEDOCK_ID` | set in `build.yml` — your mod's SpaceDock ID |

On pushes to `main` that change `VersionPrefix`, the workflow also publishes a
GitHub release and uploads the package to SpaceDock.

Generated from [KSAModTemplate](https://github.com/AMPW-german/KSAModTemplate).
