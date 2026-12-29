# One table for materials and textures

## Status

Accepted

## Context

The shaders read their textures from fixed slots. Objects set four textures for every change of the material, and the ground set its control texture for each chunk and twelve more for each new mix of ground materials. Thirteen slots also were the limit for the ground. A draw call could show one material only, which rules out draw calls that the graphics card puts together by itself.

## Decision

- All materials stand in one buffer with 4,096 entries of 48 bytes. An entry holds the numbers of its four textures, the scale and offset of the texture coordinates, roughness, metallic and the strength of its own light.
- All textures already have a fixed place in one descriptor heap. Shaders now read this heap directly by number. It grows from 4,096 to 16,384 places.
- A pipeline with `MaterialTable = true` gets the buffer and the heap when it is set. Nothing else has to be bound. `Shaders/MaterialTable.hlsli` is the matching part for shaders.
- Objects, buildings, decorations and ground marks carry the number of their material in the instance data. Neighboring pixels can need different textures, so the shader marks the number as not uniform.
- The ground keeps one draw call per chunk (since [Complete terrain at every distance](CompleteTerrainAtEveryDistance.md): one for all). A buffer holds one record per chunk with its control texture, its four materials, scales and colors. The draw call picks the record with its first instance.
- Changed entries are copied on the graphics card between the draws that read the old and the new content. An entry may therefore change at any time.
- A frame that uses the table may read any texture. Textures and entries that are given back stay until that frame is finished. A free entry points to an empty texture, so a wrong number shows black and never an old picture.

Entries for textures that are not loaded yet get the neutral textures of the asset store. `IGraphicsMaterial.Update` puts the real ones in later.

## Measurements

Reference scenes at 640 × 360, Medium, software rendering.

| | Before | After |
| --- | ---: | ---: |
| Textures set per frame in `BattleTheatre` | 88 | 0, the table is set 3 times |
| Different pixels in `IndustrialBase` and `BattlefieldCombat` | | 0 |
| Different pixels in `BattleTheatre` | | 1 of 230,400, by the smallest step |

The one pixel comes from rounding: the numbers of a material no longer pass through the interpolation between vertices, and the ground reads roughness and metallic without packing them into 16 bits.

## Consequences

- The number of textures set no longer grows with the number of materials or chunks. The number of draw calls stays the same, because different meshes still need different draw calls. Moving that to the graphics card is a separate step.
- Copies of one mesh with different materials, such as an intact and a damaged building, stay in separate draw calls. The records of a frame name one material for each draw call. In the reference scenes merging them would save one of 37 draw calls.
- An instance keeps its 112 bytes, because the recorded picture data requires this size. 28 of them are unused for objects with a material.
- The first use of the table in a frame waits for all textures that are still being copied, not only for the visible ones. Loading during a match has to put a texture into an entry only after its copy is finished.
- Recordings of a frame no longer list the textures of each draw call of objects and ground. The list of materials for each group of objects and for each chunk is still there.
