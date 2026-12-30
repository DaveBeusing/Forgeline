# Armor and Target Acquisition

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

<details>
<summary>On this page</summary>

- [Purpose](#purpose)
- [Ownership](#ownership)
- [Armor Profiles](#armor-profiles)
- [Facing Classification](#facing-classification)
- [Weapon Effectiveness](#weapon-effectiveness)
- [Armor Damage Resolution](#armor-damage-resolution)
- [Target Acquisition Phase](#target-acquisition-phase)
- [Target Validity](#target-validity)
- [Deterministic Target Priority](#deterministic-target-priority)
- [Automatic Targeting](#automatic-targeting)
- [Fire Policies](#fire-policies)
  - [Hold Fire](#hold-fire)
  - [Return Fire](#return-fire)
  - [Fire At Will](#fire-at-will)
- [Intelligence Availability Hook](#intelligence-availability-hook)
- [Terrain-Aware Line of Fire](#terrain-aware-line-of-fire)
- [Projectile Target Validity](#projectile-target-validity)
- [Diagnostics](#diagnostics)
- [Debug Visualization](#debug-visualization)
- [Correctness Coverage](#correctness-coverage)
- [Performance Coverage](#performance-coverage)
- [Extension Boundary](#extension-boundary)
- [Authored infantry cover](#authored-infantry-cover)

</details>

## Purpose

FORGELINE directional armor and target acquisition extend the authoritative combat execution layer without creating a parallel combat authority.

The system provides:

- data-driven directional armor profiles;
- weapon penetration and target-class effectiveness;
- deterministic impact-facing classification;
- automatic hostile target acquisition;
- target validity and stable priority selection;
- Hold Fire, Return Fire, and Fire At Will policy hooks;
- intelligence-availability and line-of-fire extension points;
- diagnostics, debug visualization, tests, and dense-field benchmarks.

Presentation consumes read models only. Target choice, facing, armor mitigation, and fire eligibility remain fixed-tick simulation decisions.

## Ownership

`ForgeLine.Combat` owns the reusable data contracts:

- `ArmorProfileId`
- `ArmorProfileDefinition`
- `ArmorCatalog`
- `ArmorState`
- `ArmorZone`
- `WeaponEffectiveness`
- `TargetClass` and `TargetClassMask`
- `Targetable`
- `TargetPriority`
- `AutoTargetState`
- `FirePolicyState`
- `ITargetAvailabilityPolicy`
- `ILineOfFirePolicy`

`ForgeLine.Game` owns the simulation systems that combine these contracts with ECS state, transforms, factions, Health, the spatial index, and the existing weapon/damage lifecycle.

## Armor Profiles

Armor profiles use stable `ArmorProfileId` values and explicit logical armor values for:

- Front
- Side
- Rear
- Top

An entity participates in armor resolution by carrying `ArmorState`, which references one profile from the authoritative `ArmorCatalog`.

Armor profiles are logical gameplay data. They are not mesh materials, collision geometry, render metadata, or rigid-body physics.

## Facing Classification

Facing is derived from the target's authoritative `WorldTransform.Rotation`.

The engine convention uses local +Z as forward. Incoming attack direction points in the direction the shot or projectile is travelling toward the target.

Facing classification is:

- Top when the attack source is sufficiently above the target;
- Front when the source direction is within the front-facing sector;
- Rear when the source direction is within the rear-facing sector;
- Side otherwise.

Hitscan fire records its source-to-target direction in the pending damage request. Physical projectiles record their normalized simulation velocity at impact.

Presentation orientation never participates in classification.

## Weapon Effectiveness

Each `WeaponDefinition` exposes a `WeaponEffectiveness` value containing:

- valid target classes;
- logical penetration.

The V1 target classes are:

- Infantry
- Light Vehicle
- Armored Vehicle
- Structure

Existing weapons that do not supply an explicit effectiveness definition use the general-purpose compatibility default and remain valid against all target classes.

## Armor Damage Resolution

Directional mitigation occurs in `CombatDamageResolutionSystem`.

For an armored target:

1. resolve the weapon definition from the shot's stable `WeaponId`;
2. resolve the target's armor profile;
3. classify the incoming direction against the target transform;
4. read the armor value for the resulting zone;
5. resolve the damage fraction from penetration versus armor;
6. apply the resolved damage through the existing `HealthState` lifecycle.

The V1 logical rule is:

`damage fraction = clamp(penetration / armor, 0, 1)`

Zero armor receives full damage.

This deliberately avoids detailed ballistic penetration physics. It provides an explicit data-driven relationship where stronger armor and stronger penetration directly change outcomes without universal hard-counter multipliers.

## Target Acquisition Phase

`TargetAcquisitionSystem` runs in the canonical `Sensors` phase after movement and spatial-index synchronization and before `Combat`.

This ordering means acquisition sees authoritative current transforms and publishes only `WeaponState.Target` for later combat execution.

The system uses the existing `SpatialGridIndex.QueryRadius` when a spatial index is available. A stable ECS fallback exists for headless compositions that do not provide the spatial index.

## Target Validity

Automatic acquisition requires a candidate to satisfy all applicable rules:

1. the entity is alive;
2. source and target are valid combatants;
3. source and target are hostile under the current V1 faction rule;
4. the candidate is explicitly `Targetable`;
5. the weapon supports the candidate's target class;
6. the candidate has live Health;
7. the candidate has an authoritative world transform;
8. the candidate is within weapon range;
9. the target-availability policy exposes the target to the source;
10. the line-of-fire policy permits the shot;
11. the current fire policy permits engagement.

Existing explicitly assigned targets remain compatible when they predate `Targetable`; weapon-class restrictions apply whenever a `Targetable` component is present.

`CombatExecutionSystem` revalidates fire policy, target class, target availability, range, and line of fire before Ammunition is consumed. Acquisition therefore cannot make a stale target authoritative merely by selecting it on an earlier tick.

## Deterministic Target Priority

Valid candidates are ordered by:

1. higher `TargetPriority.Value`;
2. shorter squared distance;
3. lower stable `EntityId`.

This produces repeatable target selection without relying on dictionary order, frame timing, renderer visibility, or nondeterministic spatial bucket order.

## Automatic Targeting

Weapons automatically acquire a new target when their existing target is invalid unless `AutoTargetState.Enabled` is false.

A disabled auto-target state preserves manual or externally assigned targeting behavior while still allowing combat execution to perform final target validation.

When a previous target becomes invalid and a replacement is selected, the acquisition metrics record a reacquisition.

## Fire Policies

`FirePolicyState` provides three V1 policies:

### Hold Fire

The weapon does not automatically acquire or authoritatively fire.

### Return Fire

The weapon may engage only the recorded retaliation target.

When `CombatDamageResolutionSystem` applies damage to a unit configured for Return Fire, the actual live attacker becomes the authoritative retaliation target. Acquisition can select that attacker on the following Sensors phase.

### Fire At Will

Normal automatic target acquisition and engagement are permitted.

UI commands for changing these policies can be added later without replacing the policy contract.

## Intelligence Availability Hook

`ITargetAvailabilityPolicy` separates combat targeting fundamentals from the future intelligence layer.

The default policy exposes otherwise valid targets for compositions without battlefield intelligence. The implemented `IntelligenceTargetAvailabilityPolicy` constrains direct entity targeting to enemies currently `Identified` for the observing faction; unknown, stale, and radar-only `Detected` contacts remain unavailable to exact target acquisition while retaining contact data for later tactical systems.

## Terrain-Aware Line of Fire

`ILineOfFirePolicy` separates target selection from terrain and obstruction evaluation.

The canonical Vertical Slice composes `TerrainLineOfFirePolicy` into automatic acquisition, tactical engagement, and final direct-fire execution. The policy samples the authoritative terrain heightfield between source and target and rejects a direct shot when intervening terrain rises into the firing line. The final execution check repeats the same rule before Ammunition is consumed, so a target acquired on an earlier tick cannot fire through newly blocking terrain. An explicit Attack that is already inside nominal weapon range but still lacks line of fire continues normal pursuit within its leash until it reaches a legal firing position instead of freezing at range.

Headless or focused compositions may still use the unobstructed default when terrain is intentionally absent.

On maps with settlements the policy also asks for [houses, rocks and buildings](CoverAndVisualOcclusion.md#houses-rocks-and-buildings) in the line.

The V1 rule is deliberately gameplay-oriented. It does not simulate material penetration or detailed ballistic collision against structures: a house is one box without openings. Explicit map cover and ground visual screens are separate rules described below; decorative vegetation still has no implicit effects.

## Projectile Target Validity

Physical projectiles continue to use swept simulation collision.

When an intersected entity has `Targetable`, projectile hit eligibility also respects the weapon's valid target classes. Friendly entities and dead targets remain invalid.

## Diagnostics

`TargetAcquisitionSystem.Metrics` exposes:

- scans;
- candidates considered;
- acquisitions;
- reacquisitions;
- rejections;
- friendly rejects;
- target-class rejects;
- range rejects;
- intelligence-availability rejects;
- line-of-fire rejects;
- fire-policy rejects.

`CombatDamageResolutionSystem.Metrics` exposes:

- armored hits;
- Front hits;
- Side hits;
- Rear hits;
- Top hits;
- cumulative mitigated damage.

These metrics are simulation observations only.

## Debug Visualization

When F2 world debugging is enabled, combat debug snapshots can expose:

- weapon/acquisition radius;
- selected target line;
- projectile positions and directions;
- armor facing axes;
- rejected target positions and rejection reasons;
- impacts;
- damaged Health values.

Debug visualization reads copied `SnapshotEvents` state and never controls target selection or damage.

## Correctness Coverage

Game tests cover:

- Front/Side/Rear/Top classification;
- directional armor mitigation;
- weapon target-class filtering;
- friendly rejection;
- deterministic priority selection;
- stable entity-ID tie breaking;
- reacquisition after target destruction;
- Hold Fire execution suppression;
- Return Fire attacker acquisition;
- intelligence-availability rejection;
- line-of-fire rejection.

The existing combat tests continue to cover cadence, Ammunition consumption, hitscan/projectile execution, exactly-once impact, stale entities, destruction, and repeatable headless outcomes.

## Performance Coverage

The simulation BenchmarkDotNet host includes dense-field acquisition workloads with 100 and 1,000 target candidates.

The benchmark rebuilds the scenario outside the measured acquisition tick so timing measures spatial synchronization plus authoritative target acquisition rather than setup allocation.

Benchmark results are measurement evidence and are not hardware-specific CI gates.

## Extension Boundary

Later systems may add:

- richer faction/diplomacy relationships;
- fog-of-war and identification-level target availability;
- terrain-aware line-of-fire;
- weapon-specific target-priority tables;
- explicit attack commands;
- aim time and accuracy;
- realistic ballistic penetration;
- module and crew damage;
- suppression;
- advanced cover;
- artillery workflow.

[Experience and ranks](CombatOrdersAndReadiness.md#experience-and-ranks) shorten the reload time and extend sight. They never change damage or armor.

Those systems must extend these armor, targeting, weapon, Health, and lifecycle contracts rather than replace them with parallel combat state.

See [Battlefield Intelligence](BattlefieldIntelligence.md) for the faction visibility store, sensor semantics, Detected/Identified lifecycle, last-known contacts, presentation filtering, and the concrete intelligence target-availability policy.

## Authored infantry cover

The normal damage owner now consumes the map's immutable TacticalAreaSet. Infantry occupying an authored cover rectangle receives the strongest overlapping multiplier after directional armor and before ordinary Health and suppression resolution. Current maps use 0.65 (35% less direct damage). Multipliers do not stack. The rule is omnidirectional and also applies when attacker and target occupy the same area.

Only known direct weapon hits receive this infantry modifier. Artillery area damage, vehicles, structures, neutral bridges and developer damage do not. Existing ammunition, target-class, facing, hit, retaliation, destruction and paid bridge-repair behavior remain in their existing owners. No cover wall is added to navigation or projectile geometry.

Visual screens separately affect exact intelligence authorization, including radar identification; detection can remain a coarse contact. TerrainLineOfFirePolicy retains its existing weapon rule. An area granting cover need not conceal a target, and decorative trees are not gameplay evidence. Move through the ordinary command path; single owned unit hover/selection status reports copied cover and screen state. The Sensors overlay locates the explicit regions.

See [Cover and visual occlusion](CoverAndVisualOcclusion.md) for boundaries, map locations and manual scenarios. New semantics use authoritative schema 16 and map revision 2/format 4, retaining envelope 1/payload 11. Existing tests and historical measurements remain unchanged; new product compilation and manual acceptance are outstanding.
