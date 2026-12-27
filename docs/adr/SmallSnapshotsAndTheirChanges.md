# Small snapshots and their changes

Status: Accepted. Supersedes the snapshot part of [Render frame scratch and snapshot ownership](RenderFrameScratchAndSnapshotOwnership.md).

## Context

The simulation thread copied the whole visible world twenty times a second. Every instance took 400 bytes, because the data of every feature was stored in every instance, and most of the copied buildings had not changed since the tick before. In a large battle this produced about 11 MB of garbage per tick. The belts of the player were captured twice per tick, and matched with each other again each time.

## Decision

- A snapshot stays complete and immutable. A reader sees one tick or the next one, never a mixture, and may keep a snapshot as long as it likes.
- An instance is stored as a core of 64 bytes: identity, transform and references to its look and its motion. Features that few instances have sit in a third object. `RenderInstance` stays the flat value that readers and tests use. It is put together when someone asks for it.
- Cores are stored in pages of 256. A page, a look or a motion that did not change is the same object as in the snapshot before, so a building at rest costs a comparison and no memory.
- Units and buildings, fixed scenery, effects, marks and collapses are separate sections. A moving unit never touches the pages of the scenery.
- Every snapshot carries its changes to the one before: new, changed and removed instances and a generation number. A reader that missed a snapshot, or that meets another match, reads the snapshot in full. `InstanceChanges.Follows` decides that.
- A pose that only follows the clock is not a change.
- Read models follow the same rule. Belts, ports, visibility cells, groups and causes are worked out again only when their source changed, and are shared otherwise.
- The filter for what the player may know stays in the extractor. An enemy that is lost from sight is a removal, and nothing about its new place is handed over.

## Sizes

| | Bytes |
| --- | ---: |
| Flat instance, stored for every instance before | 400 |
| Core, stored for every instance now | 64 |
| Look, shared until it changes | 96 |
| Details of effects, belts, decoration and fields | 200 |
| Aim and pose | 128 |
| One entry in the list of changes | 8 |

## Measurements

Live `BattleTheatre`, 6,500 instances at rest and 7,900 in battle, 200 ticks each, on a virtual machine that is much slower than the reference computer:

| | Before | Now |
| --- | ---: | ---: |
| Extraction at rest, median / p95 | 14.3 / 21.0 ms | 3.0 / 4.5 ms |
| Extraction in battle, median / p95 | 17.4 / 28.5 ms | 4.7 / 8.2 ms |
| Memory allocated per tick, simulation included, at rest | 11.5 MB | 3.9 MB |

The limit of 1.5 ms at p95 has to be confirmed on the reference computer.

## Consequences

- Whoever reads every instance in a hot path uses the stored cores. Asking for `RenderInstance` builds 400 bytes each time.
- The cost of a tick follows the number of changes and a comparison per instance. The simulation still visits every visible entity once per tick.
- The renderer still reads complete snapshots. The spatial index and the scene on the graphics card are the first users of the change lists.
- A retained snapshot keeps the shared pages alive, but only its own changes in addition.
