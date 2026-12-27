# Temporal antialiasing

Status: Accepted.

## Context

Fences, barrels and grass are thinner than a pixel at the usual camera distance. They flicker when the camera moves. The spatial filter only sees one picture and cannot know what was missed between its pixels. [Scalable rendering](../ScalableRendering.md) had deferred the temporal method because motion, disocclusion and reset rules were missing.

## Decision

- The antialiasing setting has a fourth value, `Temporal`. Low and High stay as they are, and every preset keeps its spatial value until pictures from the reference machine show that Temporal is better at every camera distance.
- The world is drawn with a viewport that is shifted by less than a pixel, in a cycle of eight positions. No renderer and no matrix has to know about it.
- The camera's own motion comes from the depth buffer and the two camera matrices, calculated with doubles because maps are several kilometers wide. Objects that move by themselves are drawn once more into a small motion target: units, effects, buildings with moving parts and plants in the wind.
- An older color is used only if the older picture shows something at the same distance. It is then limited to the colors around the pixel. Where nothing moves by itself, three quarters of a difference may stay, because thin wires are missing in most single pictures.
- While the camera moves, a new picture counts for a tenth. While it rests, up to 32 pictures are averaged, so a paused match becomes completely still.
- Particles are drawn after the blend. Smoke, tracers and sparks therefore leave no trail. The interface is not part of the blend either.
- The history starts over when the match changes, the camera jumps or turns quickly, the size or a graphics setting changes, or measurements are reset.
- Averaging makes the picture softer, so the composition sharpens it a little afterwards.
- Some graphics cards leave the outermost pixels empty while the viewport is shifted. They keep their earlier color, and haze and particles take the depth of the inner neighbor.
- A captured picture does not change the history, so repeated captures of one moment are equal.

## Alternatives

- **Shifting the projection matrix:** every pass that uses the matrix would have to remove the shift again, for example selection, shadows and particles.
- **Drawing motion together with the world:** saves the second draw of moving objects, but needs a second target in every world pipeline.
- **Particles in the blend with a mask:** smooths them as well, but fast ones leave trails.
- **A finished library for upscaling:** needs the same motion data and brings a dependency for a gain that is not needed at 1080p.

## Consequences

- Temporal needs linear scene composition. Software rendering and profiles that were reduced to fit the memory use a spatial mode.
- A renderer with new moving objects has to draw them in the motion pass. Otherwise they are treated like ground, and only the color limit keeps them from leaving trails.
- Legs of soldiers move only with their body in the motion target. Their swing is covered by the color limit.
- At 1920 × 1080 the targets take 40 MiB: 8 for motion and 32 for two pictures.
- The cost is in [Visual budgets](../VisualBudgets.md).
