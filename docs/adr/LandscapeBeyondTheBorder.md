# Landscape beyond the border

Status: Accepted.

## Context

The ground ended at the border of the map, and the rest of the picture was nearly black. With the camera near the border, or zoomed out, this was a large part of the screen.

## Decision

- The surroundings belong to the picture only. They are part of the visual map profile (`TerrainPresentationProfile.Surroundings`), and the simulation does not know them.
- They are computed from the drawn ground of the map while the match loads. Nothing is stored with a map, so generated maps get them as well.
- At the border the heights are mirrored and turned upside down. This continues every slope without a bend. After 460 m only the general level of the border is left.
- The far end disappears in haze instead of an edge or a painted horizon. The background of the picture has the same color, so the end cannot be seen.
- The haze colors of overcast, dusk and night are darker than before. They were chosen for thin haze over the map, and as a full sky they were almost white.
- The border stays invisible until it matters. A line that is always there would divide a landscape that looks whole.

## Alternatives

- **Larger maps with a blocked rim:** would change navigation, saves and replays, and every map would have to be built again.
- **A curtain of fog right at the border:** cheap, but the map would look like an island.
- **A painted picture of the horizon:** the camera looks down, so it mostly sees ground and not the horizon.

## Consequences

- Preparing the belt and its materials adds work while loading a match. Its cost on the reference configuration has not been measured.
- No road reaches the border of an authored map today, so none continues outside.
- Units, buildings and orders end at the border, although the land looks passable. The line and the cursor show it.
