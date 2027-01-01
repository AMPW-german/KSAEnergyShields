# Part-backed shield generators

Status: proposed. The preview remains a test harness; its reserve model is not the
production power model. All part dimensions and balance values below are starting points.

## Gameplay contract

- A shield generator is a KSA part component connected to the vessel's electrical network.
  Off means no draw, shell, or protection. Enabled means request maintenance power; the
  shell is online only when the generator can pay maintenance in full. A brownout drops
  the shell until maintenance is paid again. Vessel batteries may supply electricity, but
  the generator contains no battery, shield charge, local energy pool, or recharge timer.
- `BubbleCount` sets how many layer assignments a generator can have. Each slot can
  create an independent layer or contribute to an existing layer. A normal one-bubble
  generator can do one or the other, not both. A multi-bubble generator can mix independent
  and shared layers; no generator can contribute twice to the same layer. Each layer
  is one bubble, whether it has one contributor or several. There is no
  preferred generator, standby rule, or fixed gameplay layer limit. The preview's eight
  layers are not a production limit: `ShieldSurfacePass` dispatches and sets push constants
  per surface, and its zone buffer grows. Profile large stacks and report real device
  limits; do not silently discard gameplay layers to fit the renderer.
- Give each layer independent size and X/Y/Z scaling. Fit the craft-centred
  sphere/ellipsoid to exterior bounds with clearance, then apply that layer's controls.
  Auto-fit a newly installed independent layer into the next outer position by default.
  Show the resulting radii, area and upkeep before applying edits. Keep layers nested:
  require an outer ellipsoid to exceed the inner one's semiaxes with a small clearance
  on all three axes. Reject incompatible edits with a reason rather than silently
  resizing other layers. Use actual surface area (`4*pi*r^2` for spheres, a deterministic
  estimate for ellipsoids), not projected area. Keep rendering, contact ordering, and
  power accounting on the same geometry snapshot.
- Use a common maintenance rate per square metre. If maintenance reaches or exceeds
  the available draw, show **Insufficient generator capacity**; do not shrink the field.
  Larger craft can install a higher-cap part or explicitly combine generators. Area
  affects maintenance, not the conversion rate or a separate strength stat.

## Layer controls and groups

- In part info, give each generator one enable switch and one layer target picker per
  slot (**Independent**, **Create group**, or **Join group**). Show the layer's outer-to-inner
  position, bubble size and stretch controls, contributing parts, and per-part upkeep.
  Order and physical crossings must agree; if a reorder would break nesting, explain
  which radii need changing. Resolve coincident contact ties by stable layer identity.
- A group produces one shared bubble with one ordered position, geometry, maintenance
  bill, visual effect and protection result. Joining moves only the selected slot into
  that layer, leaving the generator's other assignments intact. Editing group size or
  settings from any member edits the same layer; show the resulting electrical shares.
- On grouping, retain the target's size, animation, curves and load profile.
  Save the shared profile independently of its creator so losing the original member
  cannot silently change the group's behavior. On ungrouping, return only the departing
  slot to its own layer, with an explicit valid position and size.
  If a member is lost or disabled, recompute shares
  for the remaining members on the next interval; the group stays online only if they
  can maintain it. No electrical pooling across vessels after separation.

## Electrical accounting

For a positive simulated interval `dt`, with electric joules tracked separately from shield
joules:

```text
layer_idle_W = layer_idle_W_per_m2 * layer_surface_area_m2
member_idle_W = layer_idle_W * member_MaxPower_W / sum(enabled_member_MaxPower_W)
generator_idle_W = sum(member_idle_W across its online layer assignments)
generator_interval_cap_electric_J = generator_MaxPower_W * dt
shield_work_J_delivered = sum(member_actual_load_electric_J * member_multiplier)
```

An independent layer is a group of one for accounting. For example, a 0.8 kW radial
and a 6 kW ring sustaining one 4 kW field owe about 0.47 and 3.53 kW respectively.
Allocate and debit upkeep before any load, in explicit outer-to-inner order, so
contention over vessel electricity is reproducible. If a member
cannot fit a layer's assigned share after upkeep for earlier layers, skip that layer
for the interval;
if KSA delivers only a partial debit, the layer provides no protection. Report any
partial draw KSA actually took and do not retry the same upkeep later in the step.

Each physical generator has one cap ledger across all its layer assignments. `MaxPower`
sets its upkeep share within each group, but the sum of upkeep and load across all
assignments cannot exceed that cap. Extra slots do not create extra power.
Draw extra electricity only against actual load, distributed proportionally
to members' remaining headroom, redistributing when a member hits a limit. Use each
member's own multiplier only on electricity actually paid; never sum or average
multipliers and apply them to the whole debit. Deduct all draw from the physical
generator ledger. Resolve crossed shells outside-in and pass through any unpaid load.
After load headroom is spent, a maintained shell stays visible but blocks nothing
more that interval. Unused headroom expires; no local or global energy is banked.

Use a **20 ms maximum accounting interval for instantaneous contacts** as a tuning
proposal: within a valid KSA resource step, impulse contacts share at most
`(generator_MaxPower_W - generator_idle_W) * min(dt, 0.020)` electric joules per
generator, further limited by the same remaining step cap and actual KSA supply.
Do not grant that allowance per contact, per bubble, or after a pause.
The instantaneous limit prevents a long warp step from making
a single contact draw seconds of power; test and document the smaller impulse allowance
on shorter authoritative steps. Continuous loads use elapsed simulated time and share
the overall cap. For example, at 4 m radius the compact radial uses about 402 W idle;
with an 800 W cap and a 1,000:1 multiplier it can deliver about 8 kJ of shield work in a
20 ms step, not borrow from prior idle time.

### Patches and color inputs

- Keep timed hardening as a local discount to shield-work cost; only paid hits advance
  hardening. Patch recovery delay governs when local stress starts fading, not when
  energy returns. Keep the preview's 8 s recovery half-life for stress initially.
  Do not bring over the preview's finite patch reserve or a separate tunable strength
  stat. Use local patch utilization as a visual signal; a transparent exhausted-looking
  patch must not imply that a paid hit can pass through for no gameplay reason.
- Evaluate both curves as piecewise-linear RGBA over `[0,1]`, including configurable
  alpha at the start. Endpoint positions are fixed at 0 and 1; reject nonfinite channels,
  unsorted or duplicate positions, and channels outside `[0,1]`.
- **Main:** use `current / max` over the last settled interval, in electric joules
  (equivalently use watts). Define `current = max - maintenance - used`, with `max`
  the gross cap including upkeep; never read vessel battery charge. Offline shells are
  not rendered, regardless of the XML start alpha.
- **Hit:** use `used / (max - maintenance)` for layer-wide stress; at a localized
  contact use `patch used / patch max`. Here `used` excludes maintenance and is
  the paid load attributable to this layer or patch. For the first pass use the layer's
  available load allowance for `patch max` (or the impulse allowance for impulse
  contacts); it is a visual reference, not a separate energy cap. Keep local visual
  state normalized, not a carried joule balance. Clamp ratios, and treat a zero
  denominator as zero utilization. Where a generator feeds multiple layers, use
  the allowance accessible to the layer after shared-ledger contention and label it
  as shared, not a dedicated cap.
- Reverse the production hit curve's X positions from remaining charge to utilization
  (`X_used = 1 - X_remaining`), then sort in ascending order. Keep the preview's
  charge-based curve unchanged.

## Part module and content

| Proposed `ShieldGenerator` setting | Default or validation |
| --- | --- |
| `HitAnimationId` | Required nonblank, case-sensitive registry ID. Ship `KSAEnergyShields.Default` for the built-in effect. Resolve after all mods can register their IDs; an unknown ID logs once and falls back to the built-in effect, while omitted/blank is a definition error. One effect instance per bubble. |
| `BubbleCount` | Positive integer, defaults to **1**. Sets the number of slots; each slot can create a layer or join a different shared layer. All slots share the generator's cap. |
| `IdleWattsPerSquareMetre` | Defaults to **2 W/m²**. Finite and positive. |
| `MaxPower` | Required positive electrical cap in watts, including maintenance, e.g. `<MaxPower W="800" />`. No uncapped sentinel or `MaxShieldStrength`. |
| `ElectricToShieldMultiplier` | Defaults to **1000** shield J per electric J, finite and positive. Applies only to absorption, never to maintenance. |
| `MainColorCurve`, `HitColorCurve` | Ordered XML `<Point X="..." R="..." G="..." B="..." A="..." />` children. Defaults: main blue alpha 0 to 0.30; hit orange alpha 0, 1, 0 at **0, 0.90, 1** utilization. `A` is configurable at every point, including 0. |
| `RadiationMegajoulesPerSecondPerSievert` | **1** by default, positive and finite; cost per layer from the existing one-second reference dose. Apply each layer's coefficient to the radiation reaching it, not the original dose again. |
| `PatchRecoveryDelaySeconds` | **2 s** by default; finite and nonnegative. |
| `HardeningDelaySeconds`, `HardeningRampSeconds` | **0.5 s** each by default; finite and nonnegative. |
| `PatchDamageMultiplier` | **0.75** by default; in `(0,1]`. Multiplies the work required at full hardening, not the damage forwarded downstream. |
| `PatchAreaPercent` | Optional; defaults to **5%**; **1–100%** part-info slider. |
| `DynamicPressureAbsorptionPercent` | Optional; defaults to **0%**; **0–100%** part-info slider. Apply to remaining pressure at that layer. |

XML supplies each independent layer's initial profile; a group has one shared profile.
Keep both sliders editable in part info whether or not XML sets a starting value; save
overrides separately and offer **Reset to part defaults** (or group defaults when grouped).
Save enabled intent (new parts default off), per-slot assignments, layer and group IDs, order, shape, and profile
overrides, not power ledgers, purchased protection, or rendering state. Show actual and
requested draw, area, upkeep, load headroom, animation fallback, and offline/limited reasons.
Rebuild ownership on load or topology changes. On docking, preserve groups and layer IDs
and flag any layer order requiring resolution on the new hull. On undocking, keep only
each vessel's local members; invalidate old contact and draw ledgers.

Use `AccelerationAbsorbers/Content/AccelerationAbsorbersPartsAssets.xml` and
`AccelerationAbsorbersPartsGameData.xml` as sibling-repo references for mesh/subpart,
connector, collider, inertia, and gameplay patch layout, and its `.csproj` for manifest
packaging. Both repos are GPLv3; reuse absorber art and config as needed, retaining
license notices. Use new shield IDs, an editor tag, and shield settings rather than G ratings.

Prefer [KittenExtensionsContinued](https://github.com/AMPW-german/KittenExtensions)
if it simplifies registration end to end. At upstream `efa9f4a`, `KxAssetInject` adds
`XmlElements` and applies overrides to the static serializer and content table.
That appears suitable for the element-style `PartInstance.Components` save data,
but the absorber's `PartTemplate.Components` registration uses `XmlArrayItems`,
which the inspected injection code does not add. Prove template load and save
round-trip with a minimal part before adding a required dependency. If the template
path is unsupported, prefer adding array-item support upstream if straightforward;
otherwise use the absorber's proven registration for both paths rather than a split
registration and an extra required dependency.

### Proposed part lineup

Stock `Core*GameData.xml` uses 0.5, 1, 2, and 3 m among its common diameter profiles.
The 0.5 and 1 m radial attachment scales below follow the absorber templates; radial
scale is not the housing diameter. **New height** means physical stack length along
the inline attach axis or depth out from the radial mounting face, not bubble radius.
Propose low-profile inline rings at `D/4`, half the absorber stack height (`D/2`).
The optional 4 m adapter follows the absorber's mod profile, not a stock diameter
verified in the installed Core definitions.

| Part | Mount / profile | Housing diameter x new height | Dry mass | `MaxPower` | Example bubble radius | Idle / load headroom at example radius |
| --- | --- | ---: | ---: | ---: | ---: | ---: |
| Compact Radial | Surface / 0.5 m | 0.50 x 0.40 m | 39 kg | 0.8 kW | 4 m | 0.40 / 0.40 kW |
| Heavy Radial | Surface / 1 m | 0.90 x 0.55 m | 175 kg | 3 kW | 8 m | 1.61 / 1.39 kW |
| Service Ring | Inline / 1 m | 1.00 x 0.25 m | 98 kg | 1.5 kW | 6 m | 0.90 / 0.60 kW |
| Frigate Ring | Inline / 2 m | 2.00 x 0.50 m | 785 kg | 6 kW | 12 m | 3.62 / 2.38 kW |
| Capital Ring | Inline / 3 m | 3.00 x 0.75 m | 2,651 kg | 16 kW | 20 m | 10.05 / 5.95 kW |
| Heavy Stack Ring (optional) | Inline / 4 m mod profile | 4.00 x 1.00 m | 6,283 kg | 32 kW | 28 m | 19.70 / 12.30 kW |

All rows use the same multiplier, area rate, one bubble, and default animation ID.
Radii are examples, not limits in the configs. Masses approximate a hollow assembly
with a cylindrical envelope at 500 kg/m³ effective density. For shorter rings, move
fore/aft connectors to `+/-height/2`, resize the mesh and collider axially, and update
inertia; leave the connector diameter scale alone. Keep the radial mounting face
fixed. Start with Compact Radial and Frigate Ring to validate both attachment paths;
add the other stock sizes after tuning. Include a developer-only two-bubble definition
and test two single-bubble parts both independently and grouped. Local Core data rates
the small fixed solar panel at 200 W and the 1 m inline battery at 10 kJ: the compact shell needs
slightly more than two such panels' nameplate output even before other consumers.
Tune the area rate against idle endurance and the multiplier against delivered work
before changing part caps.

## Implementation and acceptance

1. **Prove the electrical phase first.** Use the absorber's `ModuleStateful` and
   `PowerManager.Consume(updater.GetNewStates(), ..., out amountChanged)` as references.
   Trace the shield hooks against KSA's resource updater. `ShieldPressurePass` runs during
   physics integration, `ShieldRadiationPass` samples dose separately, and the optional
   adapter can resolve contacts outside integration. Identify where each synchronous
   absorption result can use a debit on the correct writable vessel state before it affects
   gameplay. Do not retain updater spans or mutate stale or read-only state. For radiation
   and optional combat contacts only, reserve against measured committed circuit charge and
   the unused ledger of the last resource substep. Debit once at the next positive solver
   commit, before KSA applies battery states. Do not count predicted generation or reuse
   an allowance after its interval. A shortfall suspends deferred protection for that
   interval and cannot reverse already applied absorption. Invalidate outstanding
   reservations on topology changes; never transfer the bill to a different vessel.
2. **Separate geometry, visuals, and payment.** Share the existing shell and contact
   code with production, but put `ShieldReserve` behind the developer preview path only.
   Publish immutable geometry and power-status snapshots to readers; serialize electrical
   debits on the state owner with a single per-generator interval ledger. Apply continuous
   load to each eligible layer in order, and account for the resulting residual pressure,
   drag and radiation without repeating work already absorbed by an outer layer. Preserve load
   deduplication, including one area debit per effect and enclosing shell, not per guest
   vessel, and one pressure debit per integration interval, not per derivative call.
   Block preview spawning on vessels with production generators so a debug reserve
   cannot mask an electrical failure.
3. **Ship the parts and update docs.** Implement the two initial definitions, verify
   editor attachment and stack length, then add the remaining selected profiles. Update
   `README.md` and `docs/PERRY-RHODAN-MOD-PLAN.md` to distinguish the powered parts
   from the reserve-based preview. Keep the combat adapter optional and preserve standalone
   rendering, pressure, and radiation wherever their power hooks are verified.
4. **Verify before shipping.** Test area scaling, independent geometry and reordering,
   default and overridden XML settings, curve endpoints, proportional upkeep for mixed
   caps, mixed-multiplier debits, and a two-slot generator feeding an independent and a
   shared layer without exceeding its cap. Verify that a single-slot generator cannot
   feed a second layer or contribute twice to one layer.
   Cover off, idle-only, brownout, member loss, ungrouping,
   shared consumers, no banking, equivalent continuous draw over split steps, and
   bounded instantaneous draw at warp. In KSA, verify editor and save/load, group splits
   on undock, depleted batteries, pause and warp, no optional adapter, and rendering more
   than eight layers. Check actual vessel electricity deltas and that unpaid load passes through.

## Tuning decisions to revisit in flight

- Make overload obvious without flicker: show whether a layer is offline for geometry,
  upkeep, or lack of electricity, versus powered but passing load through. Add visual
  smoothing if needed, not gameplay grace powered by nonexistent energy.
- Compare equal-budget independent and grouped builds. A group pays for one area and
  concentrates its available draw at one crossing; independent groups pay twice but
  survive failures independently. If grouping dominates, tune part caps, mass, or
  layer upkeep before adding a separate strength stat.
- Confirm the visual difference between shell-wide and localized saturation. In
  particular, check the hit curve at its 90% peak and full saturation; the XML lets
  part authors change the response without changing the power model.
