# Large generated maps

## Status

Accepted

## Context

Generated maps ended at 4,096 m per side. The layout knows two fronts and three sites per side. On a larger map the way between the starts would only become longer and emptier. The generator worked on one core, so 8,192 m took about 22 seconds. Computer opponents on generated maps also stopped delivering resources early in a match.

## Decision

- A second layout profile, `geography.strategic.two-player.v2`, covers 17 to 32 chunks per side. It has three fronts, five sites per side, reserves behind the starts and more contested deposits. The first profile stays as it is, so every existing map keeps its hash.
- The distance between the starts grows more slowly than the map. The added room lies behind the starts and between the fronts.
- Chunks are computed on several cores. Each core writes only its own chunks, and the package puts them in a fixed order. The result does not depend on the number of cores.
- The menu offers 2, 3, 4, 6 and 8 km. From 6 km on it names the memory and time that a map needs, and warns when the computer has less.
- Deposits still keep roads and houses away, but they are no obstacles in a match. Before, trucks could not reach an extractor on a generated map.
- Trucks leave a queue whose front was built over and get a new one. The number of obstacles that traffic can watch follows the largest settlement.
- A truck that waits for fuel goes on as soon as its tank is enough. When no depot of its owner has fuel for a minute, it also spends the reserve that it normally keeps. It may carry the goods that new fuel is made of, and waiting would stop the whole economy for good.
- Computer opponents prefer building places that leave room at every loading dock, their own and the new one. If there is no such place, they take the first valid one.

## Measurements

Four cores, Linux.

| Size | Generate and write | Terrain file | Average tick with two computer opponents |
| --- | ---: | ---: | ---: |
| 8,192 m with towns | 10.3 s | 17.3 MB | 3 to 4 ms |

100 seeds each at 6,144 m and 8,192 m pass the audit without an error or a warning, both without settlements and with towns.

[The layout of an 8,192 m map](../evidence/large-maps/layout-8192.jpg). [The whole map and a battle on it](../evidence/large-maps/whole-map-and-battle.jpg), software renderer at 640x360.

## Consequences

- Every building that is placed or destroyed rebuilds the whole navigation world. On 8,192 m that tick takes 180 to 290 ms. The work on simulation speed has to solve this.
- Frame time, memory and loading time on real graphics cards are not measured yet.
