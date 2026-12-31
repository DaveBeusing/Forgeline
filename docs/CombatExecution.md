# Combat Execution

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

<details>
<summary>On this page</summary>

- [Purpose](#purpose)
- [Ownership](#ownership)
- [Weapon Definitions](#weapon-definitions)
- [Weapon State and Fire Eligibility](#weapon-state-and-fire-eligibility)
- [Ammunition](#ammunition)
- [Hitscan](#hitscan)
- [Guided Missiles](#guided-missiles)
- [Seeking Missiles](#seeking-missiles)
- [Physical Projectiles](#physical-projectiles)
- [Damage Resolution](#damage-resolution)
- [Destruction and Lifecycle](#destruction-and-lifecycle)
  - [Completed Buildings and Economic Ownership](#completed-buildings-and-economic-ownership)
- [Industrial Regression Evidence](#industrial-regression-evidence)
- [Combat Events](#combat-events)
- [Diagnostics and Debug Visualization](#diagnostics-and-debug-visualization)
- [Fixed-Tick Ordering](#fixed-tick-ordering)
- [Deterministic-Friendly Behavior](#deterministic-friendly-behavior)
- [Correctness Coverage](#correctness-coverage)
- [Performance Coverage](#performance-coverage)
- [Extension Boundary](#extension-boundary)
- [Indirect Fire Extension](#indirect-fire-extension)
- [Tactical Combat Orders](#tactical-combat-orders)

</details>

## Purpose

FORGELINE combat execution is simulation-authoritative. Weapon cadence, Ammunition consumption, projectile travel, hit resolution, Health, damage, and destruction are decided entirely by fixed-tick simulation state.

Presentation may render combat events and debug snapshots, but rendering, effects, audio, frame rate, and UI never determine combat outcomes.

## Ownership

`ForgeLine.Combat` owns data contracts that do not depend on game presentation:

- `WeaponId` and `WeaponDefinition`
- `WeaponCatalog`
- `WeaponState`
- `Combatant`
- `AmmunitionState` and `AmmunitionConsumption`
- `ProjectileState`
- `DamagePayload`
- `HealthState`
- `CombatHitbox`
- `CombatEvent`

`ForgeLine.Game` composes those contracts with simulation transforms, ECS state, the world spatial index, and lifecycle synchronization.

## Weapon Definitions

Weapon definitions use stable `WeaponId` values and are data-driven runtime definitions rather than behavior subclasses.

The first execution layer supports:

- maximum range
- fixed-tick fire interval
- Ammunition consumed per shot
- damage payload
- magazine size
- reload duration in simulation ticks
- hitscan delivery
- simple physical projectile delivery
- guided missiles
- projectile speed
- projectile collision radius
- projectile lifetime

Directional armor, logical penetration, target classes, and automatic acquisition extend this layer through the contracts documented in `ArmorAndTargetAcquisition.md`. Realistic ballistic penetration, crew/module damage, suppression, artillery workflow, and repair remain separate refinements.

## Weapon State and Fire Eligibility

`WeaponState` contains the mutable execution state for one weapon:

- selected target entity
- fire enabled state
- next eligible fire tick
- reload-until tick
- remaining magazine shots

`CombatExecutionSystem` runs in the canonical `Combat` phase. A shot is permitted only when:

1. the weapon is enabled;
2. cadence and reload timing permit fire;
3. the target is still alive;
4. source and target have valid combat factions and are enemies;
5. the target has non-depleted `HealthState`;
6. both source and target have simulation `WorldTransform` state;
7. the target is within weapon range;
8. the source has an existing `AmmunitionState`;
9. the authoritative inventory can consume the configured Ammunition quantity;
10. a weapon that has to be [set up](CombatOrdersAndReadiness.md#machine-gun-team) is ready and covers the direction of the target.

Failed range, target, or Ammunition checks do not consume Ammunition.

Stale targets are cleared from weapon state rather than dereferenced.

## Ammunition

Combat does not own a parallel ammunition counter.

`AmmunitionState` points to the same `InventoryStore` inventory used by battlefield supply. Firing calls `AmmunitionConsumption.TryConsume`, which removes `ResourceIds.Ammunition` only when the authoritative inventory has enough unreserved quantity.

Supply therefore changes future combat endurance through the same inventory state used by logistics.

## Guided Missiles

`WeaponDeliveryModel.GuidedMissile` is a physical projectile that its shooter steers. It needs a speed, and the weapon can have a `MinimumRangeMeters`.

- Every tick `MissileGuidance` checks that the shooter lives, is not pinned and has its weapon set up, that the target lives, and that neither smoke nor an obstacle is in between. Then the missile points at the target again.
- If one check fails, the missile keeps the reason as `MissileLoss`, turns away and falls to the ground. It cannot hit a unit afterwards.
- The shooter keeps the result of its last missile in `MissileReport`. Interfaces read the reason there.
- `MissileWarningSystem` lets the target launch smoke after one second. `KeepsSmoke` on a vehicle turns that off.

All three are components, so they are part of every checkpoint. Which way a lost missile turns depends only on its identity.

## Seeking Missiles

`WeaponDeliveryModel.SeekingMissile` is a physical projectile that finds its target in the air by itself. The weapon needs a speed and a `Seeker` (`MissileSeeker`): how long it locks on, how fast the missile turns, and up to which height over the ground it finds something.

- The shooter first keeps the target in sight for `LockTicks` (`SeekerLock`). It has to stand still, may not be pinned and needs a clear line. If one of these fails, or it takes another target, it begins again. Ammunition is used when the missile leaves.
- After the launch the missile no longer needs its shooter. Every tick `SeekingMissile` turns it toward the target by at most `TurnRadiansPerSecond`.
- A missile whose target is gone keeps the reason as `MissileLoss`, falls to the ground and hits nobody.
- `TargetRejectionReason.TooHigh` rejects targets above `CeilingMeters`.
- `SeekerLock` and `SeekingMissile` are components, so they are part of every checkpoint.
- Shooters whose weapon has `SharesTargets` divide the targets among each other. Each one looks for a target that no missile flies to and no other launcher of its side aims at (`SharedAirTargets`). A target that is about to be destroyed by the missiles on the way is refused with `TargetRejectionReason.Covered`. An order to attack ignores both rules.
- A shooter with a `LauncherRadar` fires only while the radar works. `TargetRejectionReason.RadarOff` names the reason if the player has switched it off.

## Hitscan

Hitscan weapons resolve their impact during the firing tick after all fire-eligibility checks succeed.

A successful hitscan shot:

1. consumes real Ammunition;
2. emits a shot event;
3. emits an impact event;
4. queues a damage request;
5. leaves actual Health mutation to `DamageResolution`.

Hitscan is an execution model, not a rendering effect. Presentation may visualize tracers or impacts independently.

## Physical Projectiles

Physical projectiles are ECS entities with simulation-owned:

- source entity ID
- source faction
- weapon ID
- simulation transform
- velocity
- remaining lifetime ticks
- collision radius
- damage payload
- impacted state

Movement uses fixed simulation delta time. No rigid-body physics object is required.

Projectile collision first uses the existing `SpatialGridIndex` when supplied. A swept AABB identifies candidate entities, followed by deterministic segment-versus-expanded-bounds testing. Stable entity ordering breaks equal-time hit ties. A headless ECS fallback remains available for tests or compositions without a spatial index.

Projectiles reject:

- themselves;
- their source entity;
- friendly combatants;
- targets without live Health.

The projectile stores source faction and damage payload at creation, so a valid projectile can still resolve after its source entity is destroyed.

Once a projectile impacts, it is marked immediately and queued for lifecycle removal. Damage and removal are therefore exactly-once even though actual entity destruction occurs later in the tick.

## Damage Resolution

`CombatDamageResolutionSystem` runs in `DamageResolution`.

Damage requests are buffered by combat execution and applied in stable submission order. Damage is clamped to remaining Health. Only positive applied damage produces a damage event.

When Health reaches zero, the entity is queued for controlled destruction rather than destroyed during combat iteration.

This boundary allows future armor, penetration, resistance, module, or suppression logic to refine damage resolution without replacing weapon/projectile foundations.

## Destruction and Lifecycle

`CombatEntityLifecycleSystem` runs in `EntityLifecycle`.

It:

- deduplicates queued destruction requests;
- removes affected entities from the optional spatial index;
- destroys ECS entities only at the lifecycle synchronization point;
- emits combat destruction events for Health-depleted targets;
- silently removes spent or expired projectile entities.

Existing spatial cleanup remains a secondary safety boundary for entities removed by other systems.

### Completed Buildings and Economic Ownership

Completed buildings enter combat through the shared building initializer. Catalog Health, owner/faction,
Structure target class, and hitbox are present for ordinary construction and starting buildings; their
existing construction/start paths supply intelligence identity. An explicitly declared armor profile
is attached, while the current unarmored definitions keep the existing unarmored resolution.
Initialization is idempotent and preserves an existing damaged Health value.

At the lifecycle boundary, `BuildingCombatDestruction` closes ownership while the original entity and
its inventories still exist. Production and unit-production queues are canceled and their active
reservations released. Research tied to the facility or its source inventory is canceled. Construction
sites using a destroyed source inventory are canceled through the construction owner. Logistics stock
policies targeting the building are removed; affected cargo orders, dock visits, source reservations,
and throughput reservations are closed before the logistics node is unregistered.

The established phase order remains unchanged: `Production` and `Economy` precede `EntityLifecycle`.
Work already completed in that lethal-damage tick remains completed; unfinished work is closed at
lifecycle, and no surviving request may continue against the removed facility or inventory afterward.

The resource contract is explicit:

- Stock physically held in a destroyed building is lost, including stock reserved for unfinished work.
  A reservation is a claim against that stock, not a second quantity to salvage.
- Input/output inventories and aliases such as a barracks' shared storage/input inventory are removed
  once. Already consumed construction or research materials remain spent.
- Combat destruction never invokes the voluntary demolition refund. The existing building wreck is
  presentation-only; it owns no inventory, production, logistics node, or navigation obstacle.
- Independent truck and conveyor inventories retain their cargo. A failed delivery releases its
  outstanding claims and cannot deliver into a replacement building through an obsolete node ID.

Entity removal, logistics registration, and the navigation refresh complete in the same lifecycle
phase before snapshots. Static map obstacles remain persistent; live building footprints are derived
from live entities. Removing a building therefore releases its footprint without erasing another
building or a surviving conveyor support. Conveyor wrecks retain their original entity, buffer, and
real support obstruction under the existing repair contract.

Conveyor attachments retain the full destroyed `EntityId`, including its generation, so a building
rebuilt at the same location never receives cargo implicitly. An explicit `Replace` of the same input
or output adapter may reconnect that unchanged adapter to a live, owned, geometrically matching port.
This operation pays the normal adapter Steel cost and preserves the adapter entity, buffer, damage,
and supports, including buffered cargo. Other occupied replacement/removal remains rejected. The
existing serialized conveyor command carries the explicit replacement building; no new replay
command kind or separate recovery state is introduced.

Reconstruction permits an owned adapter's exact terminal to touch the new authored port when its
former attachment is dead. Interior overlap, support collisions, foreign hardware, and mismatched
ports still obstruct placement. Completing the replacement building does not itself reconnect cargo.

## Industrial Regression Evidence

[Industrial combat initialization (#322)](https://github.com/DaveBeusing/Forgeline/issues/322)
is reproduced through ordinary `BuildCommand` completion: the Power Plant, Storage Depot, and
Smelter cases fail on master `b397bd6f` because the completed entity lacks Health. The corresponding
construction tests pass with the shared initializer. `IndustrialCombatIntegrationTests` then use a
normal catalog tank, real visual identification, a player attack command, and normal projectile and
damage resolution to destroy all three structures. No combat components are added to the targets.
The production and power recovery scenarios use actual starting stock and truck deliveries, ordinary
construction, and resumed steel output; damage and recovery checkpoints preserve save/replay hashes.

[Initial-footprint cleanup (#312)](https://github.com/DaveBeusing/Forgeline/issues/312) is covered by
the destroyed-starting-Core regression: a route that previously detoured becomes a direct route
through the cleared footprint, while the surviving Core remains blocked. The real-combat client-host
regression verifies one terminal outcome and no additional completed gameplay ticks before or after
terminal acknowledgment. Raw coordinator stepping is a separate test boundary, not the host gate.

[Powered radar (#323)](https://github.com/DaveBeusing/Forgeline/issues/323) has an independent
construction/outage/recovery scenario and privacy checks; see [Battlefield Intelligence](BattlefieldIntelligence.md).
These executed automated regressions establish simulation and copied-read-model behavior. Physical
Direct3D 12 measurements and human visual acceptance still require the native Windows acceptance
environment; headless execution does not establish those results. See
[Windows Renderer Qualification](WindowsRendererQualification.md) for the native evidence boundary.

## Combat Events

The first event types are:

- `ShotFired`
- `ProjectileSpawned`
- `Impact`
- `DamageApplied`
- `EntityDestroyed`

Events contain the simulation tick, relevant entity IDs, weapon ID, world position, and event-specific amount.

They are outputs only. Presentation, effects, audio, telemetry, replay tooling, and debugging may consume them; they must not alter the already-resolved combat result.

## Diagnostics and Debug Visualization

`CombatRuntime.Metrics` reports current-tick and cumulative counters for:

- shots
- Ammunition use
- active/spawned projectiles
- impacts
- hits
- applied damage
- destructions

`CombatDebugSnapshotSystem` captures presentation-safe read models during `SnapshotEvents`.

The F2 development world-debug path can render:

- weapon ranges
- weapon-to-target lines
- projectile positions and directions
- impact points
- damaged-entity Health labels

Debug rendering consumes copied state only.

## Fixed-Tick Ordering

The authoritative combat lifecycle is:

```text
Movement
  ↓
Spatial synchronization
  ↓
Combat
  - move existing projectiles
  - resolve projectile impacts
  - validate/fire weapons
  - create new projectiles
  ↓
DamageResolution
  - apply queued damage
  - queue zero-Health destruction
  ↓
Supply
  - battlefield supply can replenish remaining Ammunition
  ↓
EntityLifecycle
  - destroy zero-Health entities
  - remove spent/expired projectiles
  ↓
SnapshotEvents
  - capture combat/debug output
```

A projectile created by a shot does not receive an extra movement step on its creation tick. It starts moving on the next fixed tick.

## Deterministic-Friendly Behavior

Combat uses:

- explicit simulation phases
- simulation ticks rather than wall-clock decisions
- stable entity iteration for weapon/projectile execution
- stable candidate ordering for spatial projectile hits
- immutable weapon definitions
- no rendering-dependent state

The current implementation does not require cross-machine bit-identical floating-point results, matching the wider engine determinism policy.

## Correctness Coverage

Game tests verify:

- tick-correct fire cadence
- reload windows
- no-Ammunition behavior
- out-of-range rejection without Ammunition loss
- physical projectile travel through the spatial index
- exactly-once impact and damage
- stale projectile sources
- stale weapon targets
- zero-Health lifecycle destruction
- completed-building stock loss without a demolition refund or wreck inventory
- reserved production, unit, research, construction, and transport ownership cleanup
- navigation release, surviving static footprints, and fresh rebuild identities
- explicit conveyor endpoint recovery with cargo and full-generation identity preserved
- combat destruction events
- repeatable headless outcomes

## Performance Coverage

The simulation BenchmarkDotNet host includes:

- 100 and 1,000 simultaneously armed hitscan entities executing authoritative fire/damage ticks;
- 100 and 1,000 physical projectiles executing fixed-tick movement.

Correctness remains separate from timing. Benchmark results are measurement evidence rather than hardware-specific CI gates.

## Extension Boundary

Later combat work may add realistic ballistic penetration, aiming, accuracy, guided projectiles, area effects, indirect fire, suppression, artillery workflow, and repair.

Those systems should extend the existing weapon, projectile, Health, damage, event, and lifecycle foundations rather than create parallel combat authorities.

See [Armor and Target Acquisition](ArmorAndTargetAcquisition.md) for the authoritative directional-armor, penetration, target-class, automatic-acquisition, priority, fire-policy, intelligence-availability, and line-of-fire contracts.

## Indirect Fire Extension

Artillery uses a separate `ArtilleryWeaponCatalog` and coordinate-based mission lifecycle while reusing `CombatRuntime`, `AmmunitionState`, `CombatDamageResolutionSystem`, Health, armor, combat events, and entity lifecycle. Indirect area damage enters the same pending-damage path as direct fire, and downward impacts resolve against Top armor. See [Artillery and Indirect Fire](ArtilleryAndIndirectFire.md).

## Tactical Combat Orders

Direct-fire combat can be driven by `Attack`, `AttackMove`, `Stop`, `HoldPosition`, and `Retreat` intent. Tactical behavior does not bypass `TargetAcquisitionSystem`, `FirePolicyState`, current battlefield intelligence, weapon range/class compatibility, authoritative Ammunition consumption, armor, Health, damage, or entity lifecycle.

AttackMove pauses Ground Movement through a tactical constraint while preserving route intent where practical and resumes after the legitimate engagement ends.

See [Combat Orders, Tactical Behavior, and Readiness](CombatOrdersAndReadiness.md).
