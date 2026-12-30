# Map climates

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

A map has one of four climates. A climate only changes the picture. Movement, sight, cover, resources and buildings are the same, and the same seed plays the same in every climate.

| New Game | Profile | What differs today |
| --- | --- | --- |
| Summer | none (`biome.temperate.v1`) | nothing, this is the look of every older map |
| Winter | `biome.winter.v1` | light grey ground, winter uniforms, cold light, darker water |
| Autumn | `biome.autumn.v1` | golden ground, colored trees, warm light |
| Desert | `biome.desert.v1` | sandy ground, desert uniforms, strong warm light and haze |

Winter, autumn and desert borrow the temperate ground materials and give them another color. Their own materials, plants, buildings and weather follow with the issues of each climate.

## How a map names its climate

`BiomeProfiles` in `ForgeLine.World` holds the known profiles. A [generated map](GeneratedBattlefieldMaps.md) names one in `BiomeProfileId` of its recipe, an authored map in `BiomeProfileId` of its terrain visual. The temperate climate is never written down. The validation rejects it as a value, because one map must not have two identities. So all older recipes, packages, saves and replays stay byte for byte the same.

The gameplay identity of a map does not contain the climate. The visual identity and the package hash do.

The map compiler takes the climate as `--biome-profile biome.winter.v1` and writes the whole recipe into its qualification output.

## How the picture finds its look

`BiomeLook` in `ForgeLine.Presentation` describes a climate in one place:

- which material takes the place of each of the eight ground materials, and its color. Grass, crops and reeds take their color from the ground;
- if the forest kit shows its autumn colors;
- the uniforms of all squads;
- the color of rivers;
- colors for sunlight, sky light and haze, on top of the [time of day](Graphics.md#match-daylight).

The ground of a match (`TerrainPresentationProfile.Biome`) carries the look, and every renderer reads it from there. A look only holds names and numbers. Materials are loaded when something of the chosen climate is drawn, so memory does not grow with the number of climates. The ground always has eight materials.

To add a climate, add its profile to `BiomeProfiles`, its look to `BiomeLook`, and its choice and texts to the New Game screen. `BiomeLookTests` and `BiomeMapTests` check every registered climate.

## Pictures

A reference capture request takes `biomeProfileId` together with the scenes `MapGenerated`, `MapForest` and `MapFields`.
