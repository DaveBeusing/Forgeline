# Scene depth runs backwards

Status: Accepted.

## Context

Floating-point depth is densest around zero. With zero at the near plane, nearly all of that precision lay in the first meters, and the overview of a large map had to share what was left. At 8,000 m the depth buffer could hardly separate surfaces that are meters apart. Roads, water edges and marks on the ground are centimeters apart. The far plane had to stay close for the same reason.

## Decision

- Scene depth is one at the near plane and zero at the far plane. It is cleared to zero, and the greater depth is visible.
- The far plane lies at 40,000 m. No part of an 8,192 m map with 1,500 m of surroundings reaches it.
- `GraphicsDepth` makes the projection and names the two ends. `Depth.hlsli` holds the only shader functions that turn depth into a distance or test for an empty pixel.
- Pipelines ask for visible or hidden surfaces, not for a comparison. The device chooses the comparison.
- Shadow maps keep the usual direction. Their projection is orthographic, so their precision is even over the whole range and turning them around gains nothing.
- The near plane still moves out with the camera. It costs nothing and keeps the reserve large.

## Consequences

- New code must not compare scene depth with zero or one itself, or build its own perspective projection.
- A depth pyramid of the scene keeps the smallest value, because the smallest is the farthest.
- Stored scene depths from before this change cannot be compared with new ones.
