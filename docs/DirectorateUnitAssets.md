# Directorate Unit Assets

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

<details>
<summary>On this page</summary>

- [Purpose](#purpose)
- [Included families](#included-families)
- [Source layout](#source-layout)
- [LOD contract](#lod-contract)
- [Collision and gameplay footprint](#collision-and-gameplay-footprint)
- [Gameplay-facing sockets](#gameplay-facing-sockets)
- [Animation boundary](#animation-boundary)
- [Materials and damage states](#materials-and-damage-states)
- [Strategic symbols and selection](#strategic-symbols-and-selection)
- [Renderer integration](#renderer-integration)
- [Validation](#validation)
- [Current boundary](#current-boundary)
- [VFX integration](#vfx-integration)
- [Dedicated infantry and wreck production](#dedicated-infantry-and-wreck-production)
- [Dedicated combat and support vehicle production](#dedicated-combat-and-support-vehicle-production)

</details>

## Purpose

The Directorate Vertical Slice unit set is the first gameplay-unit presentation family compiled through the production ForgeLine asset pipeline. It preserves the existing authoritative unit definitions and gameplay IDs while replacing generic renderer placeholders with stable runtime mesh, material, LOD, collision, socket, damage-state, and strategic-symbol bindings.

Simulation remains authoritative for movement, combat, health, supply, ownership, targeting, and destruction. Presentation consumes immutable extracted metadata and compiled runtime assets only.

## Included families

| Gameplay unit | Stable LOD0 asset | Presentation role |
| --- | --- | --- |
| Rifle Squad | `unit.directorate.rifle_squad` | four-person infantry silhouette |
| Machine Gun Team | `unit.directorate.machine_gun_team` | three-person crew: gunner with a belt-fed gun, leader, loader with two ammunition boxes |
| Anti-Tank Team | `unit.directorate.anti_tank_team` | two-person crew: gunner with a thick launch tube, loader with two missiles across the back |
| Mortar Team | `unit.directorate.mortar_team` | three-person crew: gunner kneels behind a tube on a base plate, loader beside it with bombs across the back |
| Field Medic | `unit.directorate.field_medic` | one soldier with a tall pack, a case in the hand and pale crosses, and a wounded soldier whom only the game shows |
| Recon Team | `unit.directorate.recon_team` | two soldiers with soft wide hats: an observer with a ragged cape and a telescope on the carbine, a signaller with a radio and a long antenna |
| Marksman Team | `unit.directorate.marksman_team` | two soldiers: a marksman with a ragged hood and cape and a very long rifle, a spotter with a telescope on folded legs across the back |
| Air-Defence Team | `unit.directorate.air_defence_team` | two soldiers: one points a long thin tube with a flat aerial at the sky, the other carries three more across the back |
| Assault Squad | `unit.directorate.assault_squad` | four soldiers with visors, thick plates and submachine guns; two carry a charge on a pole that stands out above the helmet |
| Drone Team | `unit.directorate.drone_team` | three soldiers: a pilot with a screen before the eyes, controls at the chest and a square antenna, two carriers with two drones each on the back |
| Scout Vehicle | `unit.directorate.scout_vehicle` | light 6×6-style reconnaissance silhouette with dominant sensor mast |
| Patrol Vehicle | `unit.directorate.patrol_vehicle` | small open four-wheeled car with a windscreen, roll bars, benches and a machine gun with a shield on a ring above the cabin |
| Infantry Fighting Vehicle | `unit.directorate.infantry_fighting_vehicle` | high tracked hull with a sloped bow, small turret with a thin gun and a launcher box, rear ramp with a troop compartment behind it |
| Main Battle Tank | `unit.directorate.main_battle_tank` | wide tracked chassis, angular turret, long cannon |
| Flak Tank | `unit.directorate.flak_tank` | tracked chassis, wide turret with a thin gun on each side, tracking radar in front and a flat search radar behind |
| Air-Defence Launcher | `unit.directorate.air_defence_launcher` | long truck on three axles with the cabin in front, six square tubes on a launcher that turns, a flat radar on a mast and legs for the halt |
| Recon Drone | `unit.directorate.recon_drone` | flat body with four arms and turning rotors, battery on top, camera under the nose, landing skids |
| Attack Drone | `unit.directorate.attack_drone` | slim body with four short arms, battery on top, long pointed charge below the body |
| Jamming Vehicle | `unit.directorate.jamming_vehicle` | hull of the scout vehicle with a tall cabin behind, telescopic mast with guy wires, two long antennas across each other and a drum on top |
| Transport Helicopter | `unit.directorate.transport_helicopter` | long round hull with a glass nose, a wide sliding door on each side, a four-bladed rotor and a tail rotor on the right |
| Gunship | `unit.directorate.gunship` | narrow hull with two glass canopies one behind the other, a gun below the nose, stub wings with a pod of rockets and four missiles on each side, a five-bladed rotor |
| Ground-Attack Aircraft | `unit.directorate.ground_attack_aircraft` | straight thick wings with bombs, containers or rocket pods below them, two engines above the hull, a tail like a V, a gun with six barrels in the nose, wheels that go in |
| Fighter | `unit.directorate.fighter` | a sharp nose, wings like a cut diamond, small wings beside the pilot, the intake of its only engine on the back, two slanted fins, six missiles that disappear one by one, wheels that go in |
| Mobile Artillery | `unit.directorate.self_propelled_artillery` | tracked chassis with rear weapon mass and dominant long artillery barrel |
| Cargo Truck | `unit.directorate.cargo_truck` | heavy logistics chassis with general cargo module |
| Troop Truck | `unit.directorate.troop_truck` | the logistics chassis with a curved canvas cover, two rows of benches and an open rear |
| Armoured Carrier | `unit.directorate.armoured_carrier` | long sloped hull on eight wheels with a door on each side, a rear ramp and a remote heavy machine gun |
| Missile Carrier | `unit.directorate.missile_carrier` | low four-wheeled vehicle with a sloped cabin in front and four open missiles on a launcher that turns. Missiles that are fired are missing on the rails |
| Light Tank | `unit.directorate.light_tank` | low wedge on five wheels per side with short skirts, a flat turret and a thin gun with a muzzle brake |
| Assault Tank | `unit.directorate.assault_tank` | high slab on seven wheels per side behind thick skirts, a big turret with a short thick gun, a machine gun with a shield and two banks of mine rollers |
| Supply Truck | `unit.directorate.supply_truck` | shared heavy logistics chassis with visible supply containers |

Combat Engineer now resolves its dedicated editable infantry family and three
LODs. Material, independent collision proxy and strategic-symbol contracts reuse
the established rifle resources; no gameplay definition or UnitId is duplicated.
See [infantry and battlefield production](InfantryBattlefieldProduction.md).

These meshes are also the current readability geometry baseline. Their intentionally exaggerated role features are retained rather than replaced by a parallel placeholder set: the tank is wide and gun-dominant, the scout is sensor-dominant and lighter, artillery is defined by its long weapon mass, and logistics vehicles expose rear cargo or supply modules. Recognition must remain possible from silhouette at the normal RTS camera before material color is considered.

## Source layout

The six unit families and articulated tank turret now have sibling production
LOD0 sources with manufactured edge bevels. They preserve their original
pivots, UV regions and sockets. Other family bounds remain; the tank
retains gameplay bounds while its track bottom reaches the existing ground plane.
All atlas materials bind native
4096-pixel Base Color/Normal/ORM masters through explicit runtime caps.
See [Production surfaces](ProductionSurfaceMasters.md). The tank now has a dedicated
editable kit, replacement LODs and state meshes; see
[Main Battle Tank production](MainBattleTankProduction.md). Other reduced LODs,
collision assets and infantry animation boundaries remain in force.

Editable unit assets live below:

```text
assets/source/units/directorate/
  infantry/
  vehicles/
  artillery/
  logistics/
  collision/
  materials/
  symbols/
  sources/
```

Runtime output remains generated below `assets/runtime/` and is never edited or committed as source.

## LOD contract

Each six-family LOD0 mesh references explicit LOD1 and LOD2 assets in compiler metadata.

- LOD0 preserves the strongest silhouette and family-identifying details.
- LOD1 removes small detail while retaining weapon, sensor, turret, cab, or cargo-module identity.
- LOD2 preserves only strategic-scale silhouette features.
- Every ground vehicle has a burnt-out shell of its own in two forms; the second is used from far away. Infantry, aircraft and drones have one wreck.

The renderer uses projected bounding-sphere size with 90/28 reference-pixel thresholds and 12% hysteresis. Legacy distance-selection helpers remain available in the catalog, but do not drive production rendering. See [Camera and Input](CameraAndInput.md). Selection is presentation-only and never changes simulation state.

## Collision and gameplay footprint

Every primary unit mesh has `collisionRequired: true` and a stable collision reference:

```text
unit.directorate.<family>.collision
```

Collision assets are separate compiler assets and are not LOD children. Render LOD changes therefore cannot alter the gameplay collision contract.

The current gameplay simulation continues to use its established `GroundMovement`, `CombatHitbox`, `SpatialPresence`, and unit-definition scale values. This package deliberately does not rebalance those values. Tests verify the existing gameplay footprints remain internally sane while the authored collision assets remain independent presentation/tooling contracts.

## Gameplay-facing sockets

The LOD0 assets expose the anchors currently required by gameplay or near-term VFX integration.

| Family | Required sockets |
| --- | --- |
| Rifle Squad | `weapon_muzzle` |
| Machine Gun Team | `weapon_muzzle` |
| Anti-Tank Team | `weapon_muzzle`, at the end of the launch tube |
| Mortar Team | `weapon_muzzle`, at the mouth of the tube |
| Field Medic | `weapon_muzzle`, at the case |
| Recon Team | `weapon_muzzle` |
| Marksman Team | `weapon_muzzle` |
| Air-Defence Team | `weapon_muzzle`, at the end of the tube |
| Assault Squad | `weapon_muzzle` |
| Drone Team | `weapon_muzzle` |
| Scout Vehicle | `weapon_muzzle`, `sensor_origin` |
| Patrol Vehicle | `turret_pivot`, `gun_pivot`, `weapon_muzzle`, `ramp` |
| Infantry Fighting Vehicle | `turret_pivot`, `gun_pivot`, `weapon_muzzle`, `recoil_anchor`, `ramp` |
| Main Battle Tank | `turret_pivot`, `gun_pivot`, `weapon_muzzle`, `recoil_anchor` |
| Flak Tank | `turret_pivot`, `gun_pivot`, `weapon_muzzle`, `recoil_anchor`, `sensor_origin` |
| Air-Defence Launcher | `turret_pivot`, `gun_pivot`, `weapon_muzzle`, `sensor_origin` |
| Recon Drone | `sensor_origin` |
| Attack Drone | `sensor_origin` |
| Jamming Vehicle | `sensor_origin` |
| Transport Helicopter | `sensor_origin`, `weapon_muzzle` |
| Gunship | `sensor_origin`, `weapon_muzzle` for the gun below the nose |
| Ground-Attack Aircraft | `sensor_origin`, `weapon_muzzle` for the gun in the nose |
| Fighter | `sensor_origin`, `weapon_muzzle` for the gun in the left shoulder |
| Mobile Artillery | `gun_pivot`, `weapon_muzzle`, `recoil_anchor` |
| Cargo Truck | `cargo_load` |
| Supply Truck | `cargo_load`, `supply_transfer` |
| Troop Truck | `ramp` |
| Armoured Carrier | `turret_pivot`, `gun_pivot`, `weapon_muzzle`, `ramp` |
| Missile Carrier | `turret_pivot`, `gun_pivot`, `weapon_muzzle` |
| Light Tank | `turret_pivot`, `gun_pivot`, `weapon_muzzle`, `recoil_anchor` |
| Assault Tank | `turret_pivot`, `gun_pivot`, `weapon_muzzle`, `recoil_anchor` |

The Asset Compiler stores these sockets in the runtime manifest. The weapon/VFX layer can resolve them later without introducing a second unit-asset naming scheme.

## Animation boundary

Optional independent [rigid clip assets](RigidClipAssets.md) now compile and play through static named ranges. The production units continue using their existing mechanical contract; turret/wheel/recoil behavior is not replaced by generic clips.

The Main Battle Tank already uses the articulation contract for its LOD0 turret. LOD0 is authored as a hull mesh plus `unit.directorate.main_battle_tank.turret`. `PresentationExtractor` derives relative horizontal aim yaw from the authoritative `WeaponState` target and unit transforms, and the renderer rotates the turret mesh around `turret_pivot`. LOD1 and LOD2 remain combined silhouette meshes to avoid strategic-distance attachment overhead.

The existing bounded mechanical read-model now supplies cannon elevation/recoil
and wheel-hub motion in LOD0. Weapon/VFX origin resolves at `weapon_muzzle`.
The production tank retains exact targeting anchors and rigid range names;
its cosmetic wheel anchors move to the authored axle line. Neutral combined
reduced LODs omit motion. There is no circulating tread or physical suspension
solver. Infantry has a real skeleton at every detail level, see
[Infantry skeletal assets](InfantrySkinAssets.md). There is no foot-IK or retargeting at runtime.

## Materials and damage states

Each family has one stable runtime material:

```text
material.directorate.unit.<family>
```

Those stable IDs resolve through the shared concept surface color and ORM atlases, with existing painted/structural tangent-normal families retained. Soldiers have an [atlas of their own](InfantrySkinAssets.md#uniforms-and-team-color) with camouflage and team color. Authored component UV seams distinguish painted armor, rubber wheels/tracks, canvas infantry/cargo coverings, blue sensor/cab glass, heat-treated barrels and marked logistics modules. The single material per mesh and its LOD identity remain stable; the atlas provides per-surface roughness/metalness without duplicating full texture sets per vehicle.

Legacy position-only source meshes are remediated deterministically by the Asset Compiler when a textured material requires UV0. The compiler creates box-projected UV seams, then generates tangents for the normal-mapped path. No Directorate gameplay unit remains on the development material fallback solely because its baseline glTF lacked UVs.

`PresentationExtractor` derives unit presentation damage state from authoritative `HealthState`:

- Intact: above 67% health;
- Damaged: 33–67%;
- Critical: 0–33%;
- Wreck: destruction presentation proxy.

Damage treatment retains presentation tinting over the compiled base material. The tank additionally binds displaced armor/service attachments at LOD0/1 through existing state metadata; other families retain their established treatment. `build/Author-VehicleWrecks.py` makes the burnt-out shell of every ground vehicle from its kit: bare rims, a hanging gun, no glass, canvas, load or aerials, and a hole burnt through the roof or the engine deck.

When a combat unit is destroyed, the normal gameplay entity is still removed at the authoritative lifecycle synchronization point. A non-commandable, non-combat wreck presentation entity preserves only transform, visual identity, unit presentation identity, and intelligence signature. It cannot move, fire, receive commands, or affect simulation combat.

## Strategic symbols and selection

Every family exposes one stable strategic/minimap symbol material:

```text
material.directorate.symbol.<family>
```

These references are owned by `UnitPresentationCatalog` and form the shared binding point for future minimap and strategic-view consumers. No second icon-name table is introduced.

Normal unit selection continues to use the existing `ControllableEntity` metadata. Wreck proxies never receive that component and therefore cannot enter command selection.

Presentation uses role-specific readability bounds around unit transforms for picking and frustum culling. These bounds add conservative room for features such as the tank gun, artillery barrel, scout sensor mast, and logistics modules while leaving `GroundMovement`, `CombatHitbox`, `SpatialPresence`, navigation, and collision assets unchanged. Selection rings are anchored to the unexpanded visual ground plane so the additional silhouette allowance never moves UI markers below the terrain.

## Renderer integration

`PresentationExtractor` publishes `UnitFeaturePresentationMetadata` alongside existing selectable and world-feature metadata.

`SimpleInstanceRenderer`:

1. resolves the unit presentation definition;
2. chooses LOD0/LOD1/LOD2 from projected size with retained-state hysteresis;
3. resolves the stable runtime mesh from `RuntimeAssetCatalog`;
4. resolves the compiled material tint;
5. applies authoritative damage-state presentation;
6. adds the articulated MBT LOD0 turret batch when applicable;
7. batches identical runtime meshes through the existing indexed-instancing path.

The MBT turret uses the same per-frame instance stream as other repeated geometry, so a field of tanks batches hulls together and turrets together rather than introducing one draw per tank. Combat Engineer instances reuse the Rifle Squad asset IDs and therefore naturally share the same runtime mesh buffers and draw batches.

## Validation

Automated coverage verifies:

- all six source families compile through the production Asset Compiler;
- LOD1 and LOD2 references resolve;
- collision references resolve and stay independent of render LOD;
- required sockets are present;
- the dedicated MBT turret runtime asset resolves;
- material and strategic-symbol IDs resolve;
- unit damage and wreck states are extracted into render snapshots;
- destroyed units leave presentation-only wreck identities;
- gameplay hitbox/movement footprint contracts remain sane;
- 256 repeated Main Battle Tank presentation instances remain one instanced draw batch in the renderer test fixture;
- CI compiles runtime assets before the real Windows D3D12 smoke path.

## Current boundary

This is the first production-textured Directorate unit visual baseline, not final high-detail hero art. Shared Base Color/Normal/ORM textures are now active through the production GPU material path. Higher-resolution unique maps where genuinely justified, skeletal animation, track/wheel animation, articulated gun elevation/recoil, portraits, audio, and higher-fidelity destruction can extend the stable contracts without changing gameplay IDs or creating a parallel runtime asset path.

## VFX integration

Directorate weapon and damage visuals use the shared presentation VFX contracts documented in [Combat, Destruction, and Logistics VFX](CombatAndLogisticsVfx.md).

The compiled unit sockets are now active presentation anchors: `weapon_muzzle` supplies muzzle origin, while logistics-family sockets can anchor cargo/supply effects. Missing socket/runtime data falls back to the unit transform without changing weapon or supply simulation.

Damage-state smoke/fire/sparks and destruction bursts are derived from authoritative health/wreck state. They do not replace the existing unit material/geometry damage treatment or create additional combat authority.

## Dedicated infantry and wreck production

Both infantry roles now have four separately inspectable figure groups, leader
equipment, geometric damage/critical attachments through every LOD, and discarded
gear wrecks. Ground vehicles leave a burnt-out shell.
Stable simulation IDs, muzzle origin and gameplay movement/selection remain
unchanged. Source mappings, resource measurements, native imagery and open
near-view/animation/art gates are in
[Infantry and battlefield production](InfantryBattlefieldProduction.md).

## Dedicated combat and support vehicle production

Scout Vehicle, Self-Propelled Artillery, Cargo Truck and Supply Truck now own
editable metre-space component kits, three distinct LODs and dedicated damage,
critical and wreck geometry. Cargo/Supply share chassis and cab templates while
retaining distinct payload silhouettes. Scout and Artillery use separate weapons
through the existing articulated turret path. Stable primary/LOD/material/collision
IDs, authoritative dimensions and existing muzzle/cargo/transfer sockets remain.

Cached state bindings retain all seven infantry/vehicle families and warmed
allocation behavior. Metric rigid rotations preserve wheel radius and cannon
length under nonuniform unit scale. Owned active artillery missions supply only
bounded visual aim; gameplay missions and trajectories remain authoritative.
See [source, native comparisons and remaining acceptance](CombatSupportUnitProduction.md).

See [Asset Pipeline](AssetPipeline.md) and the [procedural CPU atlas producer](ProceduralPbrProduction.md) for isolated source generations, production-promotion rules and the unchanged runtime budgets.
