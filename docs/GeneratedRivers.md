# Generated rivers

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

A generated map can have no river, one river or two rivers. A river divides the map from the north to the south border. Nobody can cross the water except on two bridges and one ford per river, so the crossings decide where armies meet and where convoys go.

## Choose it

- **Menu:** the **Water** row of a generated skirmish map. No river is the default.
- **Map compiler:** `--rivers 0`, `1` or `2` with `--generate-map`.
- **Code:** `GeneratedMapRecipe.WithRivers(count)`.

The number is stored through the profile names of the terrain and the geography. A recipe without a river writes the same bytes as before, so older maps, seeds, saves and replays keep their identity.

| | Terrain profile | Geography profile |
| --- | --- | --- |
| One river | `terrain.landforms.rivers.v1` | `geography.strategic.two-player.river.v1` |
| Two rivers | `terrain.landforms.rivers.v1` | `geography.strategic.two-player.two-rivers.v1` |

## Shape

`RiverPlanner` looks for the cheapest way over low ground, with bends that differ from map to map. Then it carves an even bed with gentle slopes. In flat country the river lies up to 12 m below the land around it.

- The map looks the same after half a turn around its middle, so both sides have the same way to the water. With two rivers, the ground between them is contested.
- The water is 56 m wide and 3.2 m deep. On every second map two quiet reaches widen to lakes of 120 m.
- Each river has a bridge near the south border, a bridge near the north border and a ford in the middle.
- A river stays straight for 128 m beside a crossing, so a road meets it at a right angle.

Water and banks are part of the static navigation obstacles. The simulation needs no other rule for them. Bridges and fords are ordinary [crossings](ProceduralStrategicGeography.md): they can be destroyed, close the road above them and are repaired by engineers.

## What a valid map needs

Besides all other checks of a generated map:

- Every base, deposit and site can be reached by infantry, wheeled and tracked vehicles while any single crossing is destroyed.
- The way to the nearest crossing differs by at most 15 percent between both sides.
- Only the state in which all crossings are destroyed may divide the map.

A layout that misses one of these is tried again with another river, at most sixteen times. After that the seed is rejected with the reason.

`ForgeLine.MapCompiler --survey-generated-maps --side 8 --rivers 1 --first 1 --count 100` counts the seeds that give a valid map.

| Map | Rivers | Valid of seeds 1 to 100 |
| ---: | ---: | ---: |
| 2048 m | 1 | 100 |
| 2048 m | 2 | 96 |
| 3072 m | 1 | 100 |
| 3072 m | 2 | 100 |
| 4096 m | 1 | 100 |
| 4096 m | 2 | 100 |

## Places at the water

With a [settlement profile](ProceduralSettlements.md), towns and villages prefer ground near a crossing, and long fields lie along the banks. Maps without a river keep their places.

## Picture

`MapWater` reads the points of the rivers from the map. The water, its foam, the wet banks, the reeds, the minimap and the ground below the surface all use the same points. The rivers continue into the land around the map.

The reference scene `MapRiver` shows a bridge of a generated map for picture comparisons.
