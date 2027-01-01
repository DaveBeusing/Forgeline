# Ship movement

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

`ShipMovementSystem` moves everything that sails. It runs in the movement phase after `AirMovementSystem` and before the spatial index. A ship has the component `ShipMovement` with its size, speed and turn rate. It has no `GroundMovement` and no flight, and the code for units on the ground does not know about ships.

No ship can be built yet. Until then only the tests use this layer.

## Where ships can go

`WaterMap` divides the map into cells of 8 m. It comes from the rivers and waters of the map definition, so a map needs no data of its own for it. `WaterLayer` answers for one size of ship which cells it can use and which way leads to the target.

| Rule | Value |
| --- | --- |
| Depth | The water is at least as deep as the draft of the ship. |
| Width | The middle of the ship keeps half of its width plus 2 m, or a sixth of its length, from the shore. The larger value counts. |
| Turning room | A ship turns around where half of its length plus 2 m is free on every side. In narrower water it goes astern. |
| Fords | Closed for all ships. |
| Standing bridge | Ships of up to 9 m in height pass. Taller ones stay on their side. |
| Fallen bridge | Closed for all ships until the repair is complete. |
| Lock or weir | Closed. It lies where two waters differ by more than 50 cm in height. |

A long bridge consists of several parts. When one part falls, ships still pass below the others. A ship that is below the bridge at that moment can leave.

A target on land or on another water moves to the nearest place that the ship can reach. A ship without a way waits with the status `Blocked` and sails on when the way opens.

## How ships sail

- A ship speeds up slowly, needs a long way to stop and sails curves. It does not turn on the spot.
- Each ship looks 9 seconds ahead and takes the course that brings it farthest without touching anybody.
- Two ships that meet pass each other on the right. In narrow water everybody stays on the right half.
- A group sails in one line where the water is narrow and keeps the speed of its slowest ship.
- Hulls keep at least 50 cm between them, always. A ship that would come closer stops.
- Ships with one target lie next to each other.
- Without fuel a ship stops and keeps its order. It sails on when it has fuel.

Move, queue, formation, line and stop work as on the ground.

## Waters of the maps

The table shows the largest connected water for three sizes of ship. `WaterMapTests` check these numbers.

| Map | Patrol boat, 18 × 5 m, 6 m high | Landing ship, 42 × 10 m, 8 m high | Frigate, 95 × 13 m, 24 m high | Widest place |
| --- | --- | --- | --- | --- |
| Cologne | 151 ha | 145 ha | 43 ha | 387 m |
| Duisburg-Ruhrort | 146 ha | 130 ha | 39 ha | 371 m |
| Rur reservoir | 227 ha | 219 ha | 195 ha | 771 m |
| Generated river | 6 ha on each side of the ford | 6 ha on each side of the ford | none, too shallow | 56 m |

- **Cologne:** small ships reach the whole Rhine. The bridges divide it into five parts for a frigate.
- **Duisburg-Ruhrort:** the Rhine, the Ruhr and most docks are one water for small ships. A frigate stays on one side of the Rhine bridge.
- **Rur reservoir:** one large lake without bridges, which has room for every ship.
- **Generated rivers:** good for boats. Small ships pass the two bridges, and the ford in the middle ends the way.
- **Central Divide and Split Basin:** their water exists only in the picture, so no ship sails there.

## Saves and replays

Ships use the same commands as all other units. Their state is rebuilt from the commands and is part of the checked state. A match without ships has the same state hashes as before.

## Cost

100 ships on a bay of 4,096 m take about 1.6 ms per tick on one core (`ShipMovementBenchmarks`), and 20 boats in a harbour about 0.5 ms. At most four new ways are searched per tick. The first ship on a map builds the layer for its size in up to 15 ms. The water map takes up to 60 ms at the start of a match, and only on maps with water.
