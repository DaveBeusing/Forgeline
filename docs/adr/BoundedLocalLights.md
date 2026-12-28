# Bounded local lights

The grid and its limits are replaced by [Clustered local lights](ClusteredLocalLights.md). The rules for the sources of light still apply.

## Context

Flashes and fires glowed but did not light the ground or the units around them. The renderer is a forward renderer with one directional light. It has no depth prepass and no compute pipeline.

## Decision

Up to 128 point lights are assigned to a grid on the ground plane. The grid has 32 x 32 cells and covers the lights of the current frame. Each cell names at most eight lights. The CPU fills the grid once per frame, and the terrain and object pixel shaders read one cell and loop over its lights.

The lights and the grid follow the shadow frame constants in the same constant buffer view, about 12 KB per frame. Receivers therefore need no new root parameter, descriptor or resource, and local lights need directional shadows to be enabled.

## Alternatives

- Screen tiles or view clusters need a compute pass or a depth prepass to be tight. The camera looks down on almost flat ground, so a ground grid separates lights about as well and does not depend on the resolution.
- Additive light volumes over the depth buffer do not know albedo, normals or roughness of the surface.
- Deferred shading would replace the material pipelines.

## Rules

- Lights come only from effects and buildings in the copied, viewer-authorized snapshot. Nothing is kept between frames, so a light cannot outlive its visible source.
- Importance is the root of the brightness times the size on screen. When the profile limit or a cell is full, lights within 15% of the first rejected one fade as a whole. No cell edge becomes visible.
- With the feature off, the shaders and images are the same as before.

## Consequences

- Local lights cast no shadows, so light also reaches the ground behind a wall.
- Craters and particles do not receive local light.
- More than eight strong lights at one place are not all shown.
