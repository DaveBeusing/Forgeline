# Complete terrain at every distance

## Status

Accepted. It replaces the parts about terrain in [Bounded world environment and terrain residency](BoundedWorldEnvironmentAndTerrainResidency.md) and the design in [Bounded terrain preparation](../rendering/terrain-residency/BoundedTerrainPreparation.md). The parts of the first about vegetation, haze and daylight stay in force.

## Context

The ground was a mesh of its own for every chunk, with a draw call of its own. A chunk that was not in graphics memory could not be drawn at all, and loading all chunks in sight held the picture up. A map of 8,192 m has 1,024 chunks, and in the overview all of them are in sight. Detail changed per chunk and at once.

## Decision

- **Squares of 64 x 64 cells in levels.** The finest squares are the chunks. Each further level joins 2 x 2 squares and keeps every second point, until one square holds the map. A square is a small texture with height and slope. The coarse levels are always loaded, so there is ground everywhere with the first picture.
- **Fine chunks follow the camera.** A map of up to 256 chunks keeps all of them. A larger one keeps 96 and exchanges at most two per frame. The data is ready in main memory. A chunk that is not there yet shows the next level and blends into the fine ground within 0.35 s.
- **One patch for all ground.** A patch of 16 x 16 cells is drawn many times in one draw call. The size of its cells depends on the distance to the camera, so the work depends on the picture and not on the map. The vertex shader reads the heights.
- **Levels blend into each other.** Before a level ends, every second point moves onto its neighbor. Both levels then have the same points, so there is no gap and no jump. Each shadow view draws the same patches as the picture.
- **Materials become one color far away.** They cost up to twelve texture reads per pixel. From the distance at which a chunk is replaced by a coarser square, the ground shows a prepared color, which is the average of what the materials show. Materials with almost no share in a pixel are skipped.
- **Coarse ground does not hide roads.** Large cells cut off hollows, and the real ground with its roads lies below them. Every patch knows by how many meters this happens at most, and moves its depth back by as much. The picture of the ground does not move.

## Alternatives

- **Choosing the patches on the graphics card:** the choice takes less than 0.1 ms on the processor for a few hundred patches, and evidence captures cannot use indirect draws. It can move later without a change to the data.
- **One mesh for each square and level:** needs several times the memory and still jumps between levels.
- **Rings of cells around the camera:** needs heights that move with the camera, and wastes cells behind it.
- **Lowering coarse ground instead of its depth:** hills in the distance would sink while zooming.
- **Loading fine chunks from the disk:** the heights of a map of 8,192 m take about 40 MB in main memory. That is not worth a second path.

## Consequences

- A map of 8,192 m needs 17.4 MB of graphics memory for the ground, 1.49 times that of a map of 4,096 m with 11.7 MB.
- The whole map is one draw call, the land around it another one, and each shadow view one more.
- Preparing the squares takes about a second with four processor cores for a map of 8,192 m, while a match loads.
- Ground close to the camera is drawn with cells of half the size of the heightfield, rounded like the heights that the rules use. In a test it stays within 5 cm of them.
- Things that lie a little below distant ground can show through it, by about as much as the size of one or two pixels.
- A map needs a chunk everywhere between its borders. All maps have that.
- The ground can not change during a match, as before. A single square could be replaced without touching the rest.
- The time on a graphics card is an open measurement.

Pictures from the software adapter, before on the left and after on the right: [the whole map](../evidence/complete-terrain/whole-map-before-after.jpg) and [fields](../evidence/complete-terrain/fields-before-after.jpg).
