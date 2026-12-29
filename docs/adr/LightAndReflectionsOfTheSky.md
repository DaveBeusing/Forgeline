# Light and reflections of the sky

## Status

Accepted. It replaces the ambient term of [the metallic-roughness lighting foundation](MetallicRoughnessLightingFoundation.md). Its direct lighting stays in force.

## Context

The light of the sky was one color from above and a darker one from below. Every material got the same light from every side, so metal and glass had nothing to mirror. The water had a sky of its own that did not match the haze. Neither water nor puddles showed what stands beside them.

## Decision

- **One sky for each time of day.** The haze gives the color of the horizon, and a soft glow lies around the sun. The color above follows from the light that level ground received before. The brightness of the pictures therefore stays, and the presets need no new colors except the horizon.
- **Computed in the shader.** The sky is a short formula. Materials, ground, water, plants and view cards all use it. It needs no texture and no pass, and rough surfaces see a blurred version of it.
- **Materials keep all light.** Rough metal mirrors light more than once, and the usual formula loses that part. It is added back. In completely white surroundings a white surface is at most 2 % off at every roughness.
- **Occlusion covers reflections.** The occlusion of the material also darkens what it mirrors, and [ambient occlusion](AmbientOcclusionOfTheSkyLight.md) counts reflections as light of the sky.
- **Water and puddles mirror the picture from High on.** Before the particles, the scene is copied at half its size. Water follows the mirrored direction through the scene depth in 24 steps and takes the color it finds. Where it finds nothing, the sky stays. Near ground with puddles is drawn a second time for the same purpose.
- **Reflections of things are stronger than in reality.** Water mirrors only about 2 % of what lies straight above it. The camera looks down steeply, so an exact reflection of a wall changed the picture by at most 10 of 255 steps. What the picture shows is therefore mirrored by at least 30 %. The sky keeps its real strength.

## Alternatives

- **A prepared sky picture with blurred levels:** needs a texture, a pass and new constants in every pipeline. The sky is smooth and has no clouds, so the formula shows the same.
- **Reflections in all wet materials:** armor in the rain is too rough for a clear reflection, and every such surface would have to be drawn twice.
- **The picture of the frame before as the source:** saves the second draw of the ground. It lags behind the camera and exists only with temporal antialiasing.
- **Reflected objects drawn again upside down:** exact, but doubles the work of the scene.

## Consequences

- Something that is outside the picture or hidden in it cannot be mirrored. Reflections fade towards the border of the picture and after 60 m.
- The copy needs 4 MB at 1920 x 1080 and exists only in High and Ultra.
- Everything that mirrors the scene belongs to the submission of the particles and needs `SceneColorReceiver` in its pipeline.
- Particles are not mirrored, because they are drawn later.
- A scene without a horizon color has the same light from everywhere above.
- The time on a graphics card is an open measurement.

Pictures from the software adapter: [a tank on a clear day, under clouds, at dusk and at night](../evidence/sky-light/tank-before-after.jpg), before at the top and after at the bottom, and [a wall in the river](../evidence/sky-light/river-reflection.jpg) of a test, without reflections on the left and with them on the right.
