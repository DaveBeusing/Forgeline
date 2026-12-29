# Map climates

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

A map has one of four climates. A climate only changes the picture. Movement, sight, cover, resources and buildings are the same, and the same seed plays the same in every climate.

| New Game | Profile | What differs today |
| --- | --- | --- |
| Summer | none (`biome.temperate.v1`) | nothing, this is the look of every older map |
| Winter | `biome.winter.v1` | snow on the ground, roofs, trees and vehicles, tracks in the snow, falling snow, bare trees, winter uniforms, cold light, darker water |
| Autumn | `biome.autumn.v1` | golden ground, colored trees, warm light |
| Desert | `biome.desert.v1` | sandy ground, desert uniforms, strong warm light and haze |

Autumn and desert borrow the temperate ground materials and give them another color. Their own materials and plants follow with the issues of each climate.

## How a map names its climate

`BiomeProfiles` in `ForgeLine.World` holds the known profiles. A [generated map](GeneratedBattlefieldMaps.md) names one in `BiomeProfileId` of its recipe, an authored map in `BiomeProfileId` of its terrain visual. The temperate climate is never written down. The validation rejects it as a value, because one map must not have two identities. So all older recipes, packages, saves and replays stay byte for byte the same.

The gameplay identity of a map does not contain the climate. The visual identity and the package hash do.

The map compiler takes the climate as `--biome-profile biome.winter.v1` and writes the whole recipe into its qualification output.

## How the picture finds its look

`BiomeLook` in `ForgeLine.Presentation` describes a climate in one place:

- which material takes the place of each of the eight ground materials, and its color. Grass, crops and reeds take their color from the ground;
- the season of the forest kit: summer, autumn or bare and frosted;
- how much of the meadow is green or dry;
- how much snow lies on objects, and if the ground shows tracks;
- the uniforms of all squads;
- the color of rivers;
- colors for sunlight, sky light and haze, on top of the [time of day](Graphics.md#match-daylight).

The ground of a match (`TerrainPresentationProfile.Biome`) carries the look, and every renderer reads it from there. A look only holds names and numbers. A material that belongs to one climate has the climate in its id, such as `material.world.winter.fresh_snow`. A match skips those of all other climates (`BiomeLook.Uses`), so memory does not grow with the number of climates. The ground always has eight materials.

To add a climate, add its profile to `BiomeProfiles`, its look to `BiomeLook`, and its choice and texts to the New Game screen. `BiomeLookTests` and `BiomeMapTests` check every registered climate.

## Winter

**Ground.** `build/Author-GroundSurfaces.py` writes fresh snow for meadows, trampled snow for earth and frozen mud for wet ground. Rock, concrete and gravel keep their summer material, so roads stay visible. The furrows of a field show dark soil between white ridges, and puddles are frozen.

**Snow on objects.** One number of the climate, `Snow`, puts snow on everything that faces up: roofs, walls, wrecks, conifers and vehicles. The shader does it by the direction of the surface, so no model exists twice. Leaves and decals take less snow, units about half as much and uniforms none. The number travels in the same constant as the light from the ground. Selection and team marks are drawn without snow.

**Tracks.** `GroundTraces` keeps one picture of 512 by 512 points for each 256 m chunk that somebody crossed. Vehicles press two bands into it, soldiers a loose path, and buildings a trodden edge. Only units that the player sees leave tracks, and nothing is drawn through fog where a unit was out of sight. Tracks fade within seven minutes of match time, and a pause stops them. At most 48 chunks have tracks (about 17 MB on the graphics card), then the oldest one makes room. The client gives the graphics card at most one changed picture every sixth frame. Tracks need surface detail, so the Low preset has none.

**Air.** `WinterAir` adds falling snow and white exhaust as particles. The number of flakes is fixed by the particle quality:

| Particle quality | Flakes | Exhaust |
| --- | --- | --- |
| Off, Low | 0 | none |
| Medium | 350 | up to 48 vehicles within 260 m |
| High | 650 | the same |
| Ultra | 1000 | the same |

Shells throw up snow, and craters and dust are darker than in summer, because the soil under the snow is.

## Pictures

A reference capture request takes `biomeProfileId` together with the scenes `MapGenerated`, `MapForest` and `MapFields`. In winter every unit comes along a bend of 80 m first, so that its tracks are in the picture.
