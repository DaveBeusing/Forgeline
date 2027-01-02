# Coast maps

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

A generated map can lie at the sea. The sea covers the whole north or south border and reaches into the country as a wide bay. Ships sail on it, and its shore decides where vehicles can land and where a harbour fits.

![A beach with its surf between two steep banks](evidence/coast/beach.jpg)

## Choose it

- **Menu:** **Coast** in the **Water** row of a generated skirmish map. The bases then always stand on opposite sides, so the **Starts** row is fixed.
- **Map compiler:** `--coast 1` with `--generate-map` or `--survey-generated-maps`.
- **Code:** `GeneratedMapRecipe.WithCoast()`.

The choice is stored as the geography profile `geography.strategic.two-player.coast.v1`. Recipes without a coast write the same bytes as before, so older maps, seeds, saves and replays keep their identity. A coast map has no rivers, and its contested resources always lie in fields.

## Shape

`CoastPlanner` draws the line of the shore from the seed and carves the bed of the sea, the banks and the beaches into the ground. `MapCoast` holds the result and answers for every place how far the shore is and what kind it is.

- The east side mirrors the west side, so both bases have the same shore.
- The seed decides between the north and the south border.
- The sea lies below nearly all of the country. It is 5 m deep at a harbour and up to 11 m deep further out.

| Shore | Ground | Use |
| --- | --- | --- |
| Beach | rises 3.5 m in 100 m, sand | every vehicle can leave the water here |
| Steep bank | 7 m high within 12 m, rock | blocked for everyone |
| Harbour | level for 130 m, straight shore, 5 m of water after 10 m | a place for a [harbour](ShipMovement.md); a road leads to it |

Each side has two places for harbours and one beach. Both sides share another beach in the middle of the bay. All of them are in `MapCoast.Places`.

Maps from 4,096 m have an island in the middle of the bay. Its ground is level enough for a base, and boats can land at its west and its east end. Nothing on land leads there.

![The island of a map in autumn](evidence/coast/island.jpg)

Water deeper than 0.6 m and steep banks are static navigation obstacles. The simulation needs no other rule for them. Ships read the same sea through `WaterMap`.

## What a valid map needs

Besides all other checks of a generated map:

- Every beach and every place for a harbour on the mainland can be reached by infantry, wheeled and tracked vehicles from both bases.
- The way to the nearest beach and to the nearest harbour differs by at most 15 percent between both sides.

A layout that misses one of these is tried again with another shore, at most sixteen times. After that the seed is rejected with the reason.

`ForgeLine.MapCompiler --survey-generated-maps --side 8 --coast 1 --first 1 --count 100` counts the seeds that give a valid map.

| Map | Valid of seeds 1 to 100 |
| ---: | ---: |
| 2048 m | 98 |
| 3072 m | 100 |
| 4096 m | 100 |
| 6144 m | 100 |
| 8192 m | 100 |

## Picture

`MapWater.Coast` marks the water as a sea. Its surface is the same sheet that real places use, so it needs no pass of its own.

- Long waves run toward the land. Over shallow ground they break in lines that roll in every nine seconds, so beaches have wide surf and steep banks only a thin edge of foam.
- `CoastGround` lays sand on beaches and shallow ground, rock on banks and worn earth at the places for harbours.
- The sea goes on for 1,536 m beyond three borders of the map, with its bed, its shore and its haze. No trees and fields stand in it.
- Trees and grass keep off the beaches.
- From far away the ground is drawn with large cells and its depth is moved back so that roads stay visible. The shore is left out of that, or the water would look deeper there.

The reference scene `MapCoast` shows a beach and the bank beside it.
