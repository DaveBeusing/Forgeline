# Map climates

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

A map has one of four climates. A climate only changes the picture. Movement, sight, cover, resources and buildings are the same, and the same seed plays the same in every climate.

| New Game | Profile | What differs today |
| --- | --- | --- |
| Summer | none (`biome.temperate.v1`) | nothing, this is the look of every older map |
| Winter | `biome.winter.v1` | snow on the ground, roofs, trees and vehicles, tracks in the snow, falling snow, bare trees, winter uniforms, cold light, darker water |
| Autumn | `biome.autumn.v1` | tall golden grass, trees in many colors, fallen and drifting leaves, moss, pumpkins, wood stacks and camps, rain, low warm sun and ground fog |
| Desert | `biome.desert.v1` | sand, gravel and dry riverbeds, palms and thorn bushes, villages with flat roofs and walled yards, desert uniforms, warm light with blue shadows, more dust |

The desert is the only climate with settlements of its own. They are a separate settlement profile, so the rule stays: with the same settlement profile, a climate only changes the picture.

## How a map names its climate

`BiomeProfiles` in `ForgeLine.World` holds the known profiles. A [generated map](GeneratedBattlefieldMaps.md) names one in `BiomeProfileId` of its recipe, an authored map in `BiomeProfileId` of its terrain visual. The temperate climate is never written down. The validation rejects it as a value, because one map must not have two identities. So all older recipes, packages, saves and replays stay byte for byte the same.

The gameplay identity of a map does not contain the climate. The visual identity and the package hash do.

The map compiler takes the climate as `--biome-profile biome.winter.v1` and writes the whole recipe into its qualification output.

## How the picture finds its look

`BiomeLook` in `ForgeLine.Presentation` describes a climate in one place:

- which material takes the place of each of the eight ground materials, and its color. Grass, crops and reeds take their color from the ground;
- the season of the forest kit: summer, autumn, golden or bare and frosted;
- how much of the meadow is green or dry;
- how much snow lies on objects, and if the ground shows tracks;
- the uniforms of all squads;
- the color of rivers;
- colors for sunlight, sky light and haze, on top of the [time of day](Graphics.md#match-daylight).

The ground of a match (`TerrainPresentationProfile.Biome`) carries the look, and every renderer reads it from there. A look only holds names and numbers. A material that belongs to one climate has the climate in its id, such as `material.world.winter.fresh_snow`. A match skips those of all other climates (`BiomeLook.Uses`), so memory does not grow with the number of climates. The ground always has eight materials.

To add a climate, add its profile to `BiomeProfiles`, its look to `BiomeLook`, and its choice and texts to the New Game screen. `BiomeLookTests` and `BiomeMapTests` check every registered climate.

## Winter

**Ground.** `build/Author-GroundSurfaces.py` writes fresh snow for meadows, trampled snow for earth and frozen mud for wet ground. Rock, concrete and gravel keep their summer material, so roads stay visible. The snow on roads, bridges and roofs has thin places (`SnowNoise` in `PbrLighting.hlsli`), and the dry stalks in the meadow keep their color. The furrows of a field show dark soil between white ridges, and puddles are frozen.

**Snow on objects.** One number of the climate, `Snow`, puts snow on everything that faces up: roofs, walls, wrecks, conifers and vehicles. The shader does it by the direction of the surface, so no model exists twice. Leaves and decals take less snow, units about half as much and uniforms none. The number travels in the same constant as the light from the ground. Selection and team marks are drawn without snow.

**Tracks.** `GroundTraces` keeps one picture of 512 by 512 points for each 256 m chunk that somebody crossed. Vehicles press two bands into it, soldiers a loose path, and buildings a trodden edge. Only units that the player sees leave tracks, and nothing is drawn through fog where a unit was out of sight. Tracks fade within seven minutes of match time, and a pause stops them. At most 48 chunks have tracks (about 17 MB on the graphics card), then the oldest one makes room. The client gives the graphics card at most one changed picture every sixth frame. Tracks need surface detail, so the Low preset has none.

**Air.** `ClimateAir` adds falling snow and white exhaust as particles. The number of flakes is fixed by the particle quality:

| Particle quality | Flakes | Exhaust |
| --- | --- | --- |
| Off, Low | 0 | none |
| Medium | 350 | up to 48 vehicles within 260 m |
| High | 650 | the same |
| Ultra | 1000 | the same |

Shells throw up snow, and craters and dust are darker than in summer, because the soil under the snow is.

## Autumn

**Ground.** `build/Author-GroundSurfaces.py` writes golden grass for meadows, wet earth for dirt roads and mossy concrete. Fallen leaves are part of the first two. The meadow is mostly tall dry grass. It is not higher than the grass of the other climates, so soldiers stay as readable as before.

**Trees.** The season `Golden` of the forest kit gives every kind of tree its own color: brown oak, copper beech, yellow birch and poplar, red hawthorn. Elder and all conifers stay green. Older maps that name autumn trees keep their former colors.

**Moss.** Houses, walls and other things of the map get moss in joints, on roofs and where rain runs down. The shader paints it by place and direction, so no model or texture exists twice. Units and the buildings of the players have none, and neither have fields, because they are worked every year.

**Harvest.** `SettlementYards` adds wood stacks and pumpkins to yards, pumpkins between the plants of most crop fields and a tent camp on some harvested fields. Like all yard objects they are only part of the picture: navigation, cover and saves do not know them.

**Weather and light.** `BiomeLook.Light` and `BiomeLook.Air` know the time of day:

| Preset | In autumn |
| --- | --- |
| Clear day | the sun stands lower and is warmer |
| Overcast | rain falls, roads and roofs are wet, hollows hold puddles |
| Dusk | fog lies on the ground |
| Night | cooler haze, like in summer |

Rain and drifting leaves use the same fixed number of particles as snow (`ClimateAir`): as many drops as flakes, and a fifth as many leaves. At Low there is neither. While it rains, wet ground mirrors the sky but not the sun, because closed clouds hide it.

## Desert

**Ground.** `build/Author-GroundSurfaces.py` writes five materials: fine sand with wind ripples for meadows, packed sand for earth, a gravel plain, cracked clay for wet ground and warm rock with sand in its hollows. The ground has only single dry tufts of grass.

**Plants.** The season `Dry` of the forest kit replaces every plant when the scenery is prepared (`ForestPalette.InDryLand`). Poplars become date palms. Of the wild trees one in ten becomes a thorn tree and the rest low thorn bushes, so a wood turns into open scrub with long lines of sight. Place and number stay the same.

**Settlements.** New Game with the desert climate builds desert villages for *Countryside* and desert towns for *Town*. `SettlementGenerator.Desert.cs` holds both profiles:

| Profile | Content on a map of 3,072 m |
| --- | --- |
| `settlement.desert.v1` | 8 villages of 6 to 12 plots, 18 single yards |
| `settlement.desert_town.v1` | 3 towns of 16 to 30 plots, 3 villages, 8 single yards |

Every place lies on the navigation grid. A yard is 48 m wide: three by three cells of 16 m. Its house and its walls close the ring of outer cells, except for one complete cell in the front, which is the gate. The middle cell is the yard. Lanes between the plots are one cell wide. So every movement class reaches every yard, which `DesertSettlementTests` checks for ten seeds together with the strategic audit. The other plots are blocks of two to five storeys, a market with a domed hall or an arcade, a workshop with a water tower, and an irrigated palm garden.

Yard walls are buildings of the settlement: they block vehicles, stop shots, show damage and leave rubble that can be crossed. Navigation keeps half a meter around every obstacle, therefore a wall stands 0.95 m inside its cell.

A recipe with a desert settlement needs the desert climate, because other matches do not load these models. Their names begin with `desert_`.

**Light and dust.** The sun is warm, and the light of the open sky turns shadows blue. Vehicles raise 1.6 times as large dust clouds. The number of particles stays the same, and at the particle quality Off there are none.

## Pictures

The reference run renders a small set of every climate, see [Pictures of every climate](VisualBudgets.md#pictures-of-every-climate). A reference capture request takes `biomeProfileId` together with the scenes `MapGenerated`, `MapForest` and `MapFields` and the three battles. In the desert `MapFields` shows the first village. In winter every unit comes along a bend of 80 m first, so that its tracks are in the picture.
