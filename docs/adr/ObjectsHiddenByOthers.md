# Objects hidden by others

## Status

Accepted. It extends [objects chosen by the graphics card](ObjectsChosenByTheGraphicsCard.md) and ends the deferral of occlusion in [scalable rendering](../ScalableRendering.md).

## Context

The graphics card drew every object inside the view, also behind walls. In towns with a low camera many objects are covered by others. The depth of the last picture alone cannot decide this, because a fast camera would leave holes.

## Decision

- The main view gets two lists. The first holds what the last picture has shown. After it is drawn, a depth pyramid is built from the unfinished picture, terrain included. Everything in the view is compared with it. What is not covered and has not been drawn follows in the second list.
- A picture therefore never depends on old depth. After a jump of the camera the first list is short and the second is long, but nothing is missing.
- An object is compared with the box around all vertices of all its parts, one pixel larger on every side. The boxes that decide about the edges of the view follow the game and can be smaller than the model.
- Silhouettes, outlines and shadows are not affected. Units that the player sees through walls stay visible.
- The comparison only runs if it pays off: with at least 1,000 parts in the view, up to a camera distance of 600 m, and while at least one part in ten is covered. After eight poor results it pauses for 120 pictures.
- `HiddenInstances` in the diagnostics counts the objects that were left out.
- There is no depth pass before the world. The first list does the same work without drawing anything twice.
- Captures and worlds in which the processor selects do not use the comparison.

## Measurements

Triangles that the graphics card draws in the reference battles, eight directions, two pictures each:

| Scene | Camera | Objects from the graphics card | Fewer triangles |
| --- | ---: | ---: | ---: |
| `BattleVillage` | 40 m, 120 m | 6 to 41 | 0 % |
| `BattleOpenField` | 40 m, 120 m | 0 to 19 | 0 % |
| `BattleStress` | 40 m, 120 m | 10 to 79 | less than 1 % |

The goal of 30 % fewer triangles in `BattleVillage` at 40 m is missed. The camera looks down from above, so houses cover hardly anything. Objects that close are also drawn by the processor, and houses and trees of the map have a renderer of their own. In these scenes the comparison stays off.

In a synthetic battle with 60 walls and a low camera, 5 to 8 % of the objects in the view are left out on average, and about a third in single pictures.

The time on a real graphics card has not been measured. The limits above are estimates until then.

## Consequences

- Pictures with and without the comparison are the same, bit by bit: 180 pictures with a jumping camera, walls and highlights, and 96 pictures of the reference battles with terrain. `HiddenObjectTests` repeats a part of them.
- Plants and buildings of the map profit only when they move to the lists of the graphics card.
- The pyramid needs about 1.3 times the memory of a picture with half the size and four bytes per pixel, 2.6 MB at 1920 x 1080.
