# Spatial index that follows changes

## Status

Accepted

## Context

With every snapshot the renderer sorted all instances into cells again and computed every box, twice: once in `RenderWorld` and once for submission. With 20,000 objects this took about 20 ms on the measuring machine, although most of them stand still. Snapshots now list what changed.

## Decision

- The index is one flat list of boxes in snapshot order. Nothing has to be sorted, and the result of a query is already in the order that batching needs.
- Snapshots list new, changed and removed instances and the runs that moved to another position. The index computes only the boxes of changed instances and moves runs as blocks.
- The box of a moving instance spans its previous and current position. When it stops, the box shrinks with the next snapshot.
- A query tests eight boxes with one vector instruction against the camera and all shadow views together. It rejects single instances instead of groups, so widely scattered identities no longer hurt.
- The boxes are slightly larger than the exact ones. The exact test of the renderer still decides.
- Everything is computed again only after a missed snapshot or for another match.
- `RenderWorld` no longer keeps a second index. The match to the previous snapshot also follows the runs.
- The index and the frame cache have no fixed limit. Both stopped at 65,536 instances before.

A grid with loose cells was the alternative. It would reject more with one test, but every moving instance could change its cell, results would have to be sorted, and cells would need limits for unusual sizes.

## Measurements

On a virtual machine that is much slower than the reference computer. "Update" is everything that a new snapshot costs the renderer before the first query.

| Update, median / p95 | Before | Now |
| --- | ---: | ---: |
| 20,000 objects, none moves | 12.4 ms / – | 0.007 ms / – |
| 20,000 objects, 1,000 move | 20 / 22 ms | 0.14 / 0.28 ms |
| 20,000 objects, all move | 14 / 23 ms | 1.2 / 2.2 ms |
| Live `BattleTheatre` at rest | 5.1 ms / – | 0.11 / 0.19 ms |
| Live `BattleTheatre` in battle | 7.8 ms / – | 0.31 / 0.46 ms |

| Query of five views | Before | Now |
| --- | ---: | ---: |
| 20,000 objects | 0.07 to 0.12 ms | 0.26 to 0.32 ms |
| `BattleTheatre` at rest, candidates | 0.03 ms, 3,003 | 0.05 ms, 2,495 |
| `BattleTheatre` in battle, candidates | 0.06 ms, 4,620 | 0.10 ms, 3,624 |

## Consequences

- A query visits every box, so its cost grows with the number of objects. At 20,000 objects it costs about 0.2 ms more than before, and every candidate it saves costs less later.
- A snapshot source that lists changes wrongly would leave wrong boxes behind. A test compares the index with a complete rebuild after each of 1,200 random steps.
