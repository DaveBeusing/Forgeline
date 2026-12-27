# Objects chosen by the graphics card

## Status

Accepted. It replaces the decision in [scalable rendering](../ScalableRendering.md) to defer indirect draws.

## Context

The processor tested every visible object against every view, chose its detail level and grouped its parts into draw calls. This cost grew with the number of objects: 6 ms for 10,000 and 15 ms for 50,000. Dense landscapes and large armies need more objects than that.

The objects already stay in graphics memory, see [the world stays in graphics memory](WorldInGraphicsMemory.md).

## Decision

- When the current main view has at least 1,024 conservative visibility candidates, compute passes choose the visible objects of the main view and of all shadow views. They choose the detail level by the size on the screen, with the same thresholds and the same 12 % hysteresis as before. After updating the existing spatial index, automatic selection probes only the main view and stops when the threshold is reached, including after camera cuts and session changes. Forced GPU selection skips this probe. Every CPU fallback still performs the complete multi-view query.
- Every object has a record with its bounds and a look. A look names the parts and the draw calls of each detail level. Objects that look the same share it.
- The draw calls are indirect. The processor records one for each mesh and kind of material that is in use, and the graphics card fills in the number of instances.
- The processor still draws what changes with every picture: effects, marks on the ground, and objects that are so close that their parts move, such as turrets, wheels and soldiers. It hands their last detail level to the graphics card, so that nothing jumps when the object changes sides.
- All lists have a limit. If the main view needs more than 65,536 parts, the smallest objects get a lower detail level first. If even the lowest detail does not fit, the list grows. No object is ever left out of the main view.
- Silhouettes and outlines of one color follow each other in the list. Where two colors meet, the same one is always on top, whichever object was written first.
- Shadow views keep the limit of the quality profile. The smallest objects lose their shadow first.
- The counts of a picture come back a few frames later and go into the same diagnostics as before. `DetailReduced` tells whether detail was reduced.
- `DrawCalls`, `HighlightDrawCalls` and `LateDrawCalls` count disjoint current API submissions, including empty indirect calls. `CompletedGraphicsCardDrawCalls`, `CompletedGraphicsCardHighlightDrawCalls`, `CompletedGraphicsCardLateDrawCalls` and `CompletedGraphicsCardEmptyDrawCalls` describe one earlier completed picture; its submission totals travel with the same readback slot. These delayed fields do not reduce current draw budgets.
- Smaller visible workloads, captured frames, frames recorded as evidence and devices without compute shaders use the selection of the processor. It also is the reference of the tests. A small main view uses processor batching for all views even when a shadow view has many candidates: otherwise globally used meshes would produce empty indirect submissions in the main view.

## Measurements

These historical measurements predate the current-view eligibility probe. They do not measure its extra spatial-query cost. A full multi-view eligibility query caused a separately reproduced CPU regression and was replaced by the early-exit main-view probe. Automatic dense-view and sparse-view timing still need separate qualification; a restored forced-GPU path does not establish their performance or GPU execution time.

Time of the render thread for all objects of a frame with four shadow views, on a virtual machine with four processors. The graphics card is replaced by an empty one, so waiting for it is not included. The camera always sees the same battle, 1,000 of the objects are units, and a new tick begins with every third frame.

| Objects | Processor, p50 / p95 | Graphics card, p50 / p95 |
| ---: | ---: | ---: |
| 1,000 | 1.26 / 1.69 ms | 0.10 / 0.19 ms |
| 5,000 | 3.51 / 4.22 ms | 0.17 / 0.36 ms |
| 10,000 | 6.20 / 7.00 ms | 0.18 / 0.39 ms |
| 50,000 | 15.43 / 17.22 ms | 0.20 / 0.50 ms |
| 100,000 | 22.66 / 27.96 ms | 0.22 / 0.58 ms |

From 10,000 to 50,000 objects the median grows by about 10 % and p95 by about 15 % (median of three to four runs, 0.36 and 0.41 ms). The rest of the growth is spread over all steps that follow a new tick. The goal of less than 10 % is missed at p95.

How long the compute passes take on a real graphics card has not been measured. `CardSelectionMeasurementTests` does it if `FORGELINE_SELECTION_BENCHMARK_OUTPUT` names a file.

```powershell
dotnet run --project benchmarks/ForgeLine.Rendering.Benchmarks -c Release --no-build -- --card-selection artifacts/card-selection.json
```

## Consequences

- 1,000 random views show the same objects, detail levels and colors as the reference.
- Captured reference pictures do not cover this path. `CardSelectionTests` compares it with the reference instead.
- The motion of an object can be missing for one picture when it changes between processor and graphics card.
- The number of shadow casters in the graphics diagnostics only counts those that the processor submits.
- The selection needs about 1.3 KB of graphics memory for each object, together with the tables of the world.
- [Hiding objects behind others](ObjectsHiddenByOthers.md) uses the same lists.
