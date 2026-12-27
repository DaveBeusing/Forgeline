# Ambient occlusion of the sky light

Status: Accepted.

## Context

The sky lit every surface equally. A vehicle seemed to float above the ground, and trenches and gaps between houses looked flat. The shadow map only adds a contact term of at most 15 % within 1.5 metres of an object that casts a shadow.

## Decision

- Two passes run between the world and the composition. The first searches the horizon around each pixel in the depth buffer at half resolution (ground-truth ambient occlusion). The second brings the result to full world resolution and averages one block of 4 × 4 pixels, comparing distances so nothing bleeds over an edge.
- Occlusion only darkens sky light. The alpha channel of the scene target holds the share of sky light in the color of a pixel, so the composition can darken this share and leave sunlight, lamps, fire and glow alone. Particles in front of a surface reduce its share.
- The noise pattern does not change from frame to frame. The picture stands still when the camera does and needs no history.
- The radius follows the camera distance: 2.5 % of it, between 2 and 8 meters. Close up it shows wheels and sandbags, from high up trenches and houses.
- Low searches 2 planes with 3 steps to each side, and High 3 planes with 5. The Low preset and software rendering leave the effect out.
- The contact term of the shadow map is switched off while occlusion is on. In the village at 40 m it changed no pixel by more than 7 of 255 steps. It stays for profiles without occlusion.

## Alternatives

- **Darkening the whole color:** needs no alpha channel, but puts dirt on sunlit walls.
- **A separate target for the sky light:** costs 8 more bytes per pixel and a second target in every world pipeline.
- **Averaging over several frames:** gives a finer picture for the same cost. It needs motion vectors, which come with temporal antialiasing.

## Consequences

- Every opaque world shader has to write its share of sky light into alpha. A shader that writes 1 gets darkened completely, one that writes 0 not at all.
- The occlusion needs linear scene composition and a readable depth buffer.
- Objects outside the picture do not darken anything, so darkening may appear at the border while the camera moves.
- At 1920 × 1080 the targets take 4 MiB. The measured cost is in [Visual budgets](../VisualBudgets.md).
