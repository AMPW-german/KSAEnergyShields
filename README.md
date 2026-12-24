# KSAEnergyShields

A Kitten Space Agency mod.

A [Kitten Space Agency](https://kittenspaceagency.com) (KSA) code mod built on
[KSAModTools](https://github.com/AMPW-german/KSAModTools) and
[StarMap](https://github.com/StarMapLoader/StarMap).

## Layout

- `KSAEnergyShields/KSAEnergyShields.csproj` — the mod project (imports `tooling/msbuild/KsaMod.props` / `KsaMod.targets`)
- `KSAEnergyShields/Mod.cs` — StarMap entry point and bubble preview controls
- `KSAEnergyShields/BubblePreview.cs` — world-space shield shell and energy-scaled beam-hit markers
- `integrations/KSArmory/` — beam adapter assembly bundled inside the Energy Shields mod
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

The build requires a KSArmory DLL with BeamDefense API v1. It packages the mod into
`Release/KSAEnergyShields/` and copies it into your local KSA mods folder automatically.

## Bubble smoke test

Build with `dotnet build -c Release -p:CopyToLocalMods=false -p:KSArmoryDll=/path/to/KSArmory.dll`
to stage the mod under `Release/KSAEnergyShields/` without replacing the installed copy. Enable the mod in a KSA
profile launched through StarMap. In flight, open **Energy Shields Preview** and click
**Spawn bubble on controlled craft**. At `1.0x` the bubble is spherical. To preview an oval,
increase **Bubble stretch along craft X** before spawning. The translucent blue shell
and wire contour should stay around the original craft and the oval's long axis should rotate with it.
Click **Remove bubble**
to clear it, or leave flight and verify that a disposed craft's bubble does not reappear.

When KSArmory is disabled or unavailable at runtime, this preview is visual only. The shell
and contour are drawn in world space.
Contour tessellation follows projected size so close views stay smooth without fixed high polygon
counts at a distance. It uses no generator part or KSA collider. Reentry protection
is deferred until a usable KSA heating model exists.

## Beam interception smoke test

Supply a KSArmory DLL that includes the `BeamDefense` API to build the complete test package:

```sh
dotnet build -c Release -p:CopyToLocalMods=false -p:KSArmoryDll=/path/to/KSArmory.dll
```

Enable KSArmory and KSAEnergyShields in the same StarMap profile. The adapter is part of
KSAEnergyShields; disable or remove the old `KSAEnergyShields.KSArmory` mod if present.
KSArmory is an optional StarMap dependency, and the preview panel reports whether interception
is active. The adapter is required at build time but only activates when KSArmory is loaded
at runtime.

Spawn the bubble while controlling the target craft, then switch to a second craft with a
YAL-1 turret. With paintball off and the simulation running, use the weapon's **FIRE** control,
not the laser-designator control.

1. Aim just clear of the hull but through the bubble. A blue point should mark the
   contact and grow as it absorbs energy. Move the beam fully clear and check it stops draining.
2. Use **Add outer layer**, then hold the beam at one point through the stack. The outer layer
   should spend its point reserve first, then pass some exposure to the inner layer even if
   it still has total charge. Sweeping to a fresh area should let the outer layer absorb again.
3. Stop firing and watch the layers recover in simulated time. Pause to check that recharge
   stops. Designation alone must not drain charge. With KSArmory disabled, the preview should
   still spawn and report visual-only mode.
4. Replace the sphere with an oval at `2.0x` or more. Aim into the extended end at a spot the
   sphere would not cover. The hit marker should appear on the stretched shell.
5. Hold the beam at the first contact and verify its marker grows as more energy is absorbed.
   Use the highlight RGB sliders to change its color.

The preview supports up to four nested layers on one craft. A stack shares one shape
(sphere or an oval stretched along craft X), so its layers stay nested as the craft rotates.
Point patches represent the same fraction of actual surface area on either shape. Each new layer has
10 MJ total capacity and 3 MJ around a contact, within the selected **New layer patch area**
(1–100% of its surface). The readout shows the point reserve at each layer's most recent
contact. Local depletion halves every 8 simulated seconds; the total reserve recharges at
0.5 MJ per simulated second after 2 seconds without absorption. These are test values.
Only damaging optical beams are wired in; projectile hits, blast, generator parts, and
depth-tested production rendering are not implemented yet. Spherical layers use KSA's world-space
gizmo sphere; stretched layers use an adaptively tessellated world-space wire contour.

## CI

`.github/workflows/build.yml` ships with automatic triggers disabled
(`workflow_dispatch` only) so it does nothing until secrets are configured.
To enable it, uncomment the `push`/`pull_request` triggers and set up:

| Secret / variable | Purpose |
| --- | --- |
| `KSADLLRepo` (secret) | `owner/repo` of a private KSA DLL snapshot repo (game DLLs + `ksa-versions.csv` + `KsaNuGet.props`; KSAModTools' `scripts/update_ksa_dlls.py` generates one) |
| `KSA_DLL_TOKEN` (secret) | PAT with read access to that repo — simpler alternative to the App below |
| `APP_ID` + `APP_PRIVATE_KEY` (secrets) | GitHub App credentials for the DLL repo, alternative to `KSA_DLL_TOKEN` |
| `SPACEDOCKUSERNAME` (variable) | your SpaceDock username |
| `SPACEDOCKAUTH` (secret) | your SpaceDock API token |
| `SPACEDOCK_ID` | set in `build.yml` — your mod's SpaceDock ID |

On pushes to `main` that change `VersionPrefix`, the workflow also publishes a
GitHub release and uploads the package to SpaceDock.

Generated from [KSAModTemplate](https://github.com/AMPW-german/KSAModTemplate).
