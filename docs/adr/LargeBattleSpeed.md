# Speed of large battles

## Status

Accepted

## Context

A simulation step has 50 ms. With 500 units per side on an 8,192 m map a typical step in battle took 99 ms, and the worst one 190 ms. Orders and movement then lag behind the picture. The most expensive systems compared every unit with every other one, sorted what nobody read in order, or copied the whole world for each moving unit.

## Decision

Every change but one keeps the results bit for bit. The state after a battle was compared before and after each step.

- **Entity queries** in entity order walk a bit set instead of sorting.
- **Area queries** keep the entries themselves in the cells of the grid, and group 8 x 8 cells into blocks. Each entry belongs to the first cell of the query that it touches, so no set of seen entries is needed.
- **Automatic resupply, group targets and computer opponents** collect the possible depots, trucks and targets once per step. They try the cheap comparisons before the line of fire.
- **Sight** marks whole rows of a circle in tiles of 64 x 64 bits. Sensors that may trace every enemy in range no longer sort them.
- **Navigation** samples the terrain once per map and cell size. A new building only changes what is blocked. Before, every building sampled the whole map again.
- **Route search** compares a vehicle with all four sides of an obstacle at once.
- **Movement near trucks** builds the picture of the nearby trucks once per step and reuses its buffers.

One change affects results:

- **A group whose destination cannot be reached waits five seconds before it searches again**, or until the navigation changes. Before, it searched the whole map every second step for as long as the order stood. The selected units show that their route is blocked.

A match with such an order therefore runs differently than before. Saves replay their commands, so a save from an older version that contains such an order can end in a different state.

`ForgeLine.Simulation.Benchmarks --large-battle <map> <report.json> [units per side] [ticks] [workers]` measures a battle on any map package. It reports each system, the memory per step, the pauses of the garbage collector, and how many steps pass until an ordered unit moves.

## Measurements

@@MEASURE@@

## Consequences

- New systems should collect shared candidates once per step instead of scanning per unit.
- Whoever changes terrain heights in a running match must build a new terrain object, because the samples belong to that object.
- The limits of the issue are meant for the reference computer. Its measurement is still open.
