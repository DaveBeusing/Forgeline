# Ground materials with height

Status: Accepted.

## Context

The ground textures were almost even noise. Borders between two materials were soft fades, and a field was a flat area with a tint. The ground fills most of the screen, so it looked empty at close range.

## Decision

- A script creates all ground textures from height fields. Color, normals and roughness then agree with each other.
- The height sits in the blue channel of the ORM texture, which was empty. The material table keeps zero texture bindings per draw; at most 13 texture samples (one control and three per layer) and the existing memory budget remain.
- The shader blends by height near the camera and by plain weights far away.
- Rows, stubble and wetness are values of the terrain vertices, in parts of the vertex color that were unused. They cost no memory and no texture.
- Everything belongs to the setting **Surface detail**. The preset Low turns it off.
- Nothing here changes terrain height, navigation or sight. Authored maps keep their data.

## Alternatives

- **A weight map of 65 x 65:** borders get their shape from height and noise, so more samples would only use memory.
- **Separate detail textures for the near range:** four more textures for each chunk. The new textures already show 3 cm per pixel.
- **Rows as a texture or as decals:** a texture cannot follow the direction of each field, and decals would add a draw for every field.
- **Real furrows in the terrain:** would change the height that units and buildings stand on.

## Consequences

- The vertices are 8 m apart, so the end of the rows is a soft border and not a sharp line.
- Chunks with fields are always drawn with their finest triangles.
- Faint mixtures of two materials are less visible than before. Worn ground around bases is therefore stronger.
