# Fine surfaces, contact shadows and calm highlights

Status: Accepted.

## Context

From near, the texture of a tank or a house has too few texels to show what it is made of. An atlas cell covers a whole side of
a vehicle, so a larger atlas alone would cost memory and still show neither brush strokes nor concrete pores. Wheels, hatches
and sandbags stood on the ground without a shadow of their own, because a texel of the shadow map is larger than the gap below
them. From far away, relief that is smaller than a pixel made highlights sparkle while the camera moved.

## Decision

- Seven fine textures (paint, bare metal, concrete, brick, wood, cloth, rubber) repeat every 2.56 m. Each holds slope, tone and
  roughness of one height field, where one half changes nothing. `build/Author-Surfaces.py` draws them.
- A material names the surface of each cell of its texture (`fineSurfaces`, one letter per cell). The client turns this into a
  small texture with the numbers of the fine textures. The materials keep their count, and draws are not split.
- The shader lays the fine texture on the object itself, from the two sides that a place faces most. It needs no second set of
  texture coordinates and moves with turrets, wheels and soldiers. Glass, leaves, cards and ground marks stay as they are.
- Dust and damage come from what the picture already knows: height above the foot of the object, direction of the surface,
  corners, the climate of the map and the damage state. Nothing is stored, so replays and saves do not change. The number that
  names the team also carries the damage and which share of the height of the object lies below the origin of a piece.
  Both are the same for all objects with one look, so the graphics card can put them together too.
- Everything fades out between 60 and 130 m. Beyond that the shader takes the old path.
- The setting "Surface detail" that already controls the ground also controls this. It is off in Low.
- From High on, the pass that smooths the ambient occlusion follows the sunlight back for 0.4 to 1.6 m through the depth of the
  picture. Its second channel takes sunlight from the lit share of a place. Fire, glow and smoke are left out, because they have
  next to no sky light. Beyond 150 m there is no search.
- The asset compiler keeps in the alpha of smaller relief levels how much the averaged normals differ. The shader widens
  highlights by it, as the relief would have scattered the light.

## Consequences

- Units and near buildings get larger atlases: 4096 for the colors of the production atlas, 2048 for relief, 1024 for roughness.
  They are streamed, so a scene pays only for what it shows. The fine textures stay complete and take 2.4 MB.
- The limit for assets that are never released rises from 224 to 256 MB.
- The compiler version rises, so all assets are compiled again once.
- The cost on real graphics cards is still open and listed with the other measurements.

The Blender masters under `assets/staged` were qualified with the materials before this change. Shapes, exports and masters are the same, so their `lineage.json` files now name the changed materials. The masters themselves were not opened again. The earlier value stays in the files: as `qualifiedSourceSignature` for world props, `qualifiedCanonicalSignature` for vegetation and `sourceSignature` for the other families.
