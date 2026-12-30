# Battlefield Intelligence

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

<details>
<summary>On this page</summary>

- [Purpose](#purpose)
- [Canonical Intelligence States](#canonical-intelligence-states)
- [Ownership](#ownership)
- [Faction Intelligence Store](#faction-intelligence-store)
- [Intelligence Grid](#intelligence-grid)
- [Visual Sensors](#visual-sensors)
- [Controlled Update Frequency](#controlled-update-frequency)
- [Radar Sensors](#radar-sensors)
  - [Powered radar operation](#powered-radar-operation)
- [Detection in the air](#detection-in-the-air)
- [Detection and Identification](#detection-and-identification)
- [Contact Loss and Last-Known State](#contact-loss-and-last-known-state)
- [Targeting Integration](#targeting-integration)
- [Sensors-Phase Ordering](#sensors-phase-ordering)
- [Presentation Extraction](#presentation-extraction)
- [Debug Visualization](#debug-visualization)
- [Diagnostics](#diagnostics)
- [Correctness Coverage](#correctness-coverage)
- [Performance Coverage](#performance-coverage)
- [Extension Boundary](#extension-boundary)
- [Artillery Contact Consumption](#artillery-contact-consumption)
- [Tactical Behavior Consumption](#tactical-behavior-consumption)
- [Atmospheric visual haze](#atmospheric-visual-haze)
- [Explicit cover and ground visual occlusion](#explicit-cover-and-ground-visual-occlusion)

</details>

## Purpose

FORGELINE battlefield intelligence is authoritative simulation state owned per faction. It determines what terrain has been explored, what terrain is currently visible, which enemy contacts are currently detected or identified, and whether a combat target may use exact enemy entity state.

Rendering, selection, UI, and effects consume faction-specific intelligence output. They never decide visibility.

## Canonical Intelligence States

The first intelligence layer uses five canonical states:

- `Unexplored`: terrain has never been visually observed by the faction.
- `Explored`: terrain was observed previously but is not currently inside retained visual coverage.
- `Visible`: terrain is currently inside faction visual-sensor coverage.
- `Detected`: an enemy contact is currently known as a contact, but its identity is not available.
- `Identified`: an enemy contact is currently observed with enough information for exact entity targeting.

Terrain visibility and entity contact state are related but intentionally separate. Radar does not make terrain visually visible.

## Ownership

`ForgeLine.Intelligence` owns the reusable intelligence data model:

- `IntelligenceState`
- `IntelligenceGridSettings`
- `VisibilityCellCoordinate`
- `VisualSensorState`
- `RadarSensorState`
- `IntelligenceSignature`
- `IntelligenceContactKey`
- `IntelligenceContact`
- `FactionIntelligenceStore`
- `FactionIntelligenceSnapshot`

`ForgeLine.Game` owns the simulation integration:

- `BattlefieldIntelligenceSystem`
- `IntelligenceTargetAvailabilityPolicy`

`ForgeLine.Presentation` owns faction-safe extraction and debug visualization.

## Faction Intelligence Store

`FactionIntelligenceStore` keeps independent state for every faction.

Each faction owns:

- a persistent set of explored visibility cells;
- a current set of visually visible cells;
- a contact history keyed internally by authoritative entity and exposed through an opaque `IntelligenceContactKey`;
- last-known contact position;
- last observed simulation tick;
- detection/identification state;
- identity key only after identification.

Calling `BeginTick` clears current visible terrain but does not clear explored terrain or historical contacts.

Visual coverage then repopulates the current visible set for the tick.

## Intelligence Grid

Fog-of-war terrain state uses a configurable logical grid independent from render resolution.

The current development default is 32 meters per visibility cell.

World positions map to stable integer `VisibilityCellCoordinate` values. A visual-sensor footprint marks all intersecting cells as both:

- currently visible;
- permanently explored.

Presentation can request a bounded snapshot for the active terrain world. Bounded snapshots explicitly include `Unexplored`, `Explored`, and `Visible` cells so the renderer does not need access to hidden simulation state to reconstruct faction knowledge.

## Visual Sensors

`VisualSensorState` defines:

- owning faction;
- visual range;
- update interval in simulation ticks.

Visual sensors identify compatible enemy intelligence signatures inside range only after the bounded ground visual-occlusion policy permits the observation.

A visual scan therefore:

1. queries nearby candidates through the existing spatial index when available;
2. rejects self, friendly entities, stale entities, and entities without a visual-detectable intelligence signature;
3. requires an admitted clear visual trace through authored screens and sampled terrain, then records an `Identified` contact at the observed simulation position;
4. updates faction visual terrain coverage.

### Hidden units and observation posts

- `UnitDefinition.StillDetectionFactor` is the part of their range from which enemies detect a unit that neither moved nor fired for three seconds (`Concealment`). It applies to visual sensors and radar. Camouflage nets work in the same way, and the stronger of both counts.
- `UnitDefinition.Observation` gives a unit that stands still a longer range within a sector (`ObservationPost`). The sector points where the unit looks. Terrain, woods and smoke block it as usual, and the fog of war opens only where it reaches.
- Unless `ObservationSetup.MarksTargets` is off, such a unit also marks one identified enemy that it sees itself (`TargetMarker`). At the end of the sensors phase each mark gets one visual trace of its own. `FactionIntelligenceStore.Marks` holds the marks of the current tick, and [fire missions](ArtilleryAndIndirectFire.md) scatter half as much within 40 m of one.

The ECS fallback remains available for headless compositions without a spatial index.

## Controlled Update Frequency

Sensor update intervals are deterministic simulation-tick values.

Scans are staggered by stable entity index so groups of sensors with the same interval do not all need to execute on exactly the same tick.

Visual terrain coverage is retained from the most recent visual-sensor footprint between scans. Exact enemy entity availability is stricter: a contact is considered current for exact targeting only when it was actually observed on the current simulation tick.

This prevents lower-frequency sensing from becoming a hidden transform leak.

## Radar Sensors

`RadarSensorState` defines:

- owning faction;
- detection range;
- optional identification range;
- update interval in simulation ticks.

A radar-detectable enemy inside detection range produces a `Detected` contact.

If an identification range is configured and the target is inside that smaller range, radar may produce `Identified` only after a successful bounded visual trace. Screens and terrain do not stop radar detection; they can stop exact identification.

Detected-only contacts expose:

- opaque contact key;
- last-known rounded intelligence-grid coordinate, rather than exact hidden world position (current grid: 32 m, Y=0);
- last-seen tick;
- detection state.

They do not expose the target identity key.

Radar does not mark terrain as visually visible.

### Powered radar operation

Completed radar structures and any radar entity that declares a `PowerConsumer`
use the shared `RadarOperation.IsOperational` predicate. An enabled consumer,
valid logical `PowerNetworkMembership`, and an `OperationalScale` of at least
`1.0` are required. The current radar has no graded range or scan-rate contract,
so a brownout pauses scanning until its full demand is allocated. The Directorate
Radar requires 18 power at Critical priority. A missing consumer on a completed
radar fails closed; an explicitly disabled consumer or missing membership cannot
continue scanning from a stale allocation.

The gate applies before cadence and candidate queries. Offline radars generate
no new contacts, identification, active radar metrics, or debug coverage. Power
restoration resumes the normal entity-staggered scan schedule, with no catch-up
burst. Bare mobile radar sensors that do not declare power consumption and all
passive visual sensors retain their existing power-independent behavior.

Power allocation remains in the canonical Infrastructure phase, after Sensors.
Sensors therefore consumes the preceding completed allocation. Disabling or
removing generation before Infrastructure is reflected in that phase and prevents
radar scans from the following tick. Combat removes a destroyed generator later,
in EntityLifecycle; the next tick's Infrastructure computes the resulting shortage,
which gates subsequent Sensors phases. Restoration similarly makes scanning
eligible after allocation, at the next scheduled scan. Disabling the consumer
or removing its membership is checked directly and takes effect at the next
Sensors phase even if the previous allocation was powered. A newly completed
radar waits for its first allocation before observing anything.

Power loss never deletes learned intelligence. The existing `BeginTick` and
`IsCurrent` contract makes unrefreshed contacts historical; their last-seen tick,
last-known position and previously learned identity remain unchanged. A moved
or newly arrived hidden enemy cannot update that history during the outage.

The copied strategic sensor overlay uses the same operational predicate and
omits unavailable radar coverage while retaining any passive visual coverage.
Building presentation reports an unavailable radar as `Unpowered`, including
missing economic bindings, while preserving existing damage-state precedence.
Faction filtering remains unchanged: no foreign sensor range or hidden enemy
transform is published by these status updates.

## Detection in the air

Units in the air feed the same knowledge and the same contact keys as units on the ground. A unit that has landed or fallen counts as a unit on the ground.

| Sensor | Rule |
| --- | --- |
| Radar | Needs a free line over the terrain. From 80 m above the ground on, a target is seen from twice the normal range. Woods and smoke do not matter. |
| Sight | Woods hide a target only where the line runs below 22 m above the ground, and smoke only below 16 m. Houses and buildings block with their real height. Units in the air look over both by the same rule. A small target is seen only within its `AirMovement.SightingRangeMeters`, for the recon drone 120 m. |
| Sound | Every unit on the ground hears a flying enemy within `AirMovement.NoiseRangeMeters`. Hills and woods do not stop the sound. Quiet drones have the value 0. |

A shot from a weapon with `WeaponDefinition.HeardMeters` can be heard on the ground too. The shooter carries a `LoudShot` for 3 seconds. Enemies on the ground within that distance get a heard contact at the place of the shot, rounded to 32 m, and the shooter does not count as hidden in this time.

A sound creates a contact without a type. Its place is rounded to 128 m, and `IsHeard` is set. Sound replaces a better contact only when that contact is at least one second old.

`IntelligenceContact.IsAir` tells that a contact is in the air. This is known without an identification.

Lines to units in the air use the same limits per tick as all others, and at most 64 terrain samples each. Targets take turns when the limit is reached.

## Detection and Identification

Detection and identification are distinct authority levels.

`Detected` means the faction knows a contact exists at an observed location.

`Identified` means the faction has enough current intelligence to use exact entity targeting through the current V1 combat-targeting bridge.

If multiple sensors observe the same target in one tick, `Identified` wins over `Detected`.

## Contact Loss and Last-Known State

Contacts are not deleted immediately when sensing is lost.

The store keeps:

- the last-known position;
- the strongest last observed state;
- the last-seen tick;
- the identity key if it had previously been identified.

`IntelligenceContact.IsCurrent` indicates whether the contact was actually observed on the current intelligence tick.

A stale contact is therefore useful for map markers, search behavior, artillery planning, or later tactical systems without granting access to the target's current hidden transform.

## Targeting Integration

`IntelligenceTargetAvailabilityPolicy` implements the existing combat `ITargetAvailabilityPolicy`.

When composed with `TargetAcquisitionSystem` and `CombatExecutionSystem`, an enemy target is available only when:

- the observing entity resolves to a valid faction;
- the target entity is alive;
- the target is currently `Identified` for that faction.

A radar-only `Detected` contact is deliberately not enough for direct entity targeting.

This is the central hidden-state safety rule: targeting cannot discover or track a hidden enemy by scanning authoritative ECS transforms and then treating presentation state as permission after the fact.

## Sensors-Phase Ordering

The current composition uses:

```text
Movement
  ↓
Spatial synchronization
  ↓
Sensors
  - BattlefieldIntelligenceSystem updates visual/radar observations
  - TargetAcquisitionSystem consumes current intelligence availability
  ↓
Combat
  - final target availability is revalidated
  - Ammunition is consumed only after validation
  ↓
DamageResolution
  ↓
EntityLifecycle
  ↓
SnapshotEvents / presentation extraction
```

Systems registered in the same simulation phase execute in stable registration order. Composition roots therefore register battlefield intelligence before target acquisition.

## Presentation Extraction

`PresentationExtractor` can be configured with:

- a `FactionIntelligenceStore`;
- one viewing faction;
- optional world bounds for bounded Fog-of-War extraction.

When faction intelligence is configured:

- friendly or unsigned render entities remain visible under their normal render rules;
- enemy entities with `IntelligenceSignature` are extracted only while currently identified;
- detected-only enemies are omitted from normal render instances;
- contacts are exported separately through `FactionIntelligenceSnapshot`;
- bounded Fog-of-War snapshots include unexplored, explored, and visible cells.

The render world therefore cannot leak hidden enemy entity transforms through its normal instance list.

## Debug Visualization

The F2 development path can display:

- visual-sensor range circles;
- radar detection circles;
- radar identification circles;
- Fog-of-War cells;
- detected radar contacts;
- identified contacts;
- stale last-known contacts;
- current sensor scan/contact/visible-cell counts;
- measured sensor-update duration when timing diagnostics are enabled.

These visuals consume read models only.

## Diagnostics

`BattlefieldIntelligenceSystem.Metrics` exposes:

- active visual sensors;
- active radar sensors;
- sensor scans this tick;
- candidates considered this tick;
- detected contacts this tick;
- identified contacts this tick;
- currently visible cells;
- explored cells;
- optional measured sensor-update duration;
- cumulative scans;
- cumulative candidates;
- cumulative detections;
- cumulative identifications.

Timing is diagnostic observation and never influences simulation decisions.

## Correctness Coverage

Automated tests cover:

- persistent explored terrain;
- loss of current visual visibility;
- radar-only detection;
- Detected-to-Identified transition;
- identity suppression before identification;
- stale last-known contact retention;
- faction isolation;
- direct targeting blocked for hidden targets;
- direct targeting blocked for radar-only detected contacts;
- targeting enabled once visual identification becomes current;
- deterministic lower-frequency radar scan counts;
- presentation removal of an enemy when identification is lost.

`RadarPowerTests` covers the production `BuildCommand` completion path, no
generation, sustained generation loss and recovery, disabled consumers, missing
membership/consumer bindings, zero/partial/full allocations, scan cadence and
unchanged mobile/passive sensing. Its outage scenario does not depend on combat
destruction. `RadarPowerPresentationTests` checks matching offline states,
last-known contact privacy and faction-scoped operational coverage. These
regressions address [#323](https://github.com/DaveBeusing/Forgeline/issues/323).

## Performance Coverage

The simulation BenchmarkDotNet host includes 100- and 1,000-unit battlefield-intelligence scenarios with mixed visual and radar sensors, spatial-index queries, visibility-grid updates, and contact generation.

Correctness remains separate from timing. Benchmark results are measurement evidence rather than hardware-specific CI gates.

## Extension Boundary

Later intelligence work may add:

- thermal sensing;
- electronic warfare and jamming;
- SIGINT;
- stealth and signature strength;
- weather attenuation;
- confidence/uncertainty models;
- contact aging policies;
- allied intelligence sharing;
- final minimap and intelligence UI;
- artillery workflows that consume contact data without resolving hidden entities directly.

Those systems should extend the existing faction store, contact model, sensor scheduling, and target-availability boundary rather than bypass them.

## Artillery Contact Consumption

Indirect fire is the first tactical consumer of opaque intelligence contacts. A contact-key mission copies the stored last-known position and last-seen tick into a coordinate fire mission. The artillery state does not retain or reacquire the hidden enemy entity. Direct coordinate missions require current visual visibility. Detected radar contacts may therefore support area fire against their known coordinates without granting direct entity targeting. See [Artillery and Indirect Fire](ArtilleryAndIndirectFire.md).

## Tactical Behavior Consumption

Tactical direct attacks require current `Identified` state before `TacticalCombatSystem` reads an enemy transform. Group target coordination likewise builds candidates only from currently identified enemies.

The development tactical opponent consumes `FactionIntelligenceSnapshot` rather than scanning hostile ECS entities. Current Detected contacts can produce movement toward `LastKnownPosition`; only current Identified contacts may resolve through `TryResolveCurrentlyIdentifiedEntity` to an exact attack entity.

This preserves the same hidden-state boundary used by player targeting.

See [Combat Orders, Tactical Behavior, and Readiness](CombatOrdersAndReadiness.md).

## Atmospheric visual haze

Atmospheric scene fog is independent of tactical fog of war. Its copied color, distance/height density and camera values belong to Presentation/Client and Graphics; they never enter intelligence stores, targeting policy, simulation commands, saves or replays. It affects only already authorized world color/depth before output transfer.

Unexplored/hidden enemy transforms cannot supply fog depth, color or shadow casters. Radar-only and last-known contacts remain bounded copied Overlay markers, with the existing identity/targetability rules. HUD, minimap, warning colors and tactical icons are composed after haze. Atmospheric opacity is not an intelligence state and cannot grant or revoke detection, identification or a combat target.

Native pixel regressions verify hidden-object invariance and exact Overlay preservation; existing extraction/targeting and deterministic save tests remain authoritative. See [Graphics](Graphics.md#atmospheric-fog-and-scene-depth) for visual controls and qualification limits.

## Explicit cover and ground visual occlusion

Normal matches load explicit tactical geography from revision-2, format-4 maps. Visual screens block ground observation into, out of or across their horizontal region outside a 32 m close exception. Terrain is checked separately with fixed eye offsets and bounded samples; the screen exception does not bypass a hill. Terrain Visible fog cells remain range/exploration state and do not grant enemy entity access.

Additional visual work is limited to 32 areas and 64 interior terrain samples per trace, 128 attempts per sensor and 2,048 per tick. Deterministic sensor admission and spatial-candidate rotation bound work without claiming immediate identification under overload. Exhaustion or unavailable terrain produces no new exact observation. Radar may still produce only a coarse contact. The existing current-tick identification, faction isolation, stale observation and copied-presentation boundaries remain authoritative.

Sensors/All overlays show public green infantry-cover areas and amber screens. Owned unit tooltips report their own position-derived state. These copies expose no hostile cover occupancy, health, inventory or exact detected-only position. Existing coordinate artillery uses the copied coarse position and ordinary terrain projection; it does not reacquire a hidden target.

See [rules, locations, budgets and manual acceptance](CoverAndVisualOcclusion.md) and [the architecture decision](adr/ExplicitCoverAndVisualOcclusion.md). Authoritative schema 16 rejects earlier sensing semantics; envelope 1/payload 11 remain. No new tests or qualification runs are claimed.
