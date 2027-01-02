# Procedural settlements

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

Generated maps contain villages, towns, housing estates, factories, farms and fields. The same recipe always builds the same places. The authored maps Central Divide and Split Basin [got their places](#authored-maps) from the same generator.

![A generated map before and after](evidence/settlements/town-before-after.jpg)

![A village on the same road before and after](evidence/settlements/village-before-after.jpg)

![A factory](evidence/settlements/factory.jpg)

## Landscapes

New Game offers four landscapes for a generated map. The first three set `SettlementProfileId` in the [map recipe](GeneratedBattlefieldMaps.md):

| Landscape | Profile | Contents on a 3072 m map |
| --- | --- | --- |
| Countryside | `settlement.countryside.v1` | 6 villages, 14 farms, about 80 fields, one factory and one housing estate |
| Town | `settlement.town.v1` | up to 3 towns with 4 to 9 blocks, 4 estates, 2 villages, 2 factories, 6 farms |
| Industry | `settlement.industrial.v1` | 7 factories, 3 estates, 3 villages, 6 farms |
| Desert countryside | `settlement.desert.v1` | 8 villages of walled yards, 18 single yards, palm gardens; only with the [desert climate](MapClimates.md#desert) |
| Desert town | `settlement.desert_town.v1` | up to 3 towns with 16 to 30 plots, 3 villages, 8 single yards; only with the desert climate |
| Nature | none | the terrain without settlements, as before |

Other sizes scale these numbers with the area. A place is left out when the map has no free, level ground for it.

A recipe without a profile does not write the property. Its manifest, hashes and saves are byte for byte the same as before settlements existed.

## How a map is built

`SettlementGenerator` runs after the strategic layout has passed its checks. It uses only integers and the map seed.

1. It reserves the starts with their nearby deposits, the sites, all resources, the map border and the roads.
2. It compares up to 64 candidates for each place and takes the one with the most free, level ground. Villages lie on a road and their houses follow its bends. Towns prefer the middle of the map.
3. It places every model on a raster of 2 m cells, so nothing overlaps. Buildings also need level ground under their corners; a foundation of 1.5 m covers the rest of the slope.
4. Ruins are most frequent between the two sides.
5. The complete map passes the operational and strategic audit again. If buildings make the way to a deposit much longer for one side, the generator tries other places, up to eight times.

## Authored maps

New Game lists each authored map twice. The entries with settlements are the revised ones that follow the [arrangement of the battlefield](#arrangement-of-the-battlefield):

| Entry | Key | Contents |
| --- | --- | --- |
| Central Divide | `central-divide.settled.v3` | 3 towns, 2 villages, 4 estates, 2 factories, 6 farms |
| Split Basin | `split-basin.settled.v3` | 2 villages, one estate, one factory, 6 farms |
| Central Divide / Nature | `central-divide.directorate.v1` | the map as before |
| Split Basin / Nature | `split-basin.directorate.v1` | the map as before |

`central-divide.settled.v1` and `split-basin.settled.v1` have the same places without the arrangement. The `.v2` maps have the arrangement, but not the [resource fields](ResourceDepositsAndExtraction.md#amounts-and-fields). New Game no longer offers them, but saves, replays and `--scenario` still use them, so nothing that was saved is lost.

![Central Divide before and after](evidence/settlements/central-divide-before-after.jpg)

![A village on Central Divide before and after](evidence/settlements/central-divide-village-before-after.jpg)

![Split Basin before and after](evidence/settlements/split-basin-before-after.jpg)

The entries without settlements keep their files, digests and keys, so older saves, replays and the practice lessons load as before.

`SettledBattlefields.Create` runs the generator with a fixed seed on the authored definition. It also keeps crossings, blockers and authored scenery free. The seeds were chosen so that both sides have about the same number of places and the strategic audit reports nothing new. The finished places are stored in the map file with revision 3, the revised ones with revision 4. A match reads them from there, so a later change of the generator does not change these maps.

To write the files again after an intended change, run the [map compiler](Development.md) with `--scenario central-divide.settled.v1` or `--scenario split-basin.settled.v1` (the later maps end in `.v2` and `.v3`), and copy the new digest to `ScenarioRegistry`.

## Arrangement of the battlefield

A map recipe can name a `CompositionProfileId`. With `composition.strongholds.v1` the generator arranges the ground between the places after it has built them. It never moves a building. Seeded skirmishes with settlements and both revised authored maps use it.

1. **Landmarks.** A place without anything high within 620 m gets a church, a water tower, a silo or a chimney, so that everybody finds the way.
2. **Old positions.** Around every contested site lie trenches, craters, burnt cars and concrete barriers of an earlier fight. Both sides can use them. They are flat and stop no vehicle.
3. **Covered approaches.** Every side of a village, town, estate or factory gets a line of walls, hedges, rows of trees, craters and trenches that reaches 190 m into the open ground. A squad never has to run more than 40 m from one cover to the next. Lines like this also join neighbouring places.
4. **Open ground.** Between those lines the 110 m in front of a place stay free of wild trees, so defenders have a clear field of fire.
5. **Balance.** The player with the longer ways to cover gets more of it until both halves are nearly equal.

Bases, deposits, crossings and steep slopes stay free. If they take up more than 40 % of the ground on one side of a place, no covered way is required there.

![A covered approach before and after](evidence/battlefield-composition/approach-before-after.jpg)

`MapComposition.Measure` determines the values below, and the [map audit](StrategicMapBalanceAudit.md) stores them for authored maps. *Way to cover* is the average distance from any point to the nearest cover, at most 200 m. *Open ground* is the share of points without cover within 40 m. *Line of sight* is the average distance that a standing soldier sees in eight directions, at most 600 m. The arrangement hardly changes it, because the shape of the land decides it.

The values without and with the arrangement, for the authored maps and ten generated ones with 12 × 12 chunks:

| Map | Covered approaches | Way to cover, both sides | Open ground, both sides | Landmarks | Difference between the sides |
| --- | ---: | ---: | ---: | ---: | ---: |
| Central Divide | 21 % → 100 % | 138 / 130 m → 97 / 96 m | 86 / 82 % → 71 / 68 % | 7 → 13 | 6 % → 4 % |
| Split Basin | 0 % → 100 % | 124 / 124 m → 80 / 79 m | 82 / 82 % → 67 / 64 % | 7 → 8 | 0 % → 4 % |
| Countryside, seed 17 | 18 % → 100 % | 126 / 123 m → 73 / 76 m | 84 / 79 % → 70 / 68 % | 11 → 13 | 6 % → 4 % |
| Countryside, seed 3 | 4 % → 100 % | 131 / 125 m → 107 / 104 m | 84 / 83 % → 74 / 73 % | 10 → 11 | 5 % → 2 % |
| Countryside, seed 4 | 14 % → 100 % | 125 / 116 m → 105 / 103 m | 81 / 81 % → 72 / 73 % | 12 → 12 | 7 % → 2 % |
| Town, seed 5 | 11 % → 100 % | 122 / 174 m → 50 / 47 m | 79 / 93 % → 55 / 56 % | 5 → 8 | 30 % → 6 % |
| Town, seed 9 | 5 % → 100 % | 158 / 134 m → 51 / 52 m | 90 / 84 % → 60 / 57 % | 8 → 11 | 15 % → 5 % |
| Town, seed 11 | 8 % → 97 % | 148 / 140 m → 94 / 97 m | 88 / 85 % → 73 / 71 % | 10 → 13 | 5 % → 4 % |
| Industrial, seed 21 | 2 % → 100 % | 144 / 151 m → 110 / 108 m | 87 / 90 % → 74 / 75 % | 24 → 26 | 5 % → 1 % |
| Industrial, seed 23 | 5 % → 100 % | 150 / 148 m → 113 / 111 m | 87 / 89 % → 76 / 75 % | 21 → 21 | 2 % → 1 % |
| Desert, seed 17 | 3 % → 100 % | 142 / 134 m → 101 / 102 m | 89 / 85 % → 77 / 73 % | 4 → 8 | 6 % → 5 % |
| Desert, seed 19 | 3 % → 100 % | 146 / 125 m → 79 / 77 m | 90 / 84 % → 75 / 70 % | 6 → 9 | 14 % → 7 % |

*Covered approaches* counts the sides of all places with cover at least every 40 m. On the crowded map of seed 11 one step of one side is 41 m long. The last column compares the way to cover and the open ground of the two players.

## Effect in a match

- Intact, damaged and ruined buildings are navigation obstacles. Vehicles and infantry drive and walk around them. Opposite fronts in a town are 34 m apart, so a 16 m navigation cell always stays free between them. A turned building is split into short boxes. On maps of real places each box is a strip of 3 m across the building, so the boxes hardly reach beyond its walls.
- With more than 256 obstacles, vehicle navigation looks only at those near moving units.
- Nothing can be built inside a building.
- Infantry inside a village, town, estate or factory takes 15 % less damage. Farms give no cover.
- Fences, cars, lamps, crops and trees are scenery without collision.
- Heavy-weapon impacts damage nearby buildings; small arms do not. Each building keeps its existing object index in the settlement plan as its stable identity. Wood, brick, concrete and metal determine its initial strength. Only changed integer health is stored in a compact state table, without adding simulation entities.
- Buildings progress through intact, damaged, ruined and rubble. Rubble opens the footprint to infantry and reduces vehicle speed to 55% for wheels and 70% for tracks. Buildings at least 18 m tall retain a smaller blocked core. Spawn search, placement and the current collision/navigation snapshots use the updated geometry. All civil collapses of one tick share a single topology publication; unchanged ticks do not rebuild it.
- Buildings [stop sight and shots](CoverAndVisualOcclusion.md#houses-rocks-and-buildings) until they are rubble. Visible damage and collapse animation are separate work; this simulation change does not replace the authored scenery models.

## Drawing

`SettlementPlan.Objects` become instances of the [chunk decoration](ChunkDecorationRendering.md); they are not simulation entities. Buildings and fields are landmarks: they keep their size in the overview, while plants and small objects thin out. Streets use the road pieces in their own width. Yards, fields and tracks add worn earth to the ground, at most 24 areas per terrain chunk.

### Roads and junctions

`RoadAxes` knows the middle lines of all roads and streets of a map. `CrossingVisualLayout` draws them as straight pieces and joins them where they meet:

- **Corners:** a road goes on until its outer edge meets the outer edge of the next road, and its border follows around the corner.
- **Borders:** a border is cut where another road covers it. What remains beside a slanting road lies below that road.
- **Streets:** a street that stops up to 12 m before another road is drawn up to it. One that runs up to 16 m past the last road is cut back. Two streets that are shifted sideways against each other get a border around the step.
- **Ends:** a border closes the end of a street that leads nowhere, and a worn track goes on from there for about 50 m and fades. Dead ends of up to 33 m are not drawn.
- **Resources:** the ground around a deposit leaves roads free.

![A junction and the end of a street before and after](evidence/settlements/road-junctions-before-after.jpg)

Only the picture changes. Road links, navigation and the identity of a map stay as they are.

## Models

`python build/Author-Settlement.py` creates all 168 models and one shared texture atlas from [`settlement.kit.json`](../assets/source/world/authoring/settlement.kit.json). It needs NumPy and Pillow. Each recipe has a seed, a size and materials. A variant names another recipe with `like` and changes some values.

| Part of the generator | Contents |
| --- | --- |
| `build/settlement/models.py` | the outline of every model and its reduced forms |
| `build/settlement/city.py` | the houses of a big city: closed rows, corner houses, blocks around a courtyard, the parish church |
| `build/settlement/details.py` | openings, doors, roof courses, gutters, balconies, stairs, railings |
| `build/settlement/near.py` | the fittings of every kind of building in its near form |
| `build/settlement/props.py` | the 26 things that stand in yards and on streets |
| `build/settlement/damage.py` | derived damage stages, grounded rubble and clipped large-building collapse sections |
| `build/settlement/surfaces.py` | the atlas: plaster, brick, concrete panel, metal sheet and wood with wear, panes, roofs, signs |

Derived settlement damage uses a separate `damage` subfolder and `damage-exports.json`; it does not enter the procedural model-choice palette or the intact `exports.json`. `--damage-only` generates those variants without rewriting intact meshes or textures. Every derived LOD keeps its original normalization bounds and pivot. The four damage states, faction-owned knowledge and pending qualification are described in [settlement building damage](SettlementBuildingDestruction.md).

![Town, housing estate and factory before and after the second generation of buildings](evidence/settlements/buildings-before-after.jpg)

A building has three forms, and large ones a fourth:

- The near form has real window and door openings, frames, sills, roof courses, gutters, chimneys and stairs. Most have 1,500 to 6,000 triangles; sheds and garages need fewer.
- The two reduced forms have the same outline and the same windows, painted on flat walls. They fix the size of a model. The generator stops if the near form is larger, so a change of the detail never changes a footprint.
- Houses that reach nine meters or more also have a [view card](Graphics.md#view-cards) for the overview. From 80 m a card would be too blurred, so the [landmarks](RealPlaces.md#landmarks) keep their last reduced form.

A building changes to its first reduced form when a meter covers fewer than five pixels, to the last one at 1.6 pixels and to its card at 0.9 pixels. Every building does so up to a quarter earlier or later than its neighbors, so a town never changes at once. The detail setting for objects scales both values.

A field consists of equal pieces of 8 m. Three things keep them from showing. Half of the pieces lie the other way round, their brightness follows soft areas of 20 to 50 m instead of each piece, and the rows are not quite straight. When a meter covers fewer than about 1.6 pixels, a closed surface takes the place of the single rows. Both far forms show only the middle of their cell of the texture, and little of it per meter. Otherwise the smallest texture levels, where all cells run together, would give a field the colors of other things.

![Fields from far away before and after](evidence/settlements/fields-before-after.jpg)

The triangles of the near form are sorted by part: walls, floors, roof, fittings. `exports.json` lists the range of each part, so that damage can use them later.

`windows.json` lists where soldiers can look out of a model: the windows of each wall with their height, and the edge of a flat roof. [Infantry in buildings](CombatOrdersAndReadiness.md#infantry-in-buildings) uses it. The game contains the file, so commit it together with the models.

![The 18 kinds of city houses, intact, damaged, ruined and as rubble. Offices and shops are among them, a large hall and the parish church.](images/places/city-models.jpg)

The generator does not place the 24 models from `town_narrow` to `town_corner_b`. They stand on [maps of real places](RealPlaces.md#houses).

After a change, copy the sizes from `exports.json` to `SettlementCatalog.cs`; a test compares both. Append new models at the end, because the order is part of the map identity. The trees of villages are drawn with plants of the [forest kit](Graphics.md#forests).

## Looks and yards

`SettlementYards` adds two things when a match is drawn. Both follow from the plan of the map, so they are the same in every match and on every computer:

- **Looks.** 19 buildings have one or two variants with other walls, roofs, shutters and wear, but the same size. Equal houses within 60 m get different variants or a different brightness.
- **Yards.** Every building gets things by its kind: woodpiles, beds, laundry and hen houses at houses, playgrounds and carpet racks at apartment blocks, pallets and dumpsters behind shops, pipes and scrap at factories. Stops, kiosks and benches stand on the pavements of streets. Nothing overlaps a building, a street, a field or another object.

They are scenery without collision. Because the map does not contain them, all existing maps, saves and replays get them without a new identity.

## Tests

`MapCompositionTests` check the covered approaches, the balance of both sides, repeated generation and the identity of maps without an arrangement. `SettledBattlefieldTests` compare the stored authored maps with the generator and with the maps without settlements. `TownDriveTests` send trucks and tanks through towns. `SettlementTests` cover repeated generation, free bases and roads, foundations, plants, saved packages, the identity of maps without settlements and building placement. `SettlementPresentationTests` and `SeededSkirmishTests` cover the overview, looks, yards, streets, ground limits and the menu. `RoadJunctionTests` look at every junction of nine maps from above: no border lies on a road, every road is closed on all sides, and no road ends in the open.

`SettlementBuildingDestructionTests` covers stable identities, unchanged original geometry, four damage stages, small-arms immunity, heavy impacts, reduced tall-building cores, spawn/placement release, opened vehicle collisions, 200 collapsed buildings with one topology publication, and real artillery-command reconstruction through saves and replays.

For isolated CPU qualification, set `FORGELINE_SETTLEMENT_QUALIFICATION_OUTPUT` to a fresh JSON path and run `SettlementBuildingQualificationTests`. It uses seed 2026, the settled Central Divide Validation recipe with both normal computer opponents, 32 warmup ticks and 256 measured ticks after a synthetic 200-building collapse cohort. The first rebuild tick, p50/p95/p99, longest tick and allocations are retained, with a tick-p99 budget of 40 ms from [Visual budgets](VisualBudgets.md). This bounded synthetic cohort is separate from the unchanged natural terminal-match runs on both settled maps and from reference-machine acceptance in #583. Run it without another build, simulation, native renderer or qualification workload.

### Damage qualification

The following results use [source f9af91ca](https://github.com/DaveBeusing/Forgeline/commit/f9af91ca0911d88434949b1998411ea081e2b14b), built as `0.1.599-dev`. The isolated supplemental CPU cohort contains exactly 200 collapsed buildings, both normal computer opponents, 32 warmup ticks and 256 measured ticks. It publishes navigation once. Tick p95 is 0.8220 ms, p99 is 4.7768 ms, and the maximum is 4.9971 ms; the first rebuild tick takes 4.8553 ms. This local observation satisfies the 40 ms tick-p99 limit for that cohort. Named reference-machine confirmation remains open in [#583](https://github.com/DaveBeusing/Forgeline/issues/583).

The separate natural terminal matches preserve the Validation profile, seed 2026, configured stocks, the 80,000-tick ceiling and `--require-terminal`. Both sides are computer-controlled. These runs establish natural completion, not isolated performance:

| Registered map | Natural result | Winner | Completed tick |
| --- | --- | ---: | ---: |
| `central-divide.settled.v1` | Command core destroyed | 1 | 61,596 |
| `split-basin.settled.v1` | Command core destroyed | 2 | 59,089 |

The functional tests also inject a heavy-impact cohort inside one simulation tick, with and without a simultaneous player-command-core casualty. Both cases collapse 200 selected civil buildings with one topology publication and retain the same navigation world on subsequent idle ticks. Cargo vehicles and tanks drive through a freed footprint. Real artillery commands preserve the changed table through save reconstruction and replay. Schema-24 checksums were independently captured through the Headless host; projecting the pre-impact snapshots at ticks 0 and 20 back to schema 23 retains both historical golden checksums.
