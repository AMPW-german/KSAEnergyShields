# Shield area loads and timed hardening

Status: implemented; in-game verification pending. This is a gameplay model for KSA; it does not change the existing burst damage calibration.

## Previous behavior

- The legacy area path queries one line to the target craft's geometry center and passes the remaining load through point contacts. Projected area sets the incoming budget; it does not tell us how much of the shell was loaded.
- The legacy query excludes other craft. KSArmory's separate same-craft fragment protection check can find a recognized armor plate before a part. That is not general hull or cross-craft occlusion.
- Fragments and immediate effects are evaluated at detonation. Deferred atmospheric pressure is evaluated when the front reaches the moving shield. Keep that timing, and keep downstream dents and shove from spending the same shield charge again.

## Zone rules

- A zone still does two jobs: track local depletion and harden against repeated loading. The first localized hit that absorbs energy starts the zone's clock. Hardening is zero for **0.5 simulated seconds**, then ramps linearly to full effect over the next **0.5 simulated seconds**. Expose both timings in the new-layer settings, allow zero, and capture them when creating each layer. Use a single configurable **fully hardened damage multiplier**, default **0.75** (25% reduction), also set per new layer.
- Use simulation time, not render time. Overlapping repeat hits reuse an existing zone rather than restart its ramp. As a first-pass reset rule, retire hardening after 2 simulated seconds without a localized hit that the zone actually blocks. Keep that timeout separate from local debt recovery so a zero recovery delay does not disable hardening. Zone state must not depend on the renderer's marker limit, custom hit effects, or whether the HUD is visible.
- Use the same radial falloff in the stretched patch map for hit tint and CPU hardening: full weight at the contact, with `smoothstep` across the whole fitted squared radius. On spherical shields, retain the original angular `smoothstep` profile. The depleted mask keeps its separate projected squared-distance feather (`0.8 * edge` to `edge`) so its core stays fully transparent. At a given surface point, use the strongest overlapping hardening weight rather than stacking reductions.
- Apply the multiplier to reserve cost, not to the energy forwarded downstream: interpolate from `1.0` to the configured multiplier using the combined timing and spatial weight. A fully hardened zone at the default setting spends 0.75 MJ to block a 1 MJ hit. A point contact still needs both local and layer reserve; an exhausted zone cannot block for free. Send only the unblocked incident joules onward. Keep incident, blocked, and spent joules distinct in tests and debug readouts.

## Area load contract

Start with a **compact, sampleable load descriptor**, not a stored 3D energy ball. KSArmory supplies the effect's origin and its evaluation epoch, the current front reach when applicable, and the incident budget or information needed by the adapter to reproduce the existing budget. Distinguish immediate loads from deferred pressure. Energy Shields owns the receiving geometry and zone sizes. Add an optional area-load capability alongside the existing point API so older providers keep their current behavior.

For the spherical and ellipsoidal previews, evaluate a bounded set of equal-area shell samples. Use a gameplay exposure weighting: a distant front covers broadly across the facing side; a nearby burst can concentrate more of its load toward the near side without collapsing into one point. Normalize the weights to the incoming budget rather than applying the full budget to each sample. Compare the footprint with the patch on each layer using **actual surface coverage**, not projected silhouette area. Define a consistent coverage cutoff for negligible weights so a faint tail does not flip a localized hit into the broad case. Keep the sample count bounded independently of burst range; profile and adjust before raising it.

- **Footprint fits within one patch:** use or create a localized zone and debit both reserves. Use the sampled overlap to weight any hardening already in effect.
- **Footprint exceeds one patch:** debit layer capacity only. Don't create a zone, add local debt, or refresh any zone's timer. Existing live zones can reduce the cost of only the load that overlaps them. Broad loading changes the base shell tint through its charge, with no point-impact marker.
- Resolve crossed layers from outside in, including layers owned by a different craft when they enclose the receiver. Never bill a layer for a load that originates inside it. Apply residual load once, and preserve existing damage behavior when no provider handles area loads.

## Alternatives and cross-craft cover

| Option | Trade-off |
| --- | --- |
| Dense 3D energy ball | A general volume, but expensive to store and update. At fixed resolution, cells get coarser in world space as the volume grows. Most cells are never queried, and the grid alone does not tell us which vehicle consumed a load first. |
| Descriptor plus shell-local samples and shared results (recommended first) | Bounded work per shield and resolution spent on the shield, even far from the origin. Reuse each enclosing layer's resolved transmission for every craft it protects. Does not model arbitrary cover behind a shield. |
| Sparse angular tiles or a bounded set of paths from the burst (follow-up) | Store or query only directions that meet candidate craft. Ordered intersections let a foreground shield protect part of a rear craft even when that craft is outside its envelope. Narrow or distant silhouettes need local refinement; a fixed global angular grid has a similar resolution problem to the volume. |
| Single cover ray per craft | Cheap debug baseline, but a small foreground craft can switch an entire rear craft between covered and uncovered. Do not ship it as partial cover. |

**Required in the first area-load release:** A craft fully inside another craft's shield envelope is protected by the enclosing layers, even if it has no shield of its own. Determine containment per layer from receiver bounds at the applicable simulation epoch, not just the receiver's center. Resolve each enclosing layer once per effect component (such as immediate load or deferred pressure) and reuse its transmission for the shield owner and all enclosed receivers. If the enclosed craft has its own layers, those receive only the remainder. A burst originating inside the shared envelope bypasses it; a depleted envelope passes the load through. For deferred pressure, use the enclosing shell's arrival to commit its debit, then use the result for enclosed receivers without charging it again. Recheck containment at arrival so a craft that leaves the envelope does not keep stale cover.

Partial enclosure, cover for a craft entirely outside but behind a shield, and bare-hull blocking are separate follow-ups. For directional cover, resolve a shared budget along each sampled path in crossing order and reuse the remaining load for receivers behind it.

## Delivery and verification

1. Implement zone timing and CPU smoothstep falloff for point contacts. Test the start, midpoint, and end of the timing ramp, zero timings, pause, repeated hits, overlap, and independent debt recovery. Check that CPU and shader weights agree at equal map radii along both stretch axes, and at the patch edge.
2. Add the area descriptor and resolver, including shared enclosing-layer protection. Test near and far footprints, the patch-size boundary, existing hardening under a broad load, layer overflow, and that a broad load neither creates nor refreshes a zone. Check that blocked plus transmitted joules equals incident joules and that the reserve debit uses the effective multiplier.
3. Verify enclosing cover with one and multiple guest craft, guests with their own layers, an interior burst, a depleted host, and a guest crossing the envelope before a deferred front arrives. Adding a guest must not increase the host's debit for the same effect. In KSA, also compare near and far effects on small and large zones, confirm one debit at arrival, and check frame cost with multiple shielded craft. Use the preview readout to expose footprint coverage, blocked energy, and reserve debit for tuning.
4. Prototype partial and behind-the-shield cover separately. Verify full alignment, partial overlap, and offset foreground shields without double billing.
