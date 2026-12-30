# Light in the air

## Status

Accepted. It adds to [Atmospheric Scene Depth Composition](AtmosphericSceneDepthComposition.md), whose plain haze stays and is all that Low shows.

## Context

Haze followed from distance and height alone. It was the same in the sun and in the shadow of a house, fires and explosions did not light the smoke around them, and valleys looked like hilltops.

## Decision

- **A coarse volume in front of the camera.** Medium has 160 × 90 × 64 cells, High and Ultra 192 × 108 × 96. The slices follow the camera distance and get thicker far away. They lie next to each other in one ordinary texture.
- **Two compute steps, after shadows and local lights and before the world is drawn.** The first one gives every cell its density and its light: sun with the shadow views, sky, and the small lights of the frame. The second one adds the cells up along the view. The finish of the picture reads one place per pixel.
- **The plain haze stays as it is.** It already contains sunlight. The volume only takes light away where houses and hills keep the sun off, so beams of light show between the shadows and no veil lies over the picture.
- **Shadowed air dims everything behind it by the same share,** at most 30 %. Taking away a fixed amount would turn dark units black.
- **Fog, dust and smoke add light and cover what is behind them,** at most 30 % of it. The added light has a limit too, which follows the exposure, so it looks equally strong at any time of day.
- **Fog on low ground** belongs to overcast, dusk and night. It lies below the height that an eighth of the map does not reach, and drifts slowly. Flat maps have none.
- **Up to 32 clouds** around smoke screens, fires, wrecks and explosions. They come from the same visible snapshot as the effects, so they give nothing away. The particles stay what the player sees as the cloud itself.
- **One sample per cell and frame.** Its place in the cell changes, and 92 % of the light comes from the frame before, taken from where the cell was then. After a jump of the camera the first frame uses four samples.
- **The effect fades out** between 700 m and 1,800 m of camera distance. Above that the steps are left out.
- **One setting,** Light in the air: off, normal or high. It needs haze and shadows.
- **Frames that record evidence** have plain haze only. Ordinary captures use four samples and no earlier frame, so repeated captures are equal.

## Measured in tests

| Check | Result |
| --- | ---: |
| Flicker with a resting camera, share of a middle gray | below 3 % |
| Flicker with a moving camera, back and forth | below 6 % |
| Contrast between dark and bright ground in the densest possible air | at least 45 % |
| Change of the picture from 1,800 m on | none |

## Alternatives

- **Rays per pixel through the shadow views:** sharper beams, but the cost grows with the resolution and with every light.
- **Real light added to all haze:** it is what happens in nature. From above, 100 m of lit air lie over every unit, and the picture turns milky.
- **A three-dimensional texture:** simpler reading, but the graphics layer only has flat writable textures. Two reads per pixel do the same.

## Consequences

- Medium needs 22 MB more memory, High and Ultra 48 MB. The budget check knows it.
- The time on the reference machine is not measured yet. It is listed with the other hardware checks of the engine work.
