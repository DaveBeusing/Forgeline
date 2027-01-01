# Speed of large battles

## Status

Accepted

## Context

A simulation step has 50 ms. With 500 units per side on an 8,192 m map a typical step in battle took 99 ms, and the worst one 190 ms. Orders and movement then lag behind the picture. The most expensive systems compared every unit with every other one, sorted what nobody read in order, or copied the whole world for each moving unit.

## Decision

Every change but two keeps the results bit for bit. The state after a battle was compared before and after each step.

- **Conveyors** keep their network from one step to the next and connect it again only when a piece or a port changes. Before, every step built it anew, and the memory for that caused long pauses on a map full of industry.
- **Entity queries** in entity order walk a bit set instead of sorting.
- **Area queries** keep the entries themselves in the cells of the grid, and group 8 x 8 cells into blocks. Each entry belongs to the first cell of the query that it touches, so no set of seen entries is needed.
- **Automatic resupply, group targets and computer opponents** collect the possible depots, trucks and targets once per step. They try the cheap comparisons before the line of fire.
- **Sight** marks whole rows of a circle in tiles of 64 x 64 bits. Sensors that may trace every enemy in range no longer sort them.
- **Navigation** samples the terrain once per map and cell size. A new building only changes what is blocked. Before, every building sampled the whole map again.
- **Route search** compares a vehicle with all four sides of an obstacle at once.
- **The muzzle of a soldier** at the moment of his shot is found once for each kind of soldier, before the match. Before, every shot posed the whole soldier, and the first one also read his model from the disk.
- **Movement near trucks** builds the picture of the nearby trucks once per step and reuses its buffers. It skips bodies that are too far away before it turns or sweeps them.
- **Waiting trucks** look up the roads in their area in an index instead of testing all roads of the map.
- **Sensors** share one table of positions, hiding places and camouflage per step. Each sensor compares its range with all positions at once, several per instruction. The sensors look at the same time on all workers, and the contacts are then entered one after the other in the usual order.
- **Targets** are searched at the same time on all workers, in batches. Launchers that must not aim at the same target still choose one after the other.
- **The copy for the picture** at the end of a step is shared by up to four threads. What a side has explored is kept as one byte per cell and written row by row.
- **The picture of the nearby trucks** is refreshed for the bodies that moved within the step, not built again.
- **Sweeps over the terrain** first use a short test for upright cells, which most cells pass or fail.

Two changes affect results:

- **A group whose destination cannot be reached waits five seconds before it searches again**, or until the navigation changes. Before, it searched the whole map every second step for as long as the order stood. The selected units show that their route is blocked.
- **Only units within 200 m of a depot leave its lane through the bay.** The lane of a truck that waits far away crosses the whole battlefield. Troops that stood in it were sent through the bay and across half of the map, and the search for that way took 100 ms when hundreds of them asked in the same step.

A match with such an order or such troops therefore runs differently than before. Saves replay their commands, so a save from an older version can end in a different state then.

`ForgeLine.Simulation.Benchmarks --large-battle <map> <report.json> [units per side] [ticks] [workers]` measures a battle on any map package. It reports each system, the memory per step, the pauses of the garbage collector, and how many steps pass until an ordered unit moves.

## Measurements

500 units per side on an 8,192 m map, two computer opponents, 36,000 ticks (30 minutes of play), one thread. The machine is a virtual one with four slow processors, and another match ran beside the measurement. The report without its raw samples is in [battle-500-per-side.json](../evidence/large-battle/battle-500-per-side.json).

| Value | First 36,000 ticks measured | After the last changes |
| --- | ---: | ---: |
| Tick p50 | 57.5 ms | 38.6 ms |
| Tick p95 | 83.9 ms | 57.0 ms |
| Tick p99 | 97.2 ms | 68.3 ms |
| Longest tick | 301 ms | 239 ms |
| Ticks above 100 ms | 313 | 55 |
| Memory per tick | 5.8 MB | 4.3 MB |

The first column already contains a part of the changes. Before all of them only short runs were measured, with 99 ms for a typical tick in battle. An ordered unit moves after one tick at p99, and after 53 ticks at worst.

The limits of p95 25 ms and p99 40 ms are therefore missed on this machine. Vehicles on the ground (10.5 ms on average), sight (8.0 ms), loading (4.6 ms) and supply (4.4 ms) take the most time.

## Consequences

- `SimulationJobs.Run` spreads work over the workers inside a system. The work may only read the world and write its own results. The system enters them in a fixed order, so the state is the same with any number of workers.
- New systems should collect shared candidates once per step instead of scanning per unit.
- Whoever changes terrain heights in a running match must build a new terrain object, because the samples belong to that object.
- On an Intel Core Ultra 9 285K (commit `2c1023b5`, 500 units per side, 8,192 m, 36,000 ticks) the tick takes 28.5 ms at p50, 34.0 ms at p95 and 39.4 ms at p99. The longest one takes 203 ms, and three are above 100 ms. The limit of 40 ms at p99 is met, the limit of 25 ms at p95 is not. Movement on the ground (9.9 ms on average) and sight (6.1 ms) take the most time. The map has the seed 17, which the earlier runs did not record, so the two computers can only be compared roughly.
- The same battle on the same computer at commit `d33dd2ed` takes 12.2 ms at p50, 15.8 ms at p95 and 20.2 ms at p99 without extra threads, and 11.5, 16.3 and 20.9 ms with eight. Both limits are met. Two ticks are above 100 ms, both in the first five seconds, and the longest takes 179 and 188 ms. After the first ten seconds the longest tick takes 58 and 63 ms. The state after the battle is the same with and without the extra threads. Somebody used the computer during the last three minutes of the run with eight threads.
- A live battle on 8,192 m with 6,000 parts of industry on the same computer took 77.6 ms per tick at p99 while the conveyors built their network anew in every tick. Since they keep it (commit `5e57c547`), it takes 22.2 ms.
