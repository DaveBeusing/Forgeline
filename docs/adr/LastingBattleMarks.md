# Lasting battle marks

## Context

A crater, a burnt place or a track should stay until the end of the match, on maps where a battle leaves thousands of them. The marks were quads in the particle draw. Each one read the depth below it and blended over the lit ground. Many of them in one place cost as much as a cloud of smoke, the fill limit dropped the rest, and lamps and shadows did not fall on them correctly. The tracks of vehicles disappeared after ten seconds.

## Decision

- **Part of the surface:** terrain, roads, buildings and light clusters read the marks in their own pixel shader and change color, relief, roughness and shading before the light is calculated. There is no extra pass and no blending over the lit picture.
- **One texture for each chunk:** all marks and tracks of 256 m are painted into 512 by 512 points with two channels: how much soil shows, and its brightness with the light of the sun. The brightness is stored multiplied with the first channel, so smaller versions of the texture stay right. The processor paints them beside the frame and packs them as BC5.
- **Sharp marks near the camera:** at most 1,024 marks stand in the clusters of the local lights and are drawn on top with their full shape. They fade into the texture at the distance where its points become smaller than about two pixels.
- **Fixed limits:** 256 marks and 512 pieces of track for each chunk. Marks merge, tracks wear down, and the weakest or oldest ones fade before they are removed.
- **Part of the match:** the simulation remembers marks and tracks for every side, so they are the same after loading and in a replay.

## Alternatives

- **Projected boxes with a stencil** need a draw for each mark and cost most where many lie on top of each other.
- **Only clusters** would need thousands of marks in the lists for a far view, where each one covers a few pixels.
- **A virtual texture for the whole ground** solves the same problem for all layers of the terrain. It needs feedback from the graphics card and a cache of pages, which is too much for marks alone.
- **Changing the terrain height** would change movement and cover, and was ruled out for this step.

## Consequences

- The time for a picture depends on the number of pixels and on the marks that lie on top of each other near the camera, not on the number of marks on the map.
- The textures take up to 8 MB at Low, 22 MB at Medium and 45 MB at High and Ultra. This is part of the memory of the quality level.
- The buffer of the local lights grows by the lists of the marks and exists by day too.
- A mark that has just appeared far away can take up to half a second until it is in the texture.
- The marks need directional shadows, as the local lights do. Without them the earlier particle draw stays in use.
- The time on a graphics card is an open measurement.
