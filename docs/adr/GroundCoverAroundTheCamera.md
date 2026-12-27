# Ground cover around the camera

Status: Accepted.

## Context

Open ground looked like a painted plane with a few tufts, and a field was a block model of 8 x 8 m. The scenery renderer holds at most 20,000 objects, one transform of 112 bytes each. Closed grass needs several hundred thousand blades in one picture.

## Decision

- Blades are not objects. One shared mesh holds the blades of a patch of 4 x 4 m, and the graphics card moves them to their places. The processor only handles patches, at most 28,000 in High.
- Each patch carries one bit per square of half a meter for "stands here" and one for "lies flat". This is enough for field borders, streets, tracks and craters, and changing it costs nothing on the graphics card.
- The places of the blades follow a sequence whose every beginning covers the patch evenly. Drawing only the first blades thins the cover out without holes or a visible change of the pattern.
- The number of blades falls with the distance and their width grows. The shader calculates this for every blade, so the picture changes evenly and has no visible steps.
- What grows depends only on the ground materials and the settlement plan of the map. Cells are built on a background thread and in any order.
- Traces are added and never removed during a match. Grass that stands up again while nobody is looking would be a change without a visible reason.
- Traces come from the published picture data only. An enemy vehicle that the player cannot see leaves no track.
- The cover is drawn after the units and buildings, because they hide many blades.

## Alternatives

- **Generating blades in a compute pass:** saves the transfer of the patches, about 1 MB in Medium when the camera moves. It would need indirect draws and a copy of map data on the graphics card. The transfer has not been a problem so far.
- **Grass textures on crossed planes:** need fewer triangles, but look flat from the high camera of the game and need sorting or hard edges.
- **More objects in the scenery renderer:** its limits, culling and memory are made for trees and houses.

## Consequences

- Soldiers and low objects are partly hidden by grass, up to half their height. The setting `Off` shows the bare ground.
- A cell needs a moment after a jump of the camera to a distant place. Until then the bare ground is visible.
- The cover beyond its range is missing, 220 m from the camera in Low, 320 m in Medium and 400 m in High. The ground color carries the picture there.
