# Forest kit and woods

Status: Accepted.

## Context

Trees were cones and closed lumps of 48 to 624 triangles. They stood evenly spread over the map, so there was no wood, no edge of a wood and no clearing. Up close the crowns looked like toys, from afar the land looked dotted.

## Decision

- Crowns are clusters of planes with a leaf picture. All plants share one picture for each season, so they still draw in few batches.
- The leaf edge uses the coverage of multisampling. It needs no sorting, unlike blending, and it does not flicker like a hard cut.
- Levels change by coverage too: both levels share the pixels of a tree while its size is near the threshold.
- The last level is a flat picture of the tree itself, drawn from the same leaf clusters. [View cards](SmoothDetailChanges.md) have replaced it. All levels have the same bounds, so nothing moves when they change.
- Scripts create the models and pictures from recipes with seeds. No foreign models or pictures are used.
- Woods come from a second version of the scatter profile. Version 1 stays, because its result is part of the identity of stored maps and saves.
- Older maps show the new plants at the old places. The replacement depends only on the asset name and the stable number of the plant.

## Alternatives

- **Blended leaves:** soft edges, but thousands of crowns would need sorting in every frame.
- **Pictures of trees that always face the camera:** cheap, but they turn when the high camera moves. View cards solve this with pictures from many directions.
- **New trees also placed on authored maps:** would change their stored identity and could cover places that were laid out by hand.
- **Trees as obstacles:** changes the balance and navigation. That is a separate decision.

## Consequences

- Leaves are drawn on both sides and overlap, so a wood costs more pixels than the old one. The measured cost is in [Visual budgets](../VisualBudgets.md).
- A generated map holds more plants. Creating it takes longer.
- The motion pass of temporal antialiasing does not cut out leaves. It treats the whole plane as moving.
