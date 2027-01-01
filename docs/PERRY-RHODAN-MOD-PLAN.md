# Perry Rhodan for KSA: mod architecture plan

## Recommendation

Ship **Energy Shields** as a standalone KSA mod with a conventional generator and a reusable
shield runtime. The **Perry Rhodan mod** supplies HÜ and Paratron generators as content for that
runtime, plus its own weapons. HÜ and Paratron fields differ in capacity and presentation, not
in how they absorb loads, pay upkeep, overload, or interact with supported inputs. Other packs can use
the same runtime for shields unrelated to Perry Rhodan, including reentry protection.

Add only a small, setting-neutral interoperability layer to **KSArmory**: a way to consult
an external defense before applying combat damage and a supported path for external weapons to
submit impacts. Use the existing weapon-pack format where it fits. Neither KSArmory nor Energy
Shields should know what an HÜ shield is, and neither should depend on the other to load.

## Who owns what

| Owner | Responsibilities | Does not own |
| --- | --- | --- |
| KSA | Load parts and assets; provide craft pose and lifecycle; simulate stock flight and heating; render the world. | Third-party shield policies or weapon profiles. |
| Energy Shields | Ship conventional generator parts and a data-driven profile format. Own field geometry, layers, electrical accounting, overload, patch stress, controls and feedback. Integrate paid loads only where the resource phase is verified. | Perry Rhodan lore, weapon logic, or hull damage. |
| KSArmory | Discover weapon definitions; provide existing aiming, mounts and firing behavior where it fits; resolve combat impacts and part damage. Publish the defense and external-impact interfaces. | Shield state, reentry protection, or setting-specific content. |
| Perry Rhodan mod | Ship HÜ and Paratron profiles, generator assets and effects. Own the fictional weapons' firing rules and presentation; use KSArmory for shared combat handling. | A second shield runtime, per-variant shield rules, or a second hull-damage system. |

KSA loads ordinary content through its asset system. StarMap runs the shield runtime and weapon
extensions. Energy Shields declares KSArmory as an optional StarMap dependency and bundles the
combat adapter in the same mod package. Only load the adapter assembly when the imported
KSArmory assembly provides the supported API, so the shield runtime can start without it.
In the Perry Rhodan package, keep shield and weapon content independently loadable so a
missing combat dependency does not disable compatible shield content, or vice versa.

| Installation | Expected behavior |
| --- | --- |
| KSA without StarMap | The custom generator template and save elements are not registered. |
| Energy Shields without KSArmory | Conventional generators render and handle paid pressure loads and deferred radiation shielding in supported phases. |
| KSArmory without Energy Shields | Existing weapons and damage behave as before. Perry Rhodan weapons can still work if their KSArmory requirements are met. |
| Energy Shields and KSArmory, without Perry Rhodan | The preview intercepts supported contacts through its test reserve. Powered parts intercept through a bounded reservation on the vessel's electrical network. |
| All three mods (target) | Conventional, HÜ and Paratron generators share the same rules and can be mixed in layers. Perry Rhodan and KSArmory weapons use the same combat pipeline. |

## Shared shield behavior

| Shield | Content owner | Profile |
| --- | --- | --- |
| Conventional energy shield | Energy Shields | Baseline capacity and a pale shimmer with local impact ripples. |
| HÜ shield (Hochüberladungsschirm) | Perry Rhodan | A five-dimensional overload field in the lore, with its own capacity and greenish presentation. |
| Paratron shield | Perry Rhodan | A five-dimensional field in the lore, with its own capacity and a blue field that shows localized structural rifts on impact. The rifts are visual feedback, not terrain damage or secondary attacks. |

**Powered layers.** Each slot claims one nested layer; a group shares one geometry, upkeep
bill and profile. Upkeep is paid outside-in from the KSA battery updater before any load.
Each generator has one cap ledger per authoritative substep shared across its slots. Only
actual electrical debits buy aerodynamic absorption. Out-of-phase loads use bounded
reservations instead. Patches carry normalized visual stress and timed hardening, not
charge. Load outside the payable amount passes inward. Instantaneous contacts share
the lesser of the authoritative substep and 20 ms per generator, not per contact.

**Developer preview.** The preview has finite layer and patch reserves, recharge and local
recovery and is unavailable on craft with generator parts. Its area-contact handling can
cover a fully enclosed craft without paying a second time. Neither reserve capacity nor
preview area interception is a capability of powered parts.

**Reentry is a separate input to the same runtime.** A KSA-facing thermal adapter should reduce
the supported aerodynamic heat load before it reaches covered parts, using the same layered
capacity rules. It does not route through KSArmory, change drag, or cool an already hot part.
Account for a heating interval once, not once at full strength for each covered part, and leave
unabsorbed heat to KSA. Verify which KSA heating path can be intercepted before promising
reentry protection; if no reliable integration exists, report it as unavailable rather than
presenting a visual effect as protection. A production adapter must debit through the same
vessel battery updater before returning an absorption result.

### KSA resource boundary

`VehicleUpdateState.UpdateModules` runs stock generation and consumption on new battery states.
The generator postfix pays upkeep on those same writable states. Full physics runs module
jobs before dispatching `RunUnconstrainedVehicleStep`; that job scopes the vessel updater
and authoritative substep for Verlet/RK8. Aerodynamic pressure is settled once at integrator
entry, before derivative callbacks, and the structural peak keeps any earlier unprotected
substep and ocean pressure. Neither readers nor the ledger retain a battery span. Analytic
motion and constrained jobs can pay upkeep but do not claim pressure protection.

`Vehicle.UpdatePerFrameData` samples crew/avionics dose after solver application, and
the optional adapter resolves contacts outside integration. These callers synchronously
reserve against measured battery charge immediately before the just-finished
`PartTree.UpdateFromTaskResults` commit. The measured charge is copied, never mutated by
those callers. Generators attached to the same battery compete for the same copied balance.
Radiation and continuous beams use residual headroom from the last authoritative
resource substep, not unused capacity from past substeps; radiation covers only that
part of a longer dose sample. Instantaneous contacts use the same ledger and its
shared impulse limit. Area-effect tokens identify the same shell across samples so the
adapter can deduplicate loads for enclosed craft.

Settling runs before `UpdateBulkStates` on the next positive solver commit, after
the KSA solver has finished stock draws and synchronous shield loads. An unpaid
reservation is reported as a brownout and prevents new reservations for that interval;
there is no retry, and already applied protection cannot be retroactively withdrawn.
Unused allowance expires, a paused frame does not open a fresh account, and a change
of vessel topology or circuit version invalidates reservations rather than billing a
different vessel. This trace is from the installed KSA assemblies; runtime flight
acceptance and large-stack profiling remain separate checks.

## Shield geometry and colliders

Use **query-only shield colliders** if they help with geometric intersection, but keep them
behind the Energy Shields defense interface. The preview intersects sphere and
triaxially stretched ellipsoid envelopes analytically. Map surface directions into an equal-area
sphere before sampling point capacity, so patch percentages apply to the ellipsoid's actual
surface area. Neighborhoods use that map, not exact ellipsoid geodesic distance. Later,
use an accelerated surface query for a contour
shield: a closed envelope close to the outer hull, with enough clearance to avoid coincident
hull and shield hits. These are two implementations of the same query, not two new combat
target types. Energy Shields owns the geometry and can rebuild a contour when the craft
configuration changes without charging for geometric queries.

| Approach | What it buys or costs |
| --- | --- |
| Normal KSA colliders with a shield-only filter | Potential reuse of collision queries, but only if the supported build exposes suitable filtering. KSArmory currently casts against parts explicitly in multiple paths, so adding a collider would not automatically cover bullets, beams or blast. It also risks interference with stock collision or picking and ties shielding to KSA internals. Do not use this as the default. |
| Shield-only geometry queried by the combat adapter | Provides collider-style intersections without a KSA physics body, part-health entry, or physical response. The tradeoff is that each supported attack path must explicitly call the defense interface and respect its result. The same shield geometry and capacity state are available to the separate reentry adapter. |

A shield update method applies committed loads and updates field state. Only the developer
preview recharges reserves. A geometric query must not spend capacity.
Targeting previews, repeated casts and effect rendering should be able to ask for contact
without changing the shield. Commit each resolved load once; never register shield capacity as
part health in KSArmory.

**Keep the combat interface shape-independent from day one.** Queries describe the attack
path and simulation time. The shield provider can return ordered surface contacts with a
distance along the path, contact point, outward normal and opaque layer or contact reference.
The consumer compares those contacts with the nearest applicable hull or terrain hit; a shield
can be hit even when the same path would miss the hull. For area loads, pass their origin and
coverage through the same defense boundary rather than forcing them into a single point
contact. Committing a load returns what was absorbed and what remains. KSArmory does not
receive radii, mesh triangles, patch indices or shield capacity internals. Validate this
boundary with a simple non-ellipsoidal test surface before treating it as stable. That tests
whether contour support needs more information without committing to a full contour generator.

## Shield rendering

The preview composites analytic spheres and ellipsoids after KSA finishes scene, exhaust and
sunbloom composition, but before overall bloom. It scales KSA's lens-flare ghost and bent-orb
multipliers by the transmission along the camera-to-sun ray, without changing its sun glow. Exhaust
in front of the shell stays bright and blooms normally; exhaust behind it is attenuated by shield
opacity before bloom. The pass tests scene depth and only the exhaust-pass plume depths rendered
this frame, since KSA leaves skipped tiers untouched. KSA's `UpdateShaderPass` overwrites flare
buffer data from renderer settings, so the hook scales the ghost/bent multipliers only around that
write and restores them afterward. The same surface is visible from both sides and requires no
tessellation.
For hit visuals, `BubblePreview` owns contact tracking and delegates drawing to an injected
`IShieldHitAnimation`; later a part template can select that implementation instead of
deriving another preview class. See the README for the StarMap registration contract.
Contour shields still need smooth surface normals and detail chosen by projected silhouette
error. Render detail must never change collision geometry, patch area or which layer absorbs a hit.

## Weapons: reuse KSArmory where the behavior actually matches

| Weapon | First gameplay interpretation | Division of work |
| --- | --- | --- |
| **Impulsstrahler** | Discrete fictional energy pulses; the first weapon to validate pack integration. | Reuse mount and firing controls. Perry Rhodan supplies the pulse presentation. |
| **Thermostrahler** | Sustained thermal beam that rewards holding the aim point. | Start with KSArmory's beam path. Perry Rhodan supplies presentation and firing costs; Energy Shields receives the exposure before it reaches the hull. |
| **Desintegrator** | Directly converts material into green molecular gas. Exposed parts are damaged as they lose material and removed once consumed. This is not heating, fire, or an explosion. | Perry Rhodan owns material conversion, exposure and the green gas effect. Route part damage and final removal through KSArmory's part lifecycle rather than deleting parts independently. A stopped beam can show a shield impact, but must not produce gas from protected material. |
| **Transform cannon** | A flash at the nozzle and an explosion at the target point, or just outside an intercepting shield. There is no visible beam, energy trail, or simulated projectile. | Perry Rhodan owns targeting, the charge cycle and the nozzle flash; Energy Shields supplies the interception point, and KSArmory resolves the explosion and area damage. |

For the Transform cannon, resolve an invisible beam from the nozzle to the target. The first
active shield layer the beam enters intercepts it, causing the explosion just outside that
layer on the incoming side. If no active layer intercepts the beam, the explosion occurs at
the target. The interception determines where the explosion starts and does not itself spend
absorption capacity. The blast then interacts with shield layers through the normal area-damage
rules. An active layer can therefore trigger the burst even if the contact region has little
point capacity left to absorb the blast.

For the Desintegrator, ship part damage and removal first. Treat actual terrain removal as a
later KSA integration milestone owned by Perry Rhodan, not as shield behavior or a requirement
for KSArmory's hull-damage interface. Before promising a persistent cut, verify that the
supported KSA build can keep rendered terrain, collision, and save/load in agreement. Until
then, terrain remains unchanged; do not depict a traversable hole if the collision stays solid.

## How a hit crosses the boundary

1. **Resolve the candidate attack in KSArmory.** KSArmory's own guns and beams supply their normal
   impact candidates. A custom fictional weapon submits its candidate through the proposed
   external impact entry point. Neither needs to know which shield is installed.
2. **Check defense before hull consequences.** Give the registered defense enough context to
   decide the result: candidate craft if known, source and broad impact category, path or origin
   where relevant, magnitude with defined units for that category, and simulation instant or interval.
   A final part-health deduction alone is too late to place a shield ripple or stop follow-on
   effects. The defense returns what was stopped and what remains; it does not apply hull damage.
3. **Apply only the remainder.** KSArmory continues its normal damage handling for the remainder.
   No registered defense, no active field or an unsupported interaction leaves normal damage
   unchanged. Energy Shields evaluates crossed layers in order and charges each only for the
   load it actually absorbs. A sustained beam consumes charge by simulated exposure, not by
   frames rendered.
4. **Show what happened.** Energy Shields draws field contacts using the active profiles and
   updates layer status. Perry Rhodan draws its weapon-specific effects, and KSArmory reports
   any subsequent hull hit. An absorbed hit must not leave hull fire, decals, gas or other
   material damage effects from the portion that never reached the hull.

The query surface is not a KSA physics collider. It follows the current craft pose
and does not affect docking, terrain, drag, or radar visibility by default. Resolve an exterior
shot at the envelope before the hull, and do not make a craft's own outgoing fire spend its
shield. Use the same simulation instant and compatible coordinate frames for the attack, shield
contact and rendered effect; do not tie shield simulation to the visible HUD or camera.

The KSArmory adapter uses `BeamDefense` and `CombatDefense` beside the pack-definition API.
Direct impacts, optical beams and blast use separate damage paths; the adapter does not
intercept part health. Existing fires and leaks inside the envelope, stock collision damage,
and third-party damage remain outside the contract. Area damage groups incoming exposure
per enclosing layer and reuses its result across protected craft. Outside the fireball, a pressure front in air that would cross a
shield is tracked to the moving craft before absorption; delayed dents and shove use
the residual charge. Fragments still use the hull model's detonation-time sample.

## Delivery order

**First smoke test: spawn a visual bubble.** Use the Energy Shields debug panel to attach a
spherical preview to the controlled craft without a generator part or KSArmory. The preview
was confirmed working in game by the user with no combat adapter installed. Keep it as a
diagnostic for attachment, removal, and craft disposal.

**First combat slice:** The user confirmed damaging optical beam interception and the
layered preview in game. The preview supports up to eight spherical or triaxially stretched
ellipsoid layers, each with a 10 MJ total reserve and a 3 MJ point reserve. Shared equal-area samples
track approximate patch overlap in craft space. Use the smoke test in the README to check
oval contacts, local overflow and recovery in game. These are preview values and controls,
not generator part definitions. The projectile and blast paths use the same preview reserves
and have not yet been verified in flight.

1. **Standalone shields and a layered combat baseline.** Build the conventional generator,
   sphere and ellipsoid queries, and the versioned combat adapter. Verify localized depletion
   while charge remains elsewhere, total depletion under distributed fire, layer overflow,
   no charge drain from previews, and a shield-only hit that misses the hull. Check craft
   separation and confirm that Energy Shields and KSArmory can each load without the other.
2. **Perry Rhodan content pack.** Add HÜ and Paratron shield profiles without editing the runtime.
   Add the Impulsstrahler and Thermostrahler through the existing pack and beam paths where
   suitable. Verify that different shield profiles can share a stack and that protection does
   not depend on which craft is controlled or whether the HUD is visible.
3. **Blast and atmospheric verification.** Verify a moving shield against the incoming
   front at arrival and report what is unsupported at high time warp. Dynamic-pressure
   absorption reduces aerodynamic loads and KSA's structural pressure peak while leaving
   static pressure to KSA. In-game verification is pending; thermal reentry protection is
   deferred until KSA provides a usable heating model.
4. **Special weapons and terrain feasibility.** Add the Transform nozzle flash and verify that
   the explosion occurs at the target on a clear shot and just outside the first active layer
   on an intercepted shot. Then add the Desintegrator's part removal and gas effect, and verify
   that shielded material stays intact when a layer fully absorbs the exposure. Investigate
   terrain removal separately after the part behavior works.
5. **Hull-following contour shields.** Add the close-fitting geometry behind the same provider
   interface. Verify contacts around protrusions and recesses, nesting with oval layers, and
   that surface rebuilds after part loss or separation preserve the remaining charge budgets.

Target the KSA installation at `C:\Program Files\Kitten Space Agency` for future verification.
Record the actual KSA, StarMap and KSArmory versions used together; KSA has no official
code-modding API, so compatibility with other builds should not be assumed.

KSArmory references: [Weapon packs](https://github.com/LaurensDeV/KSArmory/blob/main/docs/WEAPON-PACKS.md),
[Pack API surface](https://github.com/LaurensDeV/KSArmory/blob/main/docs/PACK-API-SURFACE.md),
[KSA modding notes](https://github.com/LaurensDeV/KSArmory/blob/main/docs/KSA-MODDING-NOTES.md),
and [Frames and epochs](https://github.com/LaurensDeV/KSArmory/blob/main/docs/FRAMES-AND-EPOCHS.md).
