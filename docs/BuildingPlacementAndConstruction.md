# Building Placement and Construction

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

<details>
<summary>On this page</summary>

- [Purpose](#purpose)
- [Building definitions and footprints](#building-definitions-and-footprints)
- [Placement grid and visible access](#placement-grid-and-visible-access)
- [Placement preview](#placement-preview)
- [Authoritative placement validation](#authoritative-placement-validation)
- [Build command](#build-command)
- [Resource reservation policy](#resource-reservation-policy)
- [Construction state and progress](#construction-state-and-progress)
- [Cancellation](#cancellation)
- [Completion and capability activation](#completion-and-capability-activation)
  - [Shared completed-building combat initialization](#shared-completed-building-combat-initialization)
- [Construction diagnostics](#construction-diagnostics)
- [Extractor placement](#extractor-placement)
- [Tests and invariants](#tests-and-invariants)
- [Field defences](#field-defences)
  - [Drawing a line](#drawing-a-line)
  - [Walls and routes](#walls-and-routes)
  - [Limits and cost](#limits-and-cost)
- [Current boundaries](#current-boundaries)
- [Player action boundary](#player-action-boundary)
- [Production presentation boundary](#production-presentation-boundary)
- [Rotation during active placement](#rotation-during-active-placement)
- [Paid construction templates](#paid-construction-templates)

</details>

## Purpose

Hold Shift when clicking a current valid placement to continue placing that building after its matching authoritative acceptance. Each click submits at most one request; held buttons cannot repeat. Submission acceptance only acknowledges the queue, and a pending request blocks further placement with explicit pending feedback. A rejected command keeps placement intent but invalidates the preview. A successful unmodified click ends placement. Releasing Shift after the click does not change the submitted continuation intent; the next unmodified successful click ends the sequence.

Continuation requires a new preview request identity, matching building/orientation/location and completed tick at or after the result. The previous valid preview is discarded immediately on submission. Construction resource, footprint and same-tick conflicts remain revalidated by the existing command pipeline. Host submission sequence and command correlation identity connect results to the correct intent; unrelated/late results cannot revive canceled placement.

Placement rotation is remembered for the last stable building type during the session, including after successful single placement and reselection. Switching building type starts at North. Escape, focus loss, help/pause, incompatible panel mode, display change and session replacement clear repeat/pending state and rotation memory. No orientation or placement authority is persisted to saves or settings.

FORGELINE uses an authoritative, command-driven construction lifecycle. The interactive client may preview a building footprint and explain whether the current location appears valid, but only simulation command execution decides whether construction starts.

The initial construction slice supports:

- Command Core;
- Power Plant;
- Mine / Extractor;
- Storage Depot;
- Smelter;
- Refinery;
- Electronics Plant;
- Logistics Hub;
- Ammunition Plant;
- Supply Depot;
- Barracks;
- Vehicle Factory;
- Radar;
- Helipad;
- Field Helipad;
- Airfield;
- Air-Defence Position.

Building definitions are data-driven and use stable `BuildingId` values rather than CLR type names.

## Building definitions and footprints

`BuildingDefinitionCatalog` contains stable identifiers, content keys, footprints, construction duration, resource costs, capability metadata, slope limits, initial presentation identity, and completed-building combat values. `MaximumHealth` must be finite and positive; `TargetPriority` and an optional `ArmorProfileId` complete the declared combat contract. A specified armor profile must resolve in the content's armor catalog.

`BuildingFootprint` describes width, depth, and height. The four cardinal `BuildingOrientation` values rotate width and depth deterministically.

The initial definitions are exposed by `InitialBuildingDefinitions.CreateCatalog()`. They provide construction contracts for the first economy structures, including processing capability and production-inventory metadata, while recipe definitions remain owned by the economy production system. The nine core Vertical Slice industrial families now have stable Directorate presentation assets; gameplay footprints remain independent from render geometry and LOD.

The current durability values are shared by normal construction and starting buildings:

| Building | Maximum Health | Target priority |
| --- | ---: | ---: |
| Command Core | 1,200 | 100 |
| Power Plant | 750 | 0 |
| Mine / Extractor | 600 | 0 |
| Storage Depot | 900 | 0 |
| Smelter | 900 | 0 |
| Refinery | 800 | 0 |
| Electronics Plant | 700 | 0 |
| Logistics Hub | 800 | 0 |
| Ammunition Plant | 800 | 0 |
| Supply Depot | 700 | 0 |
| Barracks | 800 | 0 |
| Vehicle Factory | 1,100 | 0 |
| Radar | 500 | 0 |
| Trench | 300 | 0 |
| Barrier Wall | 800 | 0 |
| Weapon Position | 700 | 0 |
| Barbed Wire | 60 | 0 |
| Tank Traps | 600 | 0 |
| Minefield | 40 | 0 |
| Helipad | 800 | 0 |
| Field Helipad | 450 | 0 |
| Airfield | 1,800 | 0 |
| Air-Defence Position | 420 | 0 |

All current definitions leave `ArmorProfileId` unspecified and retain the existing unarmored damage resolution. A content definition can declare an armor profile without changing the construction or damage pipeline.

## Placement grid and visible access

New player-driven building placement uses the same zero-origin 4m construction grid
as free conveyors. The logical occupied cell count is the ceiling of each rotated
physical footprint dimension divided by 4m. Even cell counts have a grid-line
center; odd cell counts have a half-cell (2m) center so that **both logical edges
fall on grid lines**. Thus a 14m Storage Depot reserves 16m, while an 18m
facility reserves 20m. The real model, physical collision, pivot, conveyor
sockets and 5.8m raised belt tier are not enlarged or relocated independently.
A bounded terrain-following grid and the logical envelope appear around the
preview. Terrain is resampled after the final footprint-aware snap.

New normal player buildings must retain a free 4m service lane between the
logical reservation and neighboring building reservations; a blocked lane is
reported as `ServiceLaneUnavailable`. This protects future vehicle and conveyor
access in addition to the existing loading-corridor checks. Deposit-bound
extractors retain their deposit placement exception. The simulation verifies the
canonical pose, service lane, terrain, occupancy and costs again at the execution
tick, including competing same-tick construction requests. Invalid grid-alignment
commands are rejected rather than silently relocated.

Authored maps, pre-existing buildings, scripted orders and historical replay
commands continue using their original coordinates. An old off-grid building
provides its real physical bounds as the center of any service reservation;
new placement never normalizes that existing transform. Replay records new
player-grid intent as an optional field, absent from historical commands.

The building ghost shows cyan **IN** and amber **OUT** arrows at prospective
fixed-purpose belt sockets. Command Core and Storage Depot instead show four
neutral **IN / OUT** positions at their actual prospective footprint, orientation,
foundation height and raised conveyor tier. An invalid placement marks these
positions as blocked rather than implying a valid connection. Mines expose only an
eligible solid-resource output; Barracks and Vehicle Factory expose only input.
Buildings without belt ports do not show belt sockets. The truck loading corridor
also identifies **CARGO IN / CARGO OUT** access, including for liquid-processing
buildings such as the Refinery. These arrows distinguish the loading access from
belt connections and do not add new transport ports.

Existing saves, starting layouts and scripted build commands keep their original
positions. Conveyor terminal snapping retains exact legacy socket coordinates.

## Placement preview

`BuildingPlacementService.CreatePreview` remains simulation/game-side validation and creates a non-authoritative detached read model. The presentation controller no longer receives `EntityRegistry` or `BuildingPlacementService`.

Instead, `RtsBuildingPlacementController` publishes a bounded latest placement-preview request through `PresentationInteractionState`. The request contains a monotonically increasing request ID, issuer, building, requested position, and orientation. At the simulation-owned completed-tick boundary, `PresentationExtractor` evaluates the latest request against current authoritative terrain/occupancy facts and publishes `BuildingPlacementPreviewReadModel` with the matching request ID and completed tick.

The preview reports:

- selected building;
- grounded world position;
- orientation;
- authoritative-shaped footprint bounds;
- valid or invalid state;
- explicit invalid reason;
- resource-deposit binding where required.

Preview evaluation queries terrain and current world occupancy but never changes simulation state.

The Windows development client exposes the complete current building catalog through the shared player action palette:

- `B` — open/close the construction palette;
- `Tab` — move through catalog entries;
- `Enter` or left click on a palette row — begin placement for the selected building;
- the palette displays copied construction costs and current Command Core inventory availability.

F3-F9 direct development shortcuts are retired. Use the construction palette
for Command Core, Power Plant, Extractor, Storage, Smelter and the rest of the
catalog. Q/E rotates an active preview; left click requests the current valid
location and Escape cancels. Optional gameplay actions can be assigned other
permitted keys in Settings. Developer diagnostics are configured through F1;
unmodified F2 remains the activated Developer world's master switch.

The placement ghost is green when the matching preview is currently valid and red when it is currently invalid. Preview freshness is explicit:

- `Current` — the published request ID matches the controller's latest request;
- `Stale` — a previous or out-of-order preview arrived after a newer request was issued;
- `Unavailable` — no result exists yet for the current placement intent.

`PlacementSurvey` measures the place on the ground: two sides in metres, always those that face the camera, the entrance, and a dashed line with the distance to the end of the road that the building would be connected to. If no road is within 700 m, the building says so. The frame has an edge that is readable on every ground, and one that is blocked is also crossed out. The card beside it names the reason in words. It also warns if the building needs more power than is free; that does not prevent the order. Conveyor ports are named with their direction.

A click can produce a build request only from a `Current` valid preview. Stale/unavailable previews remain advisory display state and cannot authorize a command. Invalid previews expose the rejection reason but not the identity of an obstructing entity, so placement feedback does not become an enemy-information side channel.

## Authoritative placement validation

The compact context card distinguishes **placement check pending**, **stale preview**, **current invalid reason**, **location valid at captured tick**, and **missing core materials**. Invalid text uses the existing allowed failure labels (bounds, slope, terrain, buildable area, obstruction or required deposit); it never names an obstructing entity or exposes a deposit reference. Freshness takes precedence over old validity and costs. For a current valid location, material text uses only the coherent Action Dock construction model's captured Command Core quantities; missing/stale action models omit amounts. Only as many bounded cost rows as fit are shown.

This text cannot authorize placement. Left click requests construction from the existing current-valid preview path; execution still revalidates location, ownership and inventory. A shortage hint does not grant resources or fabricate a deficit from absent data. Q/E rotates and Escape cancels. The context card captures world clicks to prevent requests through its text, and old-session/tick views are discarded at render time.

`BuildingCommandProcessingSystem` runs during `SimulationPhase.OrderProcessing`. It re-evaluates placement from simulation-owned state when the command executes.

Validation includes:

1. stable building definition lookup;
2. terrain availability at footprint samples;
3. world bounds;
4. maximum slope;
5. buildable-area policy;
6. authoritative spatial overlap;
7. resource-deposit presence for extractors;
8. source inventory validity and ownership;
9. construction-resource availability.

The client preview is therefore guidance only. The eventual `BuildCommand` carries the chosen position/orientation and is re-evaluated from current simulation state during `OrderProcessing`. A location that becomes blocked, loses a required deposit, or otherwise becomes invalid after preview is rejected authoritatively even if the preview was previously green.

Accepted construction sites are inserted into the spatial index immediately during command processing. Multiple build commands targeting the same footprint in the same tick therefore resolve deterministically: the first accepted site occupies the area and later conflicting requests are rejected.

## Build command

`BuildCommand` carries:

- issuer;
- stable building type;
- world position;
- cardinal orientation;
- construction source inventory entity;
- submission tick metadata;
- an optional player-command correlation ID used only to route the copied result back across the presentation boundary.

The command itself does not directly construct a building. During `InputCommands` it creates a simulation-owned build request. `BuildingCommandProcessingSystem` validates and resolves that request during `OrderProcessing`.

This preserves the same external action boundary used by other simulation commands and keeps the workflow compatible with future replay and multiplayer command streams.

## Resource reservation policy

Construction uses the existing `InventoryStore` reservation contract.

When a build request is accepted:

1. every required cost is reserved in the source inventory;
2. partial reservation failure is rolled back before the request is rejected;
3. accepted sites keep those reservations for their full construction lifetime.

Construction resources remain physically present but unavailable to other consumers while reserved.

When construction completes, every reserved cost is consumed exactly once.

When construction is cancelled, every reservation is released in full. The initial policy is therefore a 100% refund before completion.

No resource is consumed during intermediate progress ticks.

## Construction state and progress

An accepted site is a normal simulation entity containing:

- `WorldTransform`;
- `VisualIdentity`;
- `ControllableEntity`;
- static `SpatialPresence`;
- `ConstructionSite`.

`BuildingConstructionSystem` runs in the Economy phase and advances every active site by one fixed simulation tick.

`ConstructionSite` owns:

- building ID;
- owner;
- source inventory;
- start tick;
- required construction ticks;
- progress ticks;
- optional extractor resource ID;
- optional resource-deposit binding.

Construction progress is simulation-owned and can run fully headless. Presentation reads that completed-tick state and maps it to shared foundation, structural-frame, and partial-shell runtime meshes; it never advances construction itself.

Construction sites retain their existing combat boundary. Accepting a site does not attach completed-building Health, Structure targeting, or radar capability. The shared combat initializer rejects an entity that still has `ConstructionSite`; unfinished sites do not gain combat vulnerability from the completed-building contract.

## Cancellation

`CancelConstructionCommand` is owner-authorized.

When accepted, the site receives a simulation-owned cancellation request. During the construction phase the site:

1. releases every reserved construction resource;
2. removes its authoritative occupancy;
3. is destroyed;
4. increments construction diagnostics.

Cancellation never consumes the reserved material.

## Completion and capability activation

Completion first verifies that all required reservations still exist, then consumes them and activates the definition's capabilities. Activation happens once, immediately before `ConstructionSite` is replaced with `CompletedBuilding`. `BuildingCombatInitialization.Initialize` then attaches the completed structure's combat contract using the same catalog definition.

Initial capability activation includes:

- Command Core: command marker and critical power consumer;
- Power Plant: power-network membership and generator;
- Mine / Extractor: dedicated output inventory, power consumer, and `ResourceExtractor` bound to the resource deposit;
- Storage Depot: inventory storage, storage-depot contract, and power consumer;
- Smelter: processing marker, Steel Processing production facility, dedicated input/output inventories, and power consumer;
- Refinery: processing marker, Fuel Processing production facility, dedicated input/output inventories, and power consumer;
- Electronics Plant: processing marker, Electronics Processing production facility, dedicated input/output inventories, and power consumer.

Power-capable buildings join the owner's logical development network, whose ID is the owner's player ID. Physical transmission topology remains a later power-system extension. A completed radar waits for a valid power allocation before scanning; see [Battlefield Intelligence](BattlefieldIntelligence.md#powered-radar-operation).

Construction activates processing capability and inventory bindings only. Recipe execution remains owned by `ProductionSystem`, preserving the construction/production responsibility boundary.

### Shared completed-building combat initialization

The initializer derives controllable ownership and combat faction from `CompletedBuilding.Owner`, requires `TargetClass.Structure`, and attaches catalog Health and target priority when absent. Its `CombatHitbox` uses the placed `SpatialPresence` half-extents, including the selected orientation; a completed entity without spatial presence uses the definition's North-facing footprint. Gameplay collision bounds remain independent of render assets.

Initialization is idempotent. Existing Health, including damaged or depleted Health, is preserved; repeated initialization never repairs a building. Existing target priority, hitbox, and armor are retained. Declared armor is attached only when the entity has no armor component. Inconsistent controllable ownership, combat faction, target class, building definition, or a player ID that cannot represent a combat faction is rejected.

The starting-base factory initializes its Command Core from the composition's building catalog. Match initialization applies the same contract to completed starting structures before objective attachment. Reattaching the same Command Core objective preserves its entity identity and Health; conflicting objective identities are rejected.

Completed structures participate in ordinary target acquisition, direct fire, damage resolution, and lifecycle destruction. Destruction closes building-owned economic work and inventories at the lifecycle boundary; its stock-loss and wreck rules are documented in [Combat Execution](CombatExecution.md#completed-buildings-and-economic-ownership). Building again uses the normal placement and construction path and creates a fresh entity.

## Construction diagnostics

`BuildingCommandProcessingSystem.Metrics` continues to expose simulation diagnostics. Presentation does not poll those mutable metrics for command feedback. Correlated player submissions instead receive a copied `BuildCommandResult` through the bounded player-command result boundary.

`BuildingConstructionSystem.Metrics` exposes active sites, cancelled sites, and completed buildings.

`BuildingConstructionDebugSnapshot` extracts stable read models for active and completed structures. Presentation uses these read models to render:

- placement footprint and validity;
- active construction footprint;
- fixed-tick progress and tick counts;
- optional completed-building debug bounds.

Presentation never mutates construction state.

## Extractor placement

Mine / Extractor placement requires the footprint center to fall inside a live, non-depleted `ResourceDeposit`.

The accepted build request records both the deposit entity and its stable resource ID. Completion creates an output inventory accepting that resource and binds `ResourceExtractor` to the same deposit.

This makes extraction operational without redefining deposit or inventory semantics.

## Tests and invariants

Regression coverage validates:

- stable initial building definitions and rotated footprints;
- buildable-area rejection without preview side effects;
- preview-valid placement becoming invalid before command execution, including correlated authoritative rejection delivery;
- stale placement-preview responses never authorizing a build request;
- current matching placement-preview responses producing the expected request/tick metadata;
- insufficient-resource rejection with reservation rollback;
- same-tick concurrent footprint conflicts;
- cancellation refund and occupancy cleanup;
- exact-once resource consumption and capability activation;
- completed-building combat activation through normal construction, with no Health or Structure targeting on the unfinished site;
- all thirteen definitions' shared combat contract, starting-catalog values, and repeat-initialization preservation;
- invalid durability, ownership, combat identity, and armor-reference rejection;
- Command Core objective identity preservation;
- extractor deposit/output/power activation;
- multi-tick headless construction completion.

`BuildingConstructionTests` exercises the normal command/completion path. `BuildingCombatInitializationTests` covers the shared initializer, starting Core, and custom starting industry, while `DirectorateContentTests` covers optional armor references. `RadarPowerTests` constructs its radar through the same authoritative path and checks independent power outages and recovery. These checks use simulation state and do not require a rendered client.

The critical invariants are:

- preview never authorizes simulation state;
- every accepted footprint becomes authoritative occupancy;
- failed reservation sequences roll back;
- cancellation cannot duplicate or lose material;
- completion consumes costs once;
- capability activation occurs once;
- construction remains runnable without graphics, audio, UI, or a window.

## Landing pads

Both need the research `Rotor Flight` in a powered Radar. Before that, the build menu shows them with `TECH REQUIRED`, the tooltip names the research, and Enter opens the technology list.

| Building | Cost | Build time | Power | Stock | Effect |
| --- | --- | --- | ---: | ---: | --- |
| Helipad, 26 m × 26 m | 260 Steel, 110 Electronics | 10 s | 25 | 4,000 | Produces helicopters. One place to land, refuel and rearm. |
| Field Helipad, 26 m × 26 m | 130 Steel, 55 Electronics | 7 s | 10 | 1,500 | One place to land, refuel and rearm. |

A Helipad stands in the own building areas. A Field Helipad can also stand within 60 m of an own armed unit. Both builds go on by themselves, without a builder. Trucks use the loading dock on one side. Another building about 5 m next to a pad can block that lane, as with every other loading dock.

What happens on a pad is in [Helicopters and landing pads](AirMovement.md#helicopters-and-landing-pads).

## Airfield

An airfield needs the research `Jet Power` and has rules of its own for its place: level ground, room to fly and the distance to the Command Core. `BuildingDefinition.MaximumReliefMeters` and `BaseRadiusMeters` hold the first and the last one. The values and the rules are in [Airfield](Airfield.md#where-it-can-stand).

## Field defences

The build menu offers eight field defences and one place to recover. Field defences are [built by troops](#builders-repairs-and-nets), not by a timer alone.

| Structure | Cost | Build time | Effect |
| --- | --- | --- | --- |
| Trench, 8 m × 4 m | free | 10 s | Infantry inside takes 40% less direct damage and suppression. Everyone can walk and drive across it. |
| Barrier Wall, 14.9 m × 2.9 m | 20 Steel | 10 s | Closes the way for all ground units. Standing units shoot over it. On maps with settlements it [hides and protects infantry that ducks behind it](CoverAndVisualOcclusion.md#houses-rocks-and-buildings). |
| Weapon Position, 6.9 m × 6.9 m | 60 Steel, 40 Ammunition | 15 s | An autocannon that turns by itself. Its magazine holds 120 rounds and starts with 40. |
| Air-Defence Position, 6.9 m × 6.9 m | 160 Steel, 50 Electronics, 60 Ammunition | 20 s | [A twin gun against drones and helicopters](#air-defence-position). Its magazine holds 240 and starts with 60. |
| Barbed Wire, 14.9 m × 3.9 m | 8 Steel | 4 s | [Slows down infantry and wheels](#wire-tank-traps-and-mines) to 30%. Tracks flatten it. |
| Tank Traps, 14.9 m × 2.4 m | 30 Steel | 10 s | [Stop vehicles](#wire-tank-traps-and-mines). Infantry walks through. |
| Minefield, 14.9 m × 3.9 m | 10 Steel, 20 Ammunition | 8 s | [Four hidden mines](#wire-tank-traps-and-mines). |
| Bunker, 6.9 m × 6.9 m | 90 Steel | 30 s | [Holds one squad](#bunker) that fires to the front through its slits. |
| Aid Station, 12 m × 9 m | 50 Steel, 15 Electronics | 12 s | [Treats infantry and sends new soldiers](CombatOrdersAndReadiness.md#treatment-and-new-soldiers) within 35 m. Trucks bring Steel and Electronics to its stock. |

An Aid Station and a field defence can stand in the own building areas or within 60 m of an own armed unit, but never in the base of another player. Near own troops, it also cannot stand on ground that no unit can enter, such as the river in the divide of a map. A Weapon Position takes ammunition from the same suppliers as units: a Command Core or Supply Depot in range, or a Supply Truck. Without a supplier it falls silent when the magazine is empty. Its fire policy is the same as for units.

Weapons ignore trenches, walls and these obstacles until the player gives an explicit attack order. A group order does not pick them either. A damaged field defence can be demolished for a refund like any other building, or [repaired](#builders-repairs-and-nets).

### Air-Defence Position

The `Air-Defence Position` protects a base, a depot or a bridge from the air, so that no vehicle has to stay behind. It needs Industrial Standardization. The gun works like that of the [Flak Tank](CombatOrdersAndReadiness.md#flak-tank), with values of its own:

![Two positions fire at drones. Their base has no power, so they reach only half as far](evidence/air-defence-position/fire.jpg)

| Rule | Value |
| --- | ---: |
| Range against the air / the ground | 320 m / 180 m |
| Range without power | 160 m |
| Guns turn | 69° per second |
| Search radar | finds what flies within 480 m and identifies it within 380 m, sees nothing on the ground |
| Power | 6, among the last to be cut |

- The radar needs power. Without it the crew aims by eye and reaches only half as far.
- Three positions around a base stop eight attack drones.
- Ammunition comes from the same suppliers as for the Weapon Position.
- A label on the building says `No power, half range` or `No ammunition`. The alerts for power and supply name it as well.
- For an enemy it is a target like the Weapon Position as soon as it is identified. A battle tank destroys it, a scout vehicle does not.

During placement a circle shows the range, and a weaker one the range without power. Every own building that no known air defence protects has a mark: green where the new position would reach it, otherwise a warning color with `No air defence`.

![Placement with both ranges and four buildings that the new position would protect](evidence/air-defence-position/placement.jpg)

### Builders, repairs and nets

The build time in the table is for one Combat Engineer. An Infantry squad needs three times as long. Up to three units share the work on one site, so three engineers finish in a third of the time. Without anybody within 4 m the site waits and says `NEEDS A BUILDER`. It keeps what is done and what is paid, so the next builder goes on from there. An Aid Station still builds itself.

| Work | How | Who |
| --- | --- | --- |
| Build | right-click the site, or wait: idle units within 60 m go there by themselves | engineers and Infantry squads |
| Repair | right-click a damaged field defence | engineers |
| Camouflage nets | right-click a finished Trench, Weapon Position, Air-Defence Position or Bunker with nothing but engineers selected | engineers |

Idle engineers help first. A squad only helps where nobody works yet, and stops when somebody shoots at it. A builder goes on with the next site of the same line within 24 m. Every other order ends the work, and nobody works under fire.

A repair takes as long as building the lost share. It costs half of that share of the price in Steel, which the Command Core pays bit by bit. Without Steel the work stops and says so. A Trench costs nothing. A Minefield cannot be filled up.

Nets take one engineer 5 s and cost nothing. Enemy eyes and radar find the position and everybody in it only from half the distance. A unit that aims at somebody is seen as before. A position that falls below half of its health loses its nets.

`FieldWorkSystem` runs in the Economy phase right before the progress of the sites. `SiteCrew` counts the work of a tick in thirds, so that the result does not depend on the order of the units.

### Bunker

A Bunker follows the rules for [squads in buildings](CombatOrdersAndReadiness.md#infantry-in-buildings): right-click it with infantry to go in. There is room for one squad.

- The squad fires only to the front, within an arc of 160 degrees.
- Direct fire from the front does 15% of its damage to the squad, and fire through the door behind it 90%.
- Bullets and light shells do nothing to the concrete. Weapons with a penetration of at least 100, such as the launcher of an Anti-Tank Team, break it. The back is weaker than the front.
- Squads storm it through the door like a house.

### Trenches that belong together

Trenches that touch look like one trench with corners, junctions and closed ends. Each half of a trench fills one 4 m cell. `TrenchNetwork` looks at the neighbouring cells and opens the walls where one of the two trenches ends. Two lines side by side stay apart. The rule only changes the picture. The footprints, the protection and the paths stay the same, and a trench that the player does not see never changes the look of another one.

![A trench line with a corner and a junction, a bunker, camouflage nets and engineers at work](evidence/bunkers/joined-trenches.jpg)

### Drawing a line

Press the left button, drag and release. The line runs along the longer axis and has up to 16 segments. Every segment is checked on its own, so one blocked place leaves a gap instead of stopping the line. The status line names the number of segments and the total cost. Only segments that the Command Core can pay for are requested, starting at the first point. The first `Esc` or right click drops the line, the second one puts the tool away. The tool stays active after a line, so the next one can follow at once.

![Two wall segments are being drawn between two trenches](evidence/fortifications/line-preview.jpg)

### Wire, tank traps and mines

A defence mixes these three: wire holds infantry in the open, tank traps close a street for vehicles, and mines punish whoever goes around. All three are drawn as a line and snap to the borders between navigation cells like walls.

![Tank traps close a village street behind barbed wire and mines](evidence/field-obstacles/closed-street.jpg)

| Rule | Barbed Wire | Tank Traps | Minefield |
| --- | --- | --- | --- |
| Infantry | crawls at 30% speed | walks through | one mine deals 60 damage to a squad |
| Vehicles on wheels | crawl at 30% speed | cannot pass | one mine deals 130 damage, armour does not help |
| Vehicles on tracks | flatten it and drive on | cannot pass | the same as on wheels |
| Shells and bombs | destroy it | leave a scratch | destroy it |
| An engineer needs | 3 s for each segment | cannot clear it | 6 s for each segment |

**Mines are hidden.** Enemies do not see them on the ground, on the minimap or in a tooltip, and the build menu does not give them away either. Whoever comes within 15 m finds them, an engineer already from 40 m. A mine that goes off is found as well. Only players who have found the mines can shoot at them or have them cleared. Each segment has four mines with two seconds between two explosions, so a column cannot rush through but loses one unit after the other. Own units know the lanes and never set off a mine.

**Charges:** an [assault squad](CombatOrdersAndReadiness.md#assault-squad) opens any obstacle of an enemy with one charge, also walls and bunkers.

**Clearing:** right-click wire or mines of an enemy with a Combat Engineer. The engineer goes on with the next segment within 24 m until the line is gone, at most 140 m from the first one. A line above the engineer shows the progress. Every other order ends the work. An engineer never sets off a mine. Own obstacles are demolished instead, like any other building.

**On the way:** every route search knows the obstacles. Vehicles drive around tank traps. Infantry and wheels avoid wire if the detour is short, and cross it otherwise. Units do not avoid mines, because their players may not know them.

`FieldObstacleSystem` runs in the Movement phase. `FieldObstacleMap` holds the wire, and the `Minefield` component counts the mines and the players who know them.

### Walls and routes

Navigation cells are 16 m wide in a match. A wall that blocked its whole cell could not protect anyone, so walls snap to the border between two cells and close only that border. `NavigationBarriers` holds the closed borders, and the route search, local search, vehicle routing and spawn search ask it before every step. The Validation profile uses 32 m cells. A wall that does not stand on a border there blocks its cells.

Before a line is built, `FortificationRouteCheck` compares the ground that can be reached from the Command Core with and without it, for vehicles and for infantry. The status line warns when the line cuts off own units, cuts off buildings with a loading dock or crosses an own supply road. The warning does not forbid the line. It looks only at own units and buildings and therefore says nothing about the enemy. A single Weapon Position is checked the same way. Tank traps are only checked for vehicles, and wire only warns when it crosses an own supply road.

A closed wall never leaves a unit without an answer. Its route fails with a reason, and a gap or a demolished segment opens the way again. The computer opponent [breaks through](SkirmishOpponent.md#field-defences-in-the-way).

### Limits and cost

A player can own 128 field defences of all kinds, including those under construction. `FortificationBenchmarks` measures Central Divide with the settings of a match in a Linux container:

| Work | When | No walls | 256 walls |
| --- | --- | ---: | ---: |
| Rebuild the navigation data | once in a tick in which any building appears or disappears | 7.0 ms | 7.0 ms |
| Check a line of 16 segments | every tick while a line is drawn | 0.04 ms | 0.04 ms |
| Check the routes for that line | when the line changes, and once a second | 2.1 ms | 1.9 ms |

The rebuild cost is the same as for every other building. Walls that finish in the same tick share one rebuild.

```powershell
dotnet run --project benchmarks/ForgeLine.Navigation.Benchmarks --configuration Release -- --filter "*Fortification*"
```

## Current boundaries

This slice intentionally does not implement:

- builder-unit animation or pathing;
- roads or rail construction;
- building repair or automatic rebuilding;
- blueprint copy/paste;
- terrain deformation;
- final high-detail building art replacement;
- mechanical building animation and richer VFX;
- complete production recipes.

Those systems can build on `BuildingDefinition`, authoritative footprint occupancy, `ConstructionSite`, and `CompletedBuilding` without replacing the construction lifecycle.

## Player action boundary

Catalog selection does not authorize construction. The palette reads immutable `PlayerActionSnapshot` data published at the completed-tick boundary and only selects a `BuildingId` for the existing placement controller. Placement still requires a current valid preview, and the eventual `BuildCommand` is revalidated authoritatively.

Pointer input inside the action palette is captured before placement and world-selection processing. Switching to a production action mode cancels an active placement intent so panel input cannot become an unintended world click. Session changes invalidate the panel's transient mode and selection state.

## Production presentation boundary

The Directorate building baseline is documented in [Directorate Building and Infrastructure Assets](DirectorateBuildingAssets.md). It maps the existing construction, power, production, damage, and destruction state into immutable render metadata after each completed tick.

Presentation changes do not modify `BuildingFootprint`, `SpatialPresence`, placement validity, power allocation, construction progress, production state, or combat damage. LOD and shared collision asset references are renderer/tooling contracts only.

## Rotation during active placement

With a valid active building placement, Q rotates 90 degrees counterclockwise and E 90 degrees clockwise. The optional `RotatePlacement` action starts unbound; F3-F9 are retired. Each accepted edge changes the existing four-state `BuildingOrientation`, invalidates the prior preview request and requires a fresh matching snapshot before an authoritative build request can be submitted. Awaiting an already issued build result does not accept a late rotation. Simultaneous Q/E edges cancel one another; key repeats do not produce extra turns. The placement HUD prompt now displays the actual contextual controls.

## Paid construction templates

Open Build and select **Template / STORAGE LINK** or **Template / SMELTER OUTPUT**.
If Storage or Smelter placement is deliberately assigned another permitted key,
Ctrl plus that key selects the corresponding template. Both actions start unbound. Move the complete draft on the shared
4m grid; Q/E rotates it by 90 degrees. One left click starts the explicit
three-step application. Escape, right click, focus/modal/pause/display changes or
session replacement cancel unsent steps. Submitted commands remain authoritative.

The initial bounded catalog stores two layouts: two Storage Depots, or a Smelter
followed by a Storage Depot. Both keep their building orientation and a 48m
relative displacement. Their explicit connection is building 1 OUT to building 2
IN. These are fixed authored designs, not a capture/editor/import format. No
production recipe, power generation, stock policy, external port or resource
deposit is inferred. Further industrial configuration remains deliberate.

The whole draft shows both footprints, loading corridors, directed ports and
the prospective conveyor parts. Each building label quotes its individual
material requirements; the connection quotes Steel including required supports.
The context panel lists combined requirements and available unreserved Command
Core stock. Invalid building locations and the failed connection location are
marked separately. If no priced route can be proposed, its cost is explicitly\nunavailable and no complete total quote is displayed. A design must have valid geometry and affordable combined
requirements before the initial click. This observation is not a reservation,
guaranteed route, paid order or completed building.

**Acceptance is sequential and partial, not atomic.** At most one ordinary command
is outstanding. Buildings use SubmitBuild/BuildCommand and their usual per-building
reservation, site progression, cancellation and consumption behavior. The next
building is checked again against a fresh completed-tick observation. The full
created-site identity is returned in correlated construction feedback. A rejected
or unsent step stops the remaining work; nothing retries or grants resources.
Already accepted sites stay accepted and use normal cancellation/demolition rules.

The connection waits for both exact owned site identities to become completed,
living buildings. It then uses the normal automatic directed ConveyorConstruction
command with those explicit endpoints and pays the actual route's Steel. Changed
terrain, stock, occupation, ownership, identity, road/support, dock or port state
can change the plan or reject it. Missing endpoints stop the link. Each complete
conveyor route retains its own existing all-or-nothing payment semantics; the
larger template has no rollback or up-front shared reservation.

Blue footprints identify accepted sites/completed buildings; green/red draft
geometry identifies observed validity. Per-step UNSENT, REQUEST PENDING, SITE
ACCEPTED, WAITING FOR COMPLETED BUILDINGS, LINK ACCEPTED, REJECTED, SKIPPED and
CANCELLED UNSENT remain distinct. Acceptance does not claim completed production
or transported materials. Closing placement never retracts submitted commands.

The template controller and pending continuation exist only in the current client
session. New Game, Restart and Load discard them. Accepted ordinary Build and
Conveyor inputs already use existing replay codecs and authoritative site/inventory
state. There is no new authoritative component, command kind, saved template,
registered content identity or schema: envelope 1, payload 11 and authoritative
schema 16 remain current. A save between steps retains paid work but does not
resume the unsent template continuation on load. Historical hashes stay intact.

Status: implemented; manual user review outstanding. Product compilation does
not qualify real pointer input, native label legibility, physical construction,
stock consumption or Save/Replay. Review both templates and all rotations,
terrain/build-area/road/loading-lane/occupied-port rejection, changed stock and
ownership, destroyed/cancelled sites, partial acceptance, cancellation before
and after submission, session replacement and save/replay during each paid step.
