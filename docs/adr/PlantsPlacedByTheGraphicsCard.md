# Plants placed by the graphics card

## Status

Accepted. It extends [objects chosen by the graphics card](ObjectsChosenByTheGraphicsCard.md) to the scenery of a map.

## Context

The processor expanded the chunks around the camera into a list of at most 65,536 trees, bushes, crops and rocks. A camera that saw another chunk rebuilt the list. In the overview most plants had to go, and from 3,000 m on all of them, so that the list stayed within its limit. A large map with real forests needs far more than that.

## Decision

- **Compact places:** every item of a map takes 24 bytes in graphics memory: position, direction, size, look, rank and tint. A cluster of 64 neighbors has one box. The data comes from the same scatter snapshot, asset names and seeds as before, once per map. The camera never changes it.
- **Five compute steps:** choose the items for the main view and the shadow views, find out how much has to go if a list is full, count the instances of each mesh, give each mesh its range, and write the instances. Clusters outside of all views are skipped.
- **Few calls:** all scenery meshes share one vertex buffer and one index buffer. Meshes with the same pipeline are drawn by one indirect call.
- **Thinning by size:** a plant is complete while its radius covers four pixels of the reference picture. Below that, plants leave in the order of their rank. Their share falls with the square of the distance and ends at one pixel. The others grow by up to half their size, so that a wood covers the same part of the picture. Landmarks never leave. The rule depends on each item, not on the zoom, so near plants stay when far ones go.
- **Removed plants:** buildings, roads, conveyors and deposits take the wild plants, trees and rocks under them away. Craters take grass, shrubs and crops, but trees stay. What has gone stays away until the next match. `SceneryRemovals` holds one bit for each item. Trees that units knock over can use the same bits later.
- **Unchanged look:** detail levels, the soft change between them, wind, tint, crops near the ground cover and the smallest shadow follow the same rules as on the processor.
- **Limits:** the main view holds 196,608 parts. If more are visible, all plants thin out evenly. Shadow views keep the budget of the quality profile, and the smallest items lose their shadow first.
- **The processor stays:** maps with fewer than 1,024 items, captured pictures, frames recorded as evidence and devices without compute shaders use the old path. It is the reference of the tests and knows the removed plants too.

## Alternatives

- **Placing plants from the seed in the shader** would save the 24 bytes. The scatter rules read biomes, slopes, streets and settlements, and a second version of them would have to give the same result as the simulation-side generator forever.
- **Entering scenery into the tables of the world** needs about 1.3 KB per object. Half a million plants would take 650 MB, and every one would be compared at each tick although it never moves.
- **Streaming chunks around the camera** saves memory but brings back work when the camera moves. One million items take 24 MB, which is less than one large texture.

## Measurements

Render thread on a virtual machine with four processors, camera moving in every frame, 699,693 plants on the map and 630,071 of them in the view:

| Work of the processor per frame | Time |
| --- | ---: |
| Preparing the scenery | 0.05 ms, longest of four frames 0.10 ms |
| Recording the main view | 0.01 ms |

The upload per frame stays below 4 KB, and the scenery takes 44 MB of graphics memory including the lists. `SceneryOnCardTests` repeats the measurement.

The time on a graphics card is an open measurement. The software renderer of the test environment says nothing about it.

## Pictures

Processor on the left, graphics card on the right, software renderer at 640x360: [forest at 1,000 m](../evidence/card-vegetation/forest-1000m.jpg), [fields at 1,000 m](../evidence/card-vegetation/fields-1000m.jpg) and [the whole map](../evidence/card-vegetation/whole-map.jpg). At the normal distance fewer than 50 of 230,400 pixels differ visibly.

## Consequences

- Forests stay visible in the whole-map overview. Before, they were gone there.
- Captured reference pictures do not cover this path. `SceneryOnCardTests` compares every instance with the processor instead, in the main view, the shadow views and the motion pass.
- The counts of a picture come back a few frames later. The diagnostics of the shadows only count what the processor submits.
- One indirect call counts as one draw of the shadow budget, however many meshes it goes through.
- The simulation never reads visible or removed plants. Sight, cover and movement are the same with and without this path.
