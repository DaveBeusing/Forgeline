# Kept shadows

## Status

Accepted. It extends [shadow views along the visible ground](ShadowViewsAlongTheVisibleGround.md) and uses the lists of [objects chosen by the graphics card](ObjectsChosenByTheGraphicsCard.md).

## Context

Every shadow caster was drawn into every view in every picture. With a landscape full of trees and buildings that becomes the most expensive part of the picture, although the sun stands still and most casters never move.

## Decision

- Terrain, trees and houses of the map and all objects that keep their place go into a second shadow map. A picture starts with a copy of it and adds what moves. The parts can be drawn in any order, because the nearest depth wins.
- The first view is always drawn in full. It follows every step of the camera, and the wind is visible there. In the kept views treetops stand still.
- The graphics card remembers for every object which kept views show it. An object that is missing there, such as a new building, is drawn with the moving ones until the view is renewed. So nothing has to be renewed when something is built.
- A kept view is renewed at once when a kept object in it has changed, moved or gone, when the view has moved, when the ground needs a part that is missing, or when the loaded scenery is another one.
- Detail levels depend on the distance of the camera. A view is also renewed when the camera has moved by a quarter of the view or zoomed by a tenth, but only one view per picture for this reason alone.
- An object that has moved once counts as moving from then on. Construction sites and units, wrecks included, never go into the kept part.
- The kept views move in eighths of their size instead of single texels and are 7 % larger, so that they always cover the same ground as before. The first view does not change.
- With kept shadows a view may show four times as many casters. The limits stay as a protection against a broken selection.
- Captures and quality levels with a single view draw all shadows in every picture. Evidence therefore does not depend on earlier pictures.

## Alternatives

- **Moving the kept map with the camera and only drawing its new border:** saves more while the camera moves, but needs a map that wraps around and a selection for every border.
- **Copying single views:** Direct3D 12 can only copy a depth map as a whole.
- **Renewing all views in turn:** the shadow of a destroyed building would stay for some pictures.

## Consequences

- The second map needs as much memory as the first: 48 MiB in Medium, 64 MiB in High. It is created with the first kept view.
- Shadows of distant views are up to 7 % coarser.
- When the camera moves fast, views are renewed often, and those pictures cost a little more than before.
- `BattleTheatreLiveRun` reports how often a view was renewed or used again and how long the shadow pass took. `keepsShadows` in its request switches the kept shadows off, `shadows` chooses their quality.

## Measurements

One second of the large battle with 1,000 units on a software adapter, 320 x 240, shadows in Medium, camera on its tour, one run each:

| | Kept shadows | All drawn anew |
| --- | ---: | ---: |
| Shadow pass, mean | 183 ms | 257 ms |
| Shadow pass, 95th percentile | 212 ms | 285 ms |
| Views renewed / used again | 15 / 169 | - |

A software adapter spends its time differently than a graphics card, so only the direction counts. The goal of 2.0 ms in Medium still has to be measured on a real graphics card.
