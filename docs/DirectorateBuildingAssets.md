# Directorate Building and Infrastructure Assets

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

The Command Core, four operational families and five industrial and three logistics families use
editable component kits, distinct LODs and dedicated construction/damage/wreck
geometry. All retain their public identities, gameplay footprints and shared
4096-pixel Base Color, Normal and ORM masters. See
[Operational building production](OperationalBuildingProduction.md),
[Industrial building production](IndustrialBuildingProduction.md),
[Logistics building production](LogisticsBuildingProduction.md) and
[Production surfaces](ProductionSurfaceMasters.md) for source ownership,
dimensions, qualification evidence and open acceptance.

<details>
<summary>On this page</summary>

- [Purpose](#purpose)
- [Included building families](#included-building-families)
- [Source layout](#source-layout)
- [Shared modular building kit](#shared-modular-building-kit)
- [Construction presentation](#construction-presentation)
- [Operational state presentation](#operational-state-presentation)
- [Destruction boundary](#destruction-boundary)
- [LOD and collision](#lod-and-collision)
- [Strategic symbols](#strategic-symbols)
- [Road kit](#road-kit)
- [North Bridge and South Ford](#north-bridge-and-south-ford)
- [Production material treatment](#production-material-treatment)
- [Renderer and performance](#renderer-and-performance)
- [Validation](#validation)
- [Current boundary](#current-boundary)
- [VFX integration](#vfx-integration)
- [Concept surface completion](#concept-surface-completion)
- [Command Core production geometry](#command-core-production-geometry)
- [Operational building production geometry](#operational-building-production-geometry)
- [Industrial production geometry](#industrial-production-geometry)
- [Logistics production geometry](#logistics-production-geometry)

</details>

## Purpose

The Directorate building and infrastructure presentation set connects the existing authoritative construction, economy, power, production, logistics, combat-damage, and strategic-infrastructure state to compiled runtime visuals. Presentation never owns or duplicates those gameplay states.

The first visual baseline intentionally uses compact modular geometry. Stable asset IDs, source/runtime separation, state contracts, LOD behavior, and reuse are the production contracts; higher-detail art can replace the authored geometry without changing gameplay IDs.

## Included building families

| Gameplay building | Stable presentation asset | Primary visual function |
| --- | --- | --- |
| Command Core | `building.directorate.command_core` | dominant command anchor |
| Mine / Extractor | `building.directorate.extractor` | extraction head, machinery, material handling |
| Smelter | `building.directorate.smelter` | furnace/exhaust/process mass |
| Electronics Fabricator | `building.directorate.electronics_plant` | enclosed controlled industrial processing |
| Refinery | `building.directorate.fuel_refinery` | tanks, pipes, pressure/process structures |
| Vehicle Factory | `building.directorate.vehicle_factory` | wide production hall and vehicle-scale access |
| Storage Depot | `building.directorate.storage_depot` | warehouses and repeated storage modules |
| Supply Depot | `building.directorate.supply_depot` | storage plus readable distribution/service modules |
| Power Plant | `building.directorate.power_plant` | generation hall and distribution/exhaust structures |
| Logistics Hub | `building.directorate.logistics_hub` | loading lanes, cargo modules, service gantry |
| Ammunition Plant | `building.directorate.ammunition_plant` | reinforced processing chambers, warning access, exhaust |
| Barracks | `building.directorate.barracks` | repeated quarters, canvas panels, central service entry |
| Radar | `building.directorate.radar` | raised sensor array, support tower, equipment cabinets |
| Trench | `building.directorate.trench` | wooden walls, sandbags on dug-out soil, duckboards |
| Barrier Wall | `building.directorate.barrier_wall` | two rows of earth-filled baskets on a footing |
| Weapon Position | `building.directorate.weapon_position` | open ring of baskets around an autocannon on a turntable |
| Air-Defence Position | `building.directorate.air_defence_position` | raised ring of sandbags around a twin gun with a small radar |
| Barbed Wire | `building.directorate.barbed_wire` | two picket fences with a coil between them |
| Tank Traps | `building.directorate.tank_traps` | welded steel beams that cross in the middle |
| Minefield | `building.directorate.minefield` | discs in loosened earth |
| Bunker | `building.directorate.bunker` | thick concrete, slits to the front and both sides ahead, soil on the roof, a door behind |
| Aid Station | `building.directorate.aid_station` | two tents with a pale cross on olive cloth, awning with stretchers, supply module, sandbags |
| Helipad | `building.directorate.helipad` | round raised deck with ring and H on concrete, control room, fuel tanks, repair shed |
| Field Helipad | `building.directorate.field_helipad` | square of metal plates with an H on gravel, fuel bags, tent, awning |
| Airfield | `building.directorate.airfield` | dark runway with pale marks, concrete taxiway, four stands between low walls, tower, two fuel tanks |

The existing gameplay `BuildingId` values and building-definition keys remain authoritative. The presentation catalog maps those IDs to stable Directorate runtime assets rather than creating a second gameplay roster.

The current compact geometry is the building readability baseline rather than a flat placement marker. Command, production, storage, and supply functions are distinguished through footprint, massing, access/loading forms, tanks, vents, and service attachments. Future art may increase fidelity, but it must preserve those normal-RTS-camera role reads.

## Source layout

Editable sources live below:

```text
assets/source/buildings/directorate/
  materials/
  modules/
  sources/
  symbols/

assets/source/infrastructure/directorate/
  bridges/
  materials/
  roads/
  sources/
  symbols/
```

Generated runtime content remains below `assets/runtime/` and is never edited as source.

## Shared modular building kit

The first kit establishes reusable structural and state geometry:

```text
building.directorate.module.foundation
building.directorate.module.structural_frame
building.directorate.module.partial_shell
building.directorate.module.state_idle
building.directorate.module.state_unpowered
building.directorate.module.state_damaged
building.directorate.module.state_critical
building.directorate.module.destroyed
building.directorate.module.collision_box
```

The construction and state modules remain the common fallback vocabulary for
families without dedicated production kits. Command Core and the five industrial
families and the three logistics families resolve their own purpose-specific meshes through the same indexed-instancing path.

## Construction presentation

`PresentationExtractor` reads the authoritative `ConstructionSite.Progress` value and publishes one of three visual stages:

- below 34%: foundation;
- 34% to below 67%: structural frame;
- 67% to completion: partial shell.

Completion removes `ConstructionSite` and the completed building switches to its family-specific runtime mesh. No presentation state advances construction and no render asset changes footprint occupancy.

## Operational state presentation

For completed supported buildings, state is derived from existing ECS components in priority order.

| Presentation state | Existing authoritative source |
| --- | --- |
| Damaged / Critical | `HealthState` |
| Unpowered | `PowerConsumer` or `PowerGenerator` |
| Idle | `ResourceExtractor`, `ProductionFacility`, or `UnitProductionFacility` |
| Operational | completed building with no higher-priority condition |
| Destroyed | presentation-only wreck identity created at authoritative combat destruction |

Brownout and offline power consumers use the unpowered treatment in this baseline because both represent insufficient power for normal operation.

Critical states do not rely on tint alone. Command Core, all four operational
families and all five industrial and three logistics families use dedicated construction, unpowered,
damaged/critical and collapsed geometry. Industrial and logistics idle asset bindings are also
family-specific; operational production-capable families retain the shared idle
attachment. Logistics has no fabricated production idle state.

Existing rigid triangle ranges and completed-tick mechanical poses animate the
Factory door/gantry, Power cooling rotor and Radar array. Industrial and logistics kits introduce
static state geometry and inspection anchors. Existing bounded damage VFX remain;
no skeletons, physics destruction or new simulation state are introduced.

## Destruction boundary

Combat destruction remains authoritative. When a completed supported building is destroyed, the gameplay entity is removed through the existing lifecycle system. A presentation-only wreck entity preserves:

- world transform;
- visual identity;
- stable building identity;
- intelligence signature when available.

The wreck has no command, combat, production, power, storage, or navigation authority.

## LOD and collision

Each primary family exposes LOD0, LOD1, and LOD2 references. Completed-building rendering uses projected size with 150/45 reference-pixel thresholds and 12% hysteresis. Legacy distance-selection helpers remain in the catalog. Construction and destruction use their purpose-specific representations. See [Camera and Input](CameraAndInput.md).

All thirteen primary assets reference the shared simplified collision asset:

```text
building.directorate.module.collision_box
```

That asset is a tooling/runtime visual contract only. Gameplay placement, occupancy, navigation, combat hitboxes, and construction validation continue to use existing simulation-owned footprint/spatial contracts and never change with render LOD.

Presentation picking and culling use the authored visual transform and orientation rather than changing the simulation footprint. The current production selection marker follows sampled terrain around the building bounds as a circle; it does not trace a rotated rectangular foundation. The Command Core review fixture uses this same marker.

## Strategic symbols

Building classes expose stable strategic/minimap symbol references:

```text
material.directorate.symbol.building.command
material.directorate.symbol.building.extraction
material.directorate.symbol.building.processing
material.directorate.symbol.building.factory
material.directorate.symbol.building.storage
material.directorate.symbol.building.supply
material.directorate.symbol.building.power
```

These are shared presentation bindings for future minimap/strategic consumers. They do not claim that a dedicated minimap renderer exists yet.

## Road kit

The initial Directorate road kit contains:

- straight;
- short curve;
- long curve;
- T junction;
- four-way junction;
- industrial-yard transition;
- shoulder;
- damaged segment;
- destroyed segment.

Central Divide already owns a real `GroundRoad` logistics graph. `BattlefieldRuntime` creates presentation-only road geometry from those authoritative node positions. The visual entities never participate in routing, capacity, collision, or navigation.

Each non-crossing edge now renders a 12-meter primary surface plus two 2.4-meter shoulders. The surface follows the endpoint height slope while the shoulders use a separate gravel/dirt material family to establish a readable transition into surrounding terrain. Road nodes inspect only the already-authored graph connectivity to choose presentation geometry: degree-two turns receive short/long curve overlays, three-way nodes receive T-junction surfaces, and four-way nodes can use the cross-junction asset. These overlays smooth the visual topology without creating or modifying a logistics edge.

This composition keeps road topology legible at normal and strategic RTS zoom through width, silhouette, and edge contrast rather than relying on tiny texture detail. The industrial-yard transition asset remains available for later authored yard connections without adding new gameplay roads.

## North Bridge and South Ford

Central Divide already has functional strategic crossing gameplay, so bridge presentation is part of this baseline.

The North Bridge uses:

```text
infrastructure.directorate.bridge.road.intact
infrastructure.directorate.bridge.road.damaged
infrastructure.directorate.bridge.road.destroyed
```

Its visual state is driven directly by the existing `StrategicInfrastructureState`:

- `Operational` -> intact;
- `Restoring` -> damaged/repairable;
- `Disabled` -> destroyed.

The South Ford remains a road-surface presentation family rather than a bridge mesh, while its existing strategic-infrastructure state remains authoritative.

Disabling or restoring either crossing still changes the real logistics edge and navigation blocker through `StrategicInfrastructureSystem`; presentation only reflects the result.

## Production material treatment

Directorate building and infrastructure material IDs remain stable while their source definitions now reuse the shared production texture library:

- normal/operational structures select structural steel, equipment, concrete, warning and sensor cells through authored component UVs;
- operational road surfaces use the brighter, high-roughness concrete atlas cell and existing hard-surface normal detail;
- road shoulders use a warmer gravel/mineral material to provide edge and terrain-transition definition;
- damaged/destroyed road presentation has a darker, high-roughness material binding ready for future authoritative road-condition states;
- bridges select structural metal and concrete cells;
- Damaged, Critical, and Destroyed building states select the worn armor atlas cell and damaged-metal normal family;
- Critical additionally uses the shared functional status-emissive map at a restrained multiplier;
- Unpowered keeps the structural texture family while its existing material factors suppress visual energy.

This keeps state readability tied to existing authoritative state extraction without creating unique full texture sets for each damage level. Critical presentation still includes geometry/VFX cues, so gameplay state never relies on color or emissive treatment alone.

Position-only baseline glTFs receive deterministic compiler box-projected UV0 and generated tangent bases when required. Collision-only geometry remains intentionally outside the textured production-mesh rule.

## Renderer and performance

Building and infrastructure meshes load through `RuntimeAssetCatalog` and `RuntimeWorldAssetResources`.

`SimpleInstanceRenderer`:

1. resolves building or infrastructure presentation metadata;
2. selects the stable runtime mesh;
3. applies building LOD selection where applicable;
4. resolves compiled material tint;
5. submits optional building state geometry;
6. batches identical runtime mesh IDs through the existing per-frame indexed-instancing stream.

Repeated buildings therefore share the same batching architecture as units and world props.

## Validation

Automated coverage verifies:

- all thirteen building families compile;
- LOD and shared collision references resolve;
- shared construction/state modules resolve;
- building and infrastructure strategic symbols resolve;
- complete road and bridge source families resolve;
- construction progress maps to foundation/frame/shell presentation;
- power, damage, critical, and wreck state extraction;
- critical state geometry is present in addition to material treatment;
- Central Divide creates road surfaces, paired shoulders, curve transitions, and junction presentation from the real road graph;
- road presentation counts and node-shape selection remain derived from existing graph topology rather than duplicate route data;
- road surface, shoulder, and damaged material IDs resolve through the normal runtime material path;
- North Bridge and South Ford receive the correct infrastructure presentation identity;
- repeated Directorate buildings retain the shared indexed-instancing path;
- the normal Windows D3D12 smoke consumes the compiled runtime manifest.

## Current boundary

This baseline integrates the required Vertical Slice functions without expanding gameplay mechanics and now carries production Base Color/Normal/ORM material treatment through the existing runtime path. Roads are not player-constructible, rail content remains outside the current slice, and no new economic or power mechanic is introduced. Human art acceptance, sustained performance, emissive animation, audio, repair visuals and editor-specific road placement remain separate work over these stable contracts.

## VFX integration

Building damage and destruction presentation is extended by the shared VFX layer documented in [Combat, Destruction, and Logistics VFX](CombatAndLogisticsVfx.md).

Damaged buildings receive light smoke, Critical buildings receive heavier smoke/fire/sparks, and destroyed building wrecks receive one-shot building-scale destruction layers plus persistent wreck smoke/fire. These effects consume the existing `HealthState` and presentation-only wreck identity and never alter building footprint, occupancy, combat, production, power, or logistics authority.

Supply/cargo effects are likewise driven only when existing transport/supply state reports real loading, unloading, refuel, or rearm activity.

## Concept surface completion

All thirteen constructible building classes now have textured compiled geometry and LOD bindings. Logistics Hub, Ammunition Plant, Barracks and Radar no longer use the untextured placement cube. Their compact functional layouts use the same construction/state kit, collision contract and strategic symbols as the other classes. Source geometry changes presentation only.

Building, road and bridge UVs select concrete, structural steel, service panels, glass, warning and heat-treated surfaces from the shared concept atlas. Existing stable material IDs and instancing remain intact. See [surface authoring](../assets/source/materials/directorate/surfaces/README.md).

State material selection takes precedence over the static primary mesh material, so Unpowered, Damaged and Critical treatment is not overwritten by the operational material. The existing 112-byte instance stream carries atlas scale/offset and emissive strength.

## Command Core production geometry

The Command Core now uses its dedicated editable modular kit, assembled glTF
LOD0/1/2 and seven state meshes. Its stable primary identity, gameplay footprint,
collision proxy, atlas maps and state authority are retained. Only its cosmetic
foundation reaches the existing ground plane, as do the operational, industrial and logistics
foundations. See [Command Core production](CommandCoreProduction.md) for dimensions,
anchors, source mapping and qualification limits.

## Operational building production geometry

Factory, Power, Barracks and Radar retain primary/LOD/strategic identities,
gameplay dimensions, collision references and shared PBR. Their dedicated JSON
component source exports three LODs and seven state meshes each. Cosmetic bases
reach the existing normalized Y=-.5 ground plane; horizontal primary envelopes
and gameplay footprints are retained. Door/crane sockets keep their original
coordinates; rotor/array anchors use existing Fan/Radar motion contracts.
See [source/state mapping, native evidence and limits](OperationalBuildingProduction.md).
At operational qualification the catalog contained 401 assets (218 meshes, 56 textures, 127 materials).

## Field defence geometry

`authoring/fortifications.kit.json` contains the trench, the barrier wall, the weapon position, the aid station, barbed wire, tank traps, the minefield, the bunker and the air-defence position with three LODs and seven state meshes each. The families have a `size`, so their parts are authored in metres from the ground centre and the exporter converts them to the unit cube. Parts of a ring share one segment that is turned with `yaw`. The trenches and walls reach exactly to the end of their footprint, so that neighbouring segments close.

A family with `pieces` has only that many LODs and no states. The five pieces `trench_end`, `trench_straight`, `trench_corner`, `trench_tee` and `trench_cross` each fill one 4 m cell. `TrenchJoints` picks and turns two of them for every finished trench. The model `trench` itself is only used while the trench is built, after it is destroyed and where no neighbours are known. `trench_nets`, `weapon_position_nets`, `air_defence_position_nets` and `bunker_nets` lie over a camouflaged position. They have one LOD.

```powershell
python build/Author-OperationalBuildings.py --recipe assets/source/buildings/directorate/authoring/fortifications.kit.json --output assets/source/buildings/directorate/sources/fortifications --update-metadata
```

The guns of the weapon position and the air-defence position use the existing `turretYaw` and `cannon` motions. `BuildingFeaturePresentationMetadata.AimYawRadians` carries its direction from a completed tick, and the muzzle flash starts at the end of the barrel. Only LOD0 turns. From 220 m on the gun points to the front of the position. On the minimap trenches, walls, wire, traps and mines are small marks, so that a long line does not look like a row of buildings.

## Landing pad geometry

![Both pads under construction, ready, badly damaged and destroyed](evidence/helipad/states.jpg)

`authoring/helipads.kit.json` contains the Helipad and the Field Helipad with three LODs and seven state meshes each. The parts are authored in metres, as for the field defences. The deck is 0.6 m above the ground, which has to match `Helipad.DeckMeters`, because helicopters stand on it.

| Model | LOD0 | LOD1 | LOD2 |
| --- | ---: | ---: | ---: |
| Helipad | 4,924 triangles | 2,224 | 912 |
| Field Helipad | 6,212 triangles | 1,316 | 352 |

```powershell
python build/Author-OperationalBuildings.py --recipe assets/source/buildings/directorate/authoring/helipads.kit.json --output assets/source/buildings/directorate/sources/helipads --update-metadata
```

The reference scenes `Helipads`, `HelipadStates` and `FieldHelipadStates` show them.

## Airfield

`authoring/airfield.kit.json` contains the [airfield](Airfield.md) in the same way. All marks and stands have to match `AirfieldGeometry`, because aircraft land and roll along those values. The deck is 0.3 m above the ground (`AirfieldGeometry.DeckMeters`). A bank of stones around the field goes 1.6 m down, so there is no gap where the ground is lower.

| Model | LOD0 | LOD1 | LOD2 |
| --- | ---: | ---: | ---: |
| Airfield | 13,064 triangles | 5,376 | 1,028 |

```powershell
python build/Author-OperationalBuildings.py --recipe assets/source/buildings/directorate/authoring/airfield.kit.json --output assets/source/buildings/directorate/sources/airfield --update-metadata
```

The holes in the runway are not part of the model. `RunwayCraterMarks` draws them as ground marks on the deck. The reference scenes `Airfield`, `AirfieldPlan` and `AirfieldStates` show the model.

## Industrial production geometry

Five industrial families now have individually inspectable module glTFs and
editable JSON assembly recipes. The 40 additional state assets replace shared
representations only for these families. All primary IDs, simplified collision
references, state-material priority, projected LOD thresholds and authoritative
placement/power/production/damage rules remain intact. See
[Industrial building production](IndustrialBuildingProduction.md).

## Logistics production geometry

Storage Depot, Supply Depot and Logistics Hub use editable component assemblies,
90 inspectable glTFs, three dedicated LODs per family and 24 additional state
meshes. Warehouses, separate fuel/ammunition/service zones and gantry transfer
lanes distinguish their roles. Containers, tanks, portals, pumps and bollards
are reused as explicit modules. Cargo/service anchors match existing vehicle
deck heights; loading pivots are static inspection contracts. Inventory
capacities 5000/2500/3000, node topology, routes, external truck approach and
gameplay footprints remain unchanged. Their nine-plot galleries have eight
distinct reachable states, with two Operational plots; no fabricated production
Idle component is added. Real loading/transit/unloading/repeated-traffic fixtures
exercise existing simulation and compiled vehicle sockets at 420 m. See
[source mapping, measurements and qualification limits](LogisticsBuildingProduction.md).

The integrated catalog contains 465 assets (282 meshes, 56 textures and 127
materials). All thirteen building families retain dedicated construction and
damage/wreck geometry. Industrial and logistics families retain dedicated idle asset bindings;
logistics fixtures expose only reachable gameplay states.

For current road/bridge/ford masters and graph-derived display transforms, see
[Road, bridge and crossing Blender sources](InfrastructureBlenderMasters.md).
Earlier captures in this document remain historical.
