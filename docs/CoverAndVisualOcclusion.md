# Cover and visual occlusion

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

## Player operation

Open the Sensors strategic layer (Sight in the selector of the minimap) to find authored ground gameplay areas. Green outlines mark infantry cover; amber outlines mark visual screens. The labels describe public map data, not enemy occupancy. Sensor rings remain maximum ranges rather than guarantees of identification.

Hold G to see what the selected unit can see and hit, and Shift+G to see the same from the ground under the pointer before ordering the move. The key can be changed like any other gameplay key.

| Ground | Meaning |
| --- | --- |
| Green | the unit sees a target there and can hit it |
| Blue | it sees the target but cannot hit it: too far for the weapon, or something blocks the shot |
| Yellow | it can hit the target if another unit sees it |
| Red stripes | in range, but terrain, a house or a screen blocks everything |
| No color | out of range |

Labeled rings show the exact ranges. Artillery fires over terrain, so it only shows its minimum and maximum range. With several units selected, the first own unit that can see or fire counts. While infantry is selected, all cover areas are outlined with their damage reduction, without opening the Sensors layer. Brackets on the ground mark up to 64 places beside walls, wrecks and trees and in craters within 40 m of the first selected squad. The closed side of a bracket points at the obstacle and is the side that protects. A second line means heavy cover, a ring is a crater. [Preview with a screen and terrain in the way](evidence/sight-preview/screen-and-ridge.jpg).

The preview asks VisualOcclusionPolicy and TerrainLineOfFirePolicy, the same rules as the simulation, in its own instances on the client thread. It reads only public map data, the houses that still stand, the buildings that the player sees and the copied ranges of the own unit, so it uses nothing from the sensors' trace budget and reveals nothing about enemies. It checks 96 directions with 32 steps each, at most 512 cells per client update, and shows a new picture once it is complete. Targets are assumed to be as low as the lowest unit (0.9 m), so taller units can be visible where the preview shows blocked ground, but never the other way round. At the longest range a cell is about 10 m by 21 m, so the edges of blocked ground are approximate.

Move units through the existing movement commands. A single owned unit's selection-status or hover tooltip reports its current cover and screen from a completed simulation tick. Idle infantry under fire [runs into cover nearby](CombatOrdersAndReadiness.md#idle-infantry-takes-cover) by itself unless it is set to hold its exact position. No other stance, resource, order queue or UI-owned protection state is introduced. An infantry unit in cover shows its direct-damage reduction; a vehicle in the same region explicitly has no infantry protection. A screen at an owned unit's position is not a promise that every opposing observer is blocked.

## Infantry cover rule

TacticalAreaDefinition is explicit authored World data. A covered Infantry target receives the strongest overlapping multiplier, never their product. Current maps author a 0.65 multiplier: 35% less direct weapon damage. The lookup uses authoritative horizontal target position at damage resolution. It is an omnidirectional occupation rule, including fire from within the same area, rather than wall-facing or ballistic simulation.

Completed [trenches](BuildingPlacementAndConstruction.md#field-defences) are cover as well, with a multiplier of 0.6. `CoverMap` combines them with the authored areas and always uses the stronger protection. They do not count towards the limit of 32 areas and never hide anything. See [the decision](adr/BuiltCoverOutsideAuthoredAreas.md).

The existing damage owner applies this after directional armor and before Health, suppression, retaliation and destruction. Suppression from damage consequently follows the actual reduced health loss. Suppression from [shots that land nearby](CombatOrdersAndReadiness.md#suppressive-fire) is multiplied by the same value, taken at the position of the infantry that is suppressed. Each path applies cover once: damage carries it through the lost health, nearby fire carries it directly, and a unit that is hit takes the stronger of the two instead of their sum. Only normal known direct weapons participate. Vehicles, buildings, bridges and developer damage do not receive this modifier. Shell fragments are only reduced by trenches and craters. Cover neither blocks a projectile nor adds weapon accuracy, morale, movement or supply effects.

Cover and screens are independent fields. A green area need not conceal anyone; an amber screen need not reduce damage. Materials, meshes, shadows, atmospheric fog and the small scattered stones and trees of the vegetation have no implicit protection or intelligence effects.

## Cover beside walls, wrecks, trees and in craters

Besides the outlined areas and trenches, a squad finds cover beside almost everything that would stop a bullet. `DerivedCoverSystem` places one spot for every 6 m along each side of an obstacle and keeps them up to date in `CoverMap`:

| Obstacle | Direct damage | Notes |
| --- | ---: | --- |
| Houses, finished buildings of all players, barrier walls | 55 % | every side that is at least 2.4 m long |
| Stone and concrete fences from 1.2 m height, large rocks, wrecks of vehicles and burnt cars | 55 % | wrecks stay until [engineers recover them](CombatOrdersAndReadiness.md#recovering-wrecks) |
| Rubble of a collapsed house, hedges, rows of trees, lower fences | 75 % | a row has trees at most 11 m apart |
| Craters | 75 % | against fire from all sides, and shell fragments too |
| Old trenches of the [battlefield arrangement](ProceduralSettlements.md#arrangement-of-the-battlefield) | 75 % | against fire from all sides |

- A spot protects against shots that come within 60 degrees of the direction of its obstacle. Fire from the side or from behind does full damage, so flanking works. Areas, trenches and craters protect on all sides.
- A squad uses a spot within 3.2 m. The strongest protection counts and nothing adds up.
- Artillery shells that burst on the ground leave craters. New ones within 4 m of an old one do not count, and at most 256 are kept: the oldest is forgotten first. Only the crater positions are saved, in the domain `world.craters.v1`, and only if there are any. All other spots follow from the map and from what is saved already.
- A hedge, fence or tree that a tracked vehicle or a shell [has broken](BreakableScenery.md) gives no cover any more.
- Houses block whole cells of the navigation grid. A route on foot now ends at the requested place if the ground there is free and nothing stands between it and the middle of the next free cell. Before, it ended in that middle, up to 16 m away from the wall. Vehicles are not affected.
- Idle squads under fire look for spots like for any other cover, but only for those on the right side. A squad whose wall is on the wrong side looks again after five seconds.
- A squad [inside a building](CombatOrdersAndReadiness.md#infantry-in-buildings) has the protection of its walls (40 % damage) instead.
- Squads that stand at a spot kneel behind it. Squads that only walk past stay on their feet.

`CoverSpotBenchmarks` measures 10,000 spots in the same container. A thousand hits on infantry take 0.05 ms, all searches that one tick allows take 0.05 ms, and a new crater takes 0.05 ms.

## Visual sensing and radar

Normal match runtime supplies VisualOcclusionPolicy to BattlefieldIntelligenceSystem. Enemy candidates still require range, signature, faction and scheduled-scan eligibility. Identification additionally requires:

- no authored visual-screen intersection in horizontal ground geometry, except within 32 m horizontally;
- a clear sampled ground sight ray, using source eye height 2 m and target eye height 1.5 m above their authoritative transforms, with 0.1 m terrain clearance;
- available bounded trace work.

Screens act as ground visibility columns. A ray entering, leaving or crossing one is blocked outside the close-distance exception, including two distant units inside the same screen. The exception bypasses screens only; intervening terrain can still prevent observation. This first implementation does not model foliage density, material transparency, roofs, windows, aerial sensing or an elevation range bonus.

TerrainLineOfFirePolicy remains the separate weapon eligibility rule. Visual screens do not become movement obstacles or ballistic walls. Once exact identification is lost, ordinary tactical availability prevents direct entity tracking; existing coordinate artillery missions may still use legitimate last-known information.

Radar detection retains signature, range, scan cadence, power and technology gates. It ignores visual screens and terrain for detection. Detected-only contacts store the nearest point on the logical intelligence grid (32 m spacing under current match settings), with Y=0, an opaque key and observation tick; they carry no identity key or resolvable current target. Rounding is deterministic and idempotent for existing grid points, including the origin. Existing artillery processing projects the copied coordinate onto public terrain before firing. Actual hostile transforms are not read to refine that coordinate.

Radar identification still requires its configured/technology-enabled identification range, and now also a successful bounded visual trace. A blocked or unadmitted identification attempt can therefore produce only coarse Detected information. A different permitted observer may identify the same enemy normally. Previously known positions remain historical observations with their original tick, not fresh hidden tracking.

Terrain fog cells retain the existing explored/range-coverage semantics. A Visible terrain cell does not authorize an enemy entity: current Identified contact state remains the presentation/selection/direct-target gate. Hidden enemy health, inventory, readiness, cover occupancy and other private state are never added to these read models.

## Houses, rocks and buildings

On maps with settlements a unit behind a house can neither be seen nor hit, and it cannot see or hit anything through the house either. `SolidObstacleSet` holds one upright box for each obstacle, turned like the obstacle itself:

| Obstacle | Box |
| --- | --- |
| Houses of a settlement | walls and full height until the house is rubble; a house of at least 18 m keeps a core of 40 % of its size |
| Finished buildings of all players, barrier walls and weapon positions | their footprint and height; trenches and construction sites never block |
| Rocks and barriers that belong to the map | the size of the model, for rocks 80 % of its width |

`VisualOcclusionPolicy` and `TerrainLineOfFirePolicy` ask the same set, so it applies to identification, target selection, the last check before a shot, suppressive fire and the sight preview. Sight uses the eye heights above. Shots use 1.5 m above the position at both ends, so the line is the same for both sides. The building that a unit stands in, or that is the target itself, does not count.

An obstacle of up to 3 m, such as a barrier wall, is low. Everybody who stands looks and shoots over it. Infantry under fire ducks by 1 m, and pinned infantry by 1.8 m. Then the wall hides and protects it, but it cannot shoot over the wall either. Enemy shells still hit a wall on their way as before.

A shell from a direct weapon that meets a house bursts there and damages it like any heavy impact near it. Shells that meet an own building burst without damage. Suppressive fire ends at the wall. Artillery flies over everything and bursts on the roof if a building stands where the shell comes down.

A unit with an attack order drives on until its line is free. If a house hides the target completely, the unit drives to the place where its side saw the target last, within the usual pursuit limit. On maps without settlements the set stays empty, and all rules work as before.

`SolidObstacleSystem` updates the boxes at the start of the order phase, so a collapsed house opens the line in the next tick. The boxes are derived from the map, the health of the houses and the finished buildings, and are never saved. They lie in squares of 32 m. A check only visits the squares along its line, and the limits for sight checks below stay the same.

`TownFightBenchmarks` lets 400 units fight among houses for 100 ticks. On a shared four-core Linux container a tick takes 25.6 ms with solid houses and 28.3 ms without them, so the checks cost less than the shots and searches that houses prevent. Memory per tick does not change.

## Smoke

[Smoke clouds](CombatOrdersAndReadiness.md#smoke) act like authored screens that come and go. `SmokeScreenSet` holds the circles of the current tick. A sight line that touches one is blocked with `SmokeOccluded`, except within 32 m horizontally. Like a screen, a cloud has no height, does not affect radar detection and does not stop projectiles.

A target behind new smoke is lost at the next scheduled scan of the observer. From then on it follows the rules for last known positions, so direct fire at it stops while coordinate artillery can still use the old position. The [sight preview](CameraAndInput.md) of a selected unit includes the visible smoke.

## Bounds and ordering

A TacticalAreaSet copies, validates and ordinally sorts at most 32 unique areas. Bounds and multipliers are finite; multipliers lie between 0.5 and 1. Areas must fit the map. A direct infantry impact performs at most 32 area checks and one lookup of built cover, and so does each infantry unit that nearby fire suppresses. Sight traces perform at most 32 screen checks, 64 smoke checks and 64 interior terrain samples at nominal 8 m spacing. Longer terrain traces or missing samples do not grant visibility.

`SmokeSightBenchmarks` measures the most sight checks of one tick (2,048) in a Linux container. They take 3.2 ms without smoke and 3.7 ms with the maximum of 64 clouds.

New trace work is capped at 2,048 attempts per simulation tick and 128 per sensor, shared with radar-identification checks. A deterministic rotating sensor-slot window divides admission across current visual/radar components; inactive or not-due slots can leave work unused. Spatial candidate starts rotate by scheduled scan ordinal and stable source index; the existing spatial query remains the broad phase and the retained bridge list contains at most 32 entries. The sensor that found an enemy checks it first in the next tick, and an enemy that one sensor has identified costs the others no trace. So a known enemy stays in view however many units share the traces, and the rest of them looks for new ones. This memory holds one entry per visible enemy and is not saved, because loading replays the match. Index-free compositions retain the existing fallback candidate enumeration. Budget pressure may delay exact acquisition; exhaustion means no new identification, never proof that a location is clear.

Copied overlay geometry contains at most 32 regions, four terrain-projected corners each, 128 outline segments and at most 16 labels (eight in All). Existing rendering limits remain unchanged. No performance gain or final layout acceptance is claimed.

## Authored geography and identity

Both registered maps use map revision 2 and artifact format 4. Existing terrain recipes, resources, road topology, decorative instances and Directorate catalogs remain unchanged. Each map deliberately contains four cover areas and two screens.

| Map | Cover rectangles, X/Z meters | Screen rectangles, X/Z meters |
| --- | --- | --- |
| Central Divide | west bridge 1280–1400 / 850–895; east bridge 1672–1792 / 850–895; west ford 1260–1380 / 2300–2345; east ford 1692–1812 / 2300–2345 | west 890–1010 / 650–740; east 2062–2182 / 650–740 |
| Split Basin | west basin 840–940 / 1175–1220; east basin 1108–1208 / 1175–1220; west outer 820–920 / 1815–1860; east outer 1128–1228 / 1815–1860 | west grove 560–660 / 1540–1680; east grove 1388–1488 / 1540–1680 |

Registered map SHA-256:

- Central Divide: `16d5ec84d015f468d4bd3933b8106071892ee35b92b207b01ef09d8b3e8b17c9`
- Split Basin: `03852b8a51b5b55cc09a122ec18c550a4b9994543a809422795b8ea5b1230c3c`

Artifact capture, reconstruction and authoring comparison include tactical areas and map revision. The runtime JSON, mandatory sidecars and registered identities change together. Format 3 and earlier compiled maps are explicitly rejected; no reader silently supplies tactical rules to an old registered artifact.

## Save/replay and acceptance

Envelope 1 and payload 11 remain. Authoritative schema 16 covers changed damage/sensing rules, grid-rounded detection and the world.tactical_areas checkpoint domain. Existing movement, attack and fire-mission commands reconstruct the behavior. No new player command or dynamic cover component is necessary. Schema 15 and earlier saves/replays are incompatible before reconstruction; historical hashes and qualification records remain unchanged. See [recovery](SaveLoadReplayAndRecovery.md#cover-and-visual-occlusion-compatibility) and the [architecture decision](adr/ExplicitCoverAndVisualOcclusion.md).

Implemented — manual acceptance pending. The exact current master source tree is absent from the local mirror, so affected product compilation could not be performed here. Source and authored JSON/sidecar preparation are not MapCompiler qualification. No tests were created, changed, built or run; no smoke, benchmark, native qualification, workflow dispatch or rerun was initiated. Existing gates and fixtures are unchanged.

Manual acceptance should cover both maps, entering/leaving/overlapping cover, infantry versus vehicle and artillery damage, the screen boundary and 32 m exception, hills and clear rays, multiple opposing observers, pure radar versus identification, last-known contact privacy, unavailable trace work, UI scales and Save/Replay continuation. Prior map, combat and intelligence measurements do not qualify these new rules.

Automatic CI on initial head e8af4c1 completed its Build step. Later Save/Replay cases exposed the existing congestion-checkpoint span-constructor JSON failure; the authoritative projection now reuses the prepared fleet-work DTO copy. The two old contact-hover fixtures also exposed the difference between shifted cell centers and existing copied grid points; deterministic nearest-grid rounding keeps those observations stable while retaining coarse radar measurements. No fixture or assertion was changed. The separate movement comparison failed while serializing Vector3 spans in its unchanged baseline benchmark; that baseline qualification remains unresolved and is not claimed as passing.
