# Clouds and wind

## Status

Accepted. It builds on [Light in the air](LightInTheAir.md) and on the vegetation that the graphics card places.

## Context

Shadows of clouds were a fixed pattern that only maps with an authored cloud cover had. Trees and grass swayed on the spot, each after a wave of its own, and almost across the direction in which smoke drifted. A large landscape looked frozen.

## Decision

- **One cloud map for everything.** It has 32 × 32 values and repeats every 3,200 m. It is part of the shaders, so there is no texture to load, bind or stream. The same function shades the ground, darkens the haze and draws the clouds.
- **Two sizes of the same map.** The finer one moves a third faster, so clouds change their shape while they pass.
- **One wind,** `WindField`: 14 m/s towards east-north-east. Clouds, gusts, smoke, dust and fog follow it.
- **A gust is a wave that travels.** Every plant knows how late the gust arrives, so waves run over meadows and forests. Plants now bend along the wind. It costs no extra work.
- **Shadows take at most 40 % of the sun.** Clear day takes 30 %, dusk 30 %, night 20 % and overcast 16 %. Their edges are more than 30 m wide, so nobody takes them for a part of the ground. An authored cloud cover adds up to 15 %.
- **Clouds lie at 600 m,** exactly between the sun and their shadows. They show from 1,100 m of camera distance on and hide at most 11 % of the ground. Closer up only their shadows remain.
- **Everything follows the time of the match.** Clouds, wind and water stop when the match is paused and run faster with it.
- **One setting,** Moving clouds. Low has them off. Without shadows there are only the clouds from high above.
- **Markers are drawn after the clouds,** so they keep their exact color.
- **Frames that record evidence** have an open sky, because their record describes only the shadow views.

## Alternatives

- **A cloud texture:** more detail, but every material would need one more binding.
- **Clouds as particles:** they would need sorting and overdraw, and their shadows would need a second system.
- **A shadow view for clouds:** exact, but it would double the cost of the farthest view.

## Consequences

- Every lit pixel reads eight values from the map. The time on the reference machine is not measured yet and is listed with the other hardware checks of the engine work.
- There are no biomes to choose from yet. When they come, each can set its own cloud cover.
- Pictures with vegetation differ from earlier ones, because plants bend in another direction.
