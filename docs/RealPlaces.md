# Maps of real places

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

A real place becomes a reproducible source for a battlefield. This page covers the import, the ground, roads, bridges, water, houses and fair starts, and how a place gets into the game. Cologne was the first one and serves as the example here. [Duisburg-Ruhrort and the Rur reservoir](#duisburg-ruhrort-and-the-rur-reservoir) followed.

![Imported layers of Cologne. The red frame is the map, the area around it is the margin.](images/places/cologne-layers.jpg)

*© OpenStreetMap contributors, heights: Geobasis NRW, dl-de/zero-2-0.*

## Play on a place

`New Game` > `MAP SOURCE` > `REAL PLACE` lists the places. Every row works as on the other pages.

| Row | Choice |
| :--- | :--- |
| `PLACE` | Cologne, Duisburg-Ruhrort or the Rur reservoir |
| `CLIMATE` | Summer, autumn or winter |
| `MATCH TYPE` and the rest | as on every other map |

Beside the rows stand the finished map with both bases and all deposits, and the facts: country, size, climate, share of the city, crossings, houses, deposits and usual length of a match. The share of the city counts squares of 64 m with at least one house. The usual length is an estimate until full matches are measured. The credit for the data stands below the rows, in every window size.

![New Game with Cologne, in German and in English at 200 % interface size.](images/places/new-game-place.jpg)

*© OpenStreetMap contributors (ODbL), Overture Maps, Geobasis NRW.*

### Add a place to the game

The game ships a compiled file, not the place source. Computing Cologne from its source takes many seconds, loading the compiled file less than one.

```powershell
dotnet run --project tools/ForgeLine.MapCompiler --configuration Release -- --compile-place assets/source/maps/cologne assets/maps/runtime/cologne.v2.flplace
```

1. Compile the place. The command prints the SHA-256 of the content, both starts and all deposits.
2. Enter name, country, SHA-256, climates, usual length and credit in `RealPlaces.All`. The game never searches folders for places.
3. Add the file to the list in `build/Validate-ScenarioPackage.ps1`, and the German names (`Menu.<name>`) to `HudText.de.resx`.

A `.flplace` file holds the map, the heights, the grounds and the houses, compressed with Brotli. The SHA-256 covers the unpacked content, and a damaged or changed file does not load. Every climate is a match key of its own (`place.cologne.v2`, `place.cologne.autumn.v2`, `place.cologne.winter.v2`), so saves and replays need no new field. A change to the source or to the layout rules needs a new compiled file with the next version in its name, and a test compares both. Older versions stay in `RealPlaces.Older` for saves and replays. New Game only offers the latest. `--compile-place` always writes the latest version.

## Import a place

```powershell
python -m pip install -r build/places/requirements.txt
python build/places/fetch_place_inputs.py cologne
python build/places/build_place_source.py cologne
python build/places/draw_place.py cologne overview.png
```

1. Write `assets/source/maps/<place>/description.json`: name, center in WGS84 as latitude and longitude, edge length and margin in meters, rotation in degrees clockwise, if wanted the stretch of the heights (`heightPercent`, 50 to 200), whether railway bridges carry vehicles (`railwayBridgesCarryVehicles`), if wanted the [starts and expansion sites](#starts-and-deposits) and the [famous buildings](#landmarks), the Overture release and the source of the heights. Edge and margin are whole chunks of 256 m.
2. `fetch_place_inputs.py` is the only step that needs the network. It reads the area out of the public files and stores it under `inputs/`, with a record of address, release, date, licence and SHA-256.
3. `build_place_source.py` turns the inputs into the place source. It needs only the Python standard library and always gives the same bytes. `--verify` compares without writing.

The inputs are committed, because the providers remove old releases. Build, game and tests never use the network.

## Files

| File | Content |
| :--- | :--- |
| `place.json` | Projection, size, format of the heights, number and SHA-256 of all files, sources |
| `buildings.json` | Outlines with use, floors, height and roof shape, as far as known |
| `roads.json`, `rails.json` | Lines with class, surface, width, bridge and level |
| `water.json`, `landuse.json` | Areas and lines with class |
| `structures.json` | Bridges, piers, walls, fences, hedges, platforms, parking areas |
| `objects.json` | Single trees, street lamps, benches, fountains |
| `heights.bin` | Heights every 4 m, the lattice of the terrain |

- **Coordinates** are whole decimeters in one list: x, z, x, z. x points right, z points down, and (0, 0) is the upper left corner of the map, as on all other maps. The margin has negative values or values beyond the edge.
- **Projection** is the UTM zone of the center. Up is grid north, turned by the rotation.
- **Clipping** happens at the outer edge of the margin. A building that crosses this edge is left out, because half a building is no building.
- **Simplification** moves no line by more than 0.5 m.
- **Left out:** names, addresses, footpaths, steps, tunnels, indoor ways, underground buildings, buildings below 12 m² and areas below 20 m².

## Heights

`heights` in the description names the source:

| Value | Model |
| :--- | :--- |
| `nrw-dgm1-<year>`, or both years if neighbouring tiles differ: `nrw-dgm1-2021-2022` | North Rhine-Westphalia, one height every meter, bare ground without buildings, trees and bridges |
| `copernicus` (default) | The whole world, one height every 30 m, with roofs and treetops. Its licence needs a [notice](https://documentation.dataspace.copernicus.eu/APIs/SentinelHub/Data/DEM/resources/license/License-COPDEM-30.pdf) in `LICENCES.md` and the credits. |

Cologne uses the 1 m model of 2022. Each point of the 4 m lattice takes the median of the 16 samples around it, so a single wall or gap does not count. The water is flat at the level of the survey; the river bed is not part of the model.

![Relief of the same area: Copernicus on the left, the 1 m model on the right.](images/places/cologne-heights.jpg)

*Left: produced using Copernicus WorldDEM-30 © DLR e.V. 2010-2014 and © Airbus Defence and Space GmbH 2014-2018 provided under COPERNICUS by the European Union and ESA; all rights reserved. Right: Geobasis NRW.*

If the server cannot be reached, download the tiles elsewhere and pass the folder. The vector data stays as recorded:

```powershell
python build/places/fetch_place_inputs.py cologne --only-heights --tiles D:/tiles
```

## Ground

`PlaceTerrainFactory.Create` turns a place source into the terrain of a map, with the same chunks of 256 m and samples every 4 m as all other maps. Everything is counted in whole millimeters and in a fixed order, so every system gets the same ground and the same SHA-256.

![Relief of the source, relief of the finished ground, and the difference between them: blue is lower, orange is higher, full color from 5 m.](images/places/cologne-terrain-heights.jpg)

*Heights: Geobasis NRW, dl-de/zero-2-0. Water and roads: © OpenStreetMap contributors.*

1. **Clear.** A single sample that stands more than 3 m off its surroundings takes their median.
2. **Stretch.** `heightPercent` stretches the heights around their middle. Cologne stays at 100: embankments and the hill in the west already read well from the camera, and at 150 their sides turn into rock. Values from 50 to 200 are allowed. Less than 100 opens a landscape that is too steep for vehicles, such as the valley of the Rur at 65.
3. **Level start areas.** Each area of the recipe becomes flat and passes into the surroundings over 96 m.
4. **Lower the beds.** The survey knows only the surface of the water. The bed lies 5 m below it for rivers and reservoirs, 3 m for lakes, basins and canals, 1.5 m for ponds and other small waters, and 0.6 m for streams that are only a line. The banks slope down. `Waters` returns the level of each area.
5. **Level roads and railways.** They are smoothed until no step between two samples is higher than 0.64 m, which is 16 % along an axis. Where a road touches a bank, the road wins. Bridges over water are part of the ground, see [below](#bridges).

Beyond the border the ground continues with the real heights of the margin. Over the outer half of the margin it passes into the usual hills.

| Cologne, 4096 m, 256 chunks | Value | Limit |
| :--- | ---: | ---: |
| Difference outside roads and water, on average | 0.001 m | 1 m |
| Difference on roads and railways, on average | 0.09 m | 1 m |
| Steepest road | 12.7° | 24° for heavy vehicles |
| Bed of the Rhine below its surface | 5 m | |
| Time to create the ground | about 1 s | |

![The hill in the west from 120, 260 and 900 m, and the bank of the Rhine from the same distances. Nearby roads are painted on the ground; water and buildings are still missing, so the bed of the river lies dry.](images/places/cologne-terrain-views.jpg)

*Heights: Geobasis NRW, dl-de/zero-2-0. Roads and water: © OpenStreetMap contributors.*

## Roads, bridges and water

`PlaceInfrastructure.Create` turns a place source into the ground, the road graph with its crossings, streets, tracks, rivers, water surfaces and blockers. `CreateMap` makes a battlefield of it once starts and deposits are chosen.

![A tank column stops at the broken part of the Deutz Bridge, the bank of the Rhine, the motorway junction in the east and the tracks in front of the main station.](images/places/cologne-infrastructure-views.jpg)

*Heights: Geobasis NRW, dl-de/zero-2-0. Roads, railways, bridges and water: © OpenStreetMap contributors.*

### Roads

| Class of the source | In the game |
| :--- | :--- |
| `motorway`, `trunk`, `primary`, `secondary`, `tertiary` | Main road: supply trucks plan with it. Capacity 120 per second, 160 from a width of 14 m. 120 is the load of one truck |
| `unclassified`, `residential`, `living_street`, `pedestrian` | Street: paved ground that everybody can use |
| `service`, `track` | Left out |

`PlaceRoadNetwork` cleans the lines in this order:

1. **Join** the short pieces of the source to long lines and draw two carriageways of one road as one.
2. **Close gaps** that tunnels or a dropped carriageway leave in the main roads: over opposite ends up to 320 m apart, otherwise along other roads of the source, up to 600 m.
3. **Meet on the ground.** Every crossing of two roads is a junction, also where one passes over the other in reality. Junctions closer than 12 m become one.
4. **Remove** stubs and parts without a connection to the rest.

Cologne keeps 65 km of main roads and 130 km of streets. The map draws them with round corners; vehicles and supply use the original lines.

### Bridges

- Bridges of 32 m and more over water become crossings. A deck runs straight from bank to bank, at least 6 m above the water.
- Every deck consists of sections of about 64 m. Each one is a crossing of its own: it takes damage, breaks, blocks the way and is repaired like the bridges of the other maps, while the rest of the deck stays.
- Railway bridges carry vehicles only with `railwayBridgesCarryVehicles`. Cologne sets it, so the Hohenzollern Bridge is the fourth way over the Rhine beside the Zoo, Deutz and Severin bridges.
- The simulation has the height of the deck as its ground. The picture cuts the river bed below and puts deck and piers on it.

### Water

- Rivers, harbours, lakes and ponds keep their real outline and level. The river runs in the direction of its line in the source; harbours and lakes stand still.
- Water deeper than 0.6 m blocks everybody, in cells of 16 m. The way over a deck stays open.
- Beyond the border the river goes on through the margin and from there through the hills.

### Railways

Tracks are scenery on their real lines, with a bed of gravel in stations and yards. They stop nobody. In a road they lie level with its surface. Where a railway crosses a road or water on a bridge of its own, the track has a gap.

![The map of the place as the player sees it.](images/places/cologne-map.jpg)

*© OpenStreetMap contributors, heights: Geobasis NRW, dl-de/zero-2-0.*

| Cologne | Value |
| :--- | ---: |
| Road graph | 1143 nodes, 1242 links |
| Crossings | 25 sections of 5 decks, 4 of the decks over the Rhine |
| Road points that wheeled, tracked and heavy vehicles cannot reach | 0 of 14,525 |
| The same after the middle of any single deck has fallen | 0 |
| Tracks | 131 km |
| Time to create everything | about 2 s |

## Houses

`PlaceBuildings.Create` fills the outlines of the real buildings with models of the [settlement kit](ProceduralSettlements.md#models). Pass the result to `CreateMap`. Areas that have to stay empty, such as a start, are further arguments.

![The outlines of the old town of Cologne beside the houses of the game.](images/places/cologne-houses-plan.jpg)

![The old town from the north, the quarters in the west, the north of the city and the right bank of the Rhine.](images/places/cologne-houses-views.jpg)

*Outlines and roads: © OpenStreetMap contributors. Heights: Geobasis NRW, dl-de/zero-2-0.*

1. **Storeys.** They come from the source, else from the height, else from the middle of the known buildings within about 200 m. About half of the buildings have neither value.
2. **Class** by use, area and storeys: detached house, house in a closed row, block of flats, tower, office, public building, hall, church, shed.
3. **Shapes.** Outlines that touch, stand at about the same angle and belong to one class become one shape. Recesses and light wells up to 4 m wide close. Shapes below 40 m² are dropped.
4. **Keep the streets free.** Every road reserves the neighbouring cells of 8 m that cost the fewest square meters of houses. Where real fronts stand closer, they step back.
5. **Fill.** The largest rectangle of a shape takes a row of one model, at 76 to 125 % of its size, at most 39 m high because aircraft fly from 40 m, and with its front to the nearest street. What remains gets smaller houses until no rectangle of 50 m² is left. Coverage counts most, then the number of storeys, then few large models.
6. **Check.** A model stands only where it touches no water, road, track or other building, and where the ground below it falls by less than 4 m. Otherwise it moves by up to 1.2 m, shrinks by up to 12 % or is left out.

| Cologne | Value |
| :--- | ---: |
| Real outlines from 25 m² | 4.04 km² |
| Below a model | 85.1 % |
| Buildings | 13,587 |
| Road points that some unit cannot reach | 0 of 14,525 |
| Time to place all houses | about 6 s |

- **Cells of 8 m.** A match on a place with houses needs `NavigationCellSizeMeters` = `PlaceBuildings.NavigationCellMeters`. With the usual 16 m many streets are closed.
- All houses follow the rules of the settlement kit: cover, damage, collapse and squads inside.
- The facades are the ones of a German city: plaster, brick and tiled roofs. A place in another region needs its own list of models in `PlaceBuildings`.
- Famous buildings can have [models of their own](#landmarks).

### Landmarks

A few buildings make a city recognizable. They have models of their own, which are original work from `build/settlement/landmarks.py` and only follow the real size and outline.

![The bank with the railway bridge before and after, the main station, the old town, the trade fair on the right bank and the view from above.](images/places/cologne-landmarks.jpg)

| Model | Stands for | Size | Triangles near / middle / far |
| :--- | :--- | ---: | ---: |
| `cathedral` | Cologne Cathedral | 146 x 86 m, 157 m high | 8,036 / 5,132 / 2,160 |
| `station_hall` | The hall of the main station | 255 x 64 m, 26 m high | 9,912 / 4,428 / 998 |
| `romanesque_church` | Great St. Martin | 55 x 37 m, 80 m high | 2,310 / 1,174 / 738 |
| `fair_tower` | The tower of the trade fair | 10 x 10 m, 85 m high | 2,762 / 1,496 / 504 |
| `rail_arch` | An arch of the Hohenzollern Bridge | 129 x 26 m, 22 m high | 1,130 / 378 |

`description.json` places them, and `build_place_source.py` copies the list:

```json
"landmarks": [{ "model": "cathedral", "at": [1638.7, 1891.5], "degrees": 0 }]
```

`at` is the middle in meters on the map. `degrees` is the turn of the long side from the right edge towards the lower edge. The model has to exist in the settlement kit.

- A landmark keeps its place and size. It comes before all other houses, which then fill only what is left of the real outlines. The search for starts and deposits keeps away from it.
- Its walls are one rectangle for units, sight and shots. The corners between the arms of the cathedral are therefore closed. Small paths that cross the rectangle end there, and the ways of all units lead around it.
- It takes damage, collapses and lets squads in like every other house. The cathedral takes about 5,800 points of damage, twice as much as the largest block of flats.
- The cathedral stands on a hill that falls away towards the Rhine. A stone wall of 4.5 m below its floor closes the gap there. Elsewhere the wall is in the ground.
- Aircraft fly over a building above 40 m. The [flight surface](AirMovement.md) rises towards it and stays like that after a collapse.
- **Arches.** A railway bridge of at least four sections gets steel arches without an entry in the list. Each arch spans two sections and disappears when either of them falls. A repaired deck has none. Arches stop neither units nor shots.
- **Cost.** The city has 268 things fewer with all landmarks, because they take the place of ordinary houses. Time of a frame in the software renderer, 1280 x 720:

| View | Without landmarks | With landmarks | Draw calls |
| :--- | ---: | ---: | ---: |
| Above the station, 1,000 m | 9.9 s | 10.0 s | 201 / 206 |
| Station hall in front, 300 m | 16.0 s | 16.6 s | 275 / 274 |

The software renderer always uses Low. Quarter textures keep the landmarks readable, and the measurement on a graphics card is open.

### Speed of a dense city

A house is not an entity. It lives in the plan of the map, and only the health of damaged houses is stored. Untouched houses therefore add nothing to a save. Lines of sight, routes, cover and explosions look up the walls near them in an index (`ObstacleIndex`).

| Houses | 0 | 500 | 2,000 | 6,000 | 13,514 |
| :--- | ---: | ---: | ---: | ---: | ---: |
| Boxes of their walls | 0 | 3,634 | 14,632 | 43,938 | 99,981 |
| Create the match | 120 ms | 142 ms | 166 ms | 327 ms | 328 ms |
| Memory of the match | 19.6 MB | 21.5 MB | 26.9 MB | 39.3 MB | 57.8 MB |
| Quiet tick | 1.4 ms | 2.2 ms | 2.3 ms | 2.5 ms | 2.5 ms |
| Tick in which a house collapses | - | 17 ms | 18 ms | 21 ms | 33 ms |
| Way from base to base | 5.7 ms | 5.1 ms | 4.9 ms | 4.4 ms | 3.4 ms |
| Save | 9,034,283 bytes | the same | the same | the same | the same |

Before the index, a collapse took 72 to 77 ms with all houses and 36 to 44 ms with 6,000. A battle of 500 units per side takes 41 ms per tick at the median with 6,000 houses and 44 ms without any. At p95 it is 215 ms and 191 ms. All values come from a virtual machine with four slow processors. `ForgeLine.Simulation.Benchmarks --dense-city <place folder> <report.json> [houses] [units per side] [ticks] [workers]` repeats them.

**Picture.** Distant houses are [view cards](Graphics.md#view-cards) of two triangles, which the graphics card draws in groups. Merged blocks would save little and would have to be split when a house is hit. At a camera distance of 1,000 m the whole city takes 146 draw calls, and a generated map of the same size with towns and dense forest takes 280. Time of a frame in the software renderer, Medium, 1280 x 720:

| Camera distance | Generated map | Cologne without houses | Cologne |
| :--- | ---: | ---: | ---: |
| 400 m | 12.9 s | 10.7 s | 14.0 s |
| 1,000 m | 7.9 s | 9.8 s | 12.5 s |

A software renderer pays for covered pixels, not for objects. These times say little about a graphics card, and the measurement on the reference machine is open.

**Low.** Each picture on a view card has only 48 pixels. Quarter textures left 12 of them and turned houses into blots, so these sheets lose one level at most. That takes about 5 MB more graphics memory on Low.

![Cologne from 1,100 m and 1,900 m on Low, before on the left and after on the right.](images/places/cologne-low-distance.jpg)

Trucks follow streets more slowly than on open maps: about 80 m in 20 seconds from a standing start. It is the same without houses and comes from the cells of 8 m.

## Land use, trees and street furniture

`PlaceLandUse` turns the areas of the source into one ground for every 4 m. `PlaceScenery.Create` places the things of the source; pass its result to `CreateMap`, together with the climate if the map has one.

![A wood in the green belt, a park with a pond, gardens beside the railway, and parking areas.](images/places/cologne-land-use.jpg)

*Land use, trees, roads and outlines: © OpenStreetMap contributors. Heights: Geobasis NRW, dl-de/zero-2-0.*

### Ground

| Land use of the source | Ground | What it shows |
| :--- | :--- | :--- |
| `residential`, `school`, `university`, `hospital` and similar | paved within 3 m of houses and streets, else lawn | concrete, grass |
| `commercial`, `retail`, `plaza`, `pedestrian`, `parking`, `platform`, `schoolyard` | Paved | concrete slabs |
| `industrial` | Industrial | worn industrial ground |
| `railway`, `shingle`, `track`, `substation` | Gravel | gravel |
| `park`, `cemetery`, `zoo`, `recreation_ground`, `village_green`, `tree_row` | Park | grass with bushes and single trees |
| `grass`, `pitch`, `dog_park` | Lawn | short grass |
| `meadow`, `grassland`, `wetland`, `greenfield` | Meadow | grass and earth |
| `farmland` | Field | earth with rows |
| `allotments`, `garden`, `flowerbed`, `orchard`, `vineyard`, `plant_nursery` | Garden | grass and earth |
| `forest`, `wood` | Wood | forest floor |
| `scrub`, `shrubbery`, `heath` | Scrub | bushes |
| `sand`, `beach`, `playground` | Sand | sand |
| `construction`, `brownfield` | Soil | bare earth |
| `bare_rock` | Rock | rock |

- Areas overlap. Lawns, woods and squares win over parks, parks win over quarters, and within one of these groups the smaller area wins.
- **Gaps.** Cells beside a house or a street are paved, cells beside a track are gravel. Up to 32 m around known ground a gap continues its neighbour, such as a park, or becomes lawn. What is left keeps the usual ground of the climate, so no spot is bare.
- In the margin beyond the border the ground passes into the usual hills as before.

| Cologne | Share |
| :--- | ---: |
| Ground from the source | 81.0 % |
| Ground from a rule | 18.9 % |
| Left to the climate | 0.1 % |

### Woods

Woods are cells of 8 m (`WoodMap`), of which at least half is wood and none holds a road, a track, a house or water. Groups below four cells become bushes. Cologne has 33 ha of them. The same cells decide all of this:

| | In a wood |
| :--- | :--- |
| Picture | dense trees, bushes on the outer 3 m |
| Sight | hides what is inside and behind, except within 32 m. Aircraft look over it, like over the woods of other maps |
| Cover | a squad takes 75 % of the damage, as beside a row of trees |
| Speed | infantry 85 %, tracked vehicles 65 %, wheeled vehicles 50 % |
| Drones | trees catch some of them |

Routes do not avoid woods. Other maps have no `WoodMap` and play as before.

### Things

| Source | In the game | Cologne |
| :--- | :--- | ---: |
| `tree`, `tree_row` | broad trees, slim ones where a house is close. A tree every 9 m in a row; trees up to 11 m apart give cover | 3,413 |
| `street_lamp` | lamp that faces its street | 1,942 |
| `parking` | cars in rows on two of five places, at most 2,400 | 2,400 |
| `fence`, `wall`, `city_wall`, `hedge` | fence, stone wall, concrete wall, hedge | 5,791 |
| `bench` | bench | 1,209 |
| `allotments` | beds and greenhouses, at most 700 | 700 |
| `playground` | sandbox, swing and slide | 227 |
| `farmland` | rectangles of 8 m tiles along the longest side, one in three harvested, hedges on the real border | none on the map |

Things stand on their real place. The streets of the game are wider than some real ones, so what would stand in a street moves to its side. Nothing stands in a house, a track, water or the start of a player. Vehicles crush these things, as on other maps. A place has at most 49,152 houses, pieces of track and things; if they were too many, benches would go first.

Retaining walls, fountains, power towers and piers of the source are left out.

### Cost

Measured as in [Speed of a dense city](#speed-of-a-dense-city), with all houses:

| | Before | With land use and things |
| :--- | ---: | ---: |
| Create the match | 329 ms | 323 ms |
| Memory of the match | 57.8 MB | 61.7 MB |
| Quiet tick | 2.5 ms | 1.9 ms |
| Tick in which a house collapses | 34 ms | 26 ms |
| Save | 9,034,283 bytes | 9,034,472 bytes |
| Draw calls at a camera distance of 1,000 m, Medium | 146 | 228 |

The differences between the times are noise. A generated map with towns and dense forest takes 280 draw calls. The time of a frame on a graphics card is not measured yet.

### Climates

All four [climates](MapClimates.md) work on a place. In winter snow also lies on yards, squares and gravel, and only a part of the stone looks out of it, because a white city with bare squares would look cleared.

![The same wood and the same park in winter, autumn and desert.](images/places/cologne-climates.jpg)

*Land use, trees, roads and outlines: © OpenStreetMap contributors. Heights: Geobasis NRW, dl-de/zero-2-0.*

## Duisburg-Ruhrort and the Rur reservoir

Two more places offer other battles: a harbour with industry, and wooded hills with a lake.

![Duisburg-Ruhrort with the container terminal, the blast furnace and gas holder, and the whole place from 1,500 m. Then the Rur reservoir with its dam, the weir and power station at Heimbach, and the lake.](images/places/ruhrort-and-rur.jpg)

*Outlines, water, roads and land use: © OpenStreetMap contributors. Heights: Geobasis NRW, dl-de/zero-2-0.*

| | Duisburg-Ruhrort | Rur reservoir |
| :--- | :--- | :--- |
| Battle | harbour basins, works, rail yards, short ways | steep woods, few roads, long ways around the lake |
| Center | 51.462, 6.745 | 50.632, 6.445 |
| Heights | survey of 2025 | surveys of 2021 and 2022, at 65 % |
| Starts | named in the description | found by the search |
| Compiled file | 2.3 MB | 1.9 MB |
| Time to compile | 36 s | 80 s |

The Rur valley keeps 65 % of its height. At 80 and 100 % no layout passes the check, because vehicles cannot leave the valley.

New models from `build/settlement/landmarks.py`:

| Model | Size | Triangles near / middle / far |
| :--- | ---: | ---: |
| `blast_furnace` | 46 x 70 m, 82 m high | 5,186 / 3,288 / 1,016 |
| `gas_holder` | 53 m across, 40 m high | 2,912 / 1,074 / 412 |
| `container_crane` | 46 x 23 m, 27 m high | 4,958 / 1,538 / 686 |
| `container_stack` | 38 x 14 m, 12 m high | 2,740 / 760 / 364 |
| `weir` | 46 x 11 m, 13 m high | 1,304 / 664 / 170 |

- They are plants, not houses: squads cannot enter them. The weir has the great strength of the cathedral, and its collapse floods nothing.
- The model of the furnace stands on the steelworks of Ruhrort, on free ground beside the first base. The furnaces that work today are north of the map. Cranes and stacks stand on the real terminal, but their positions are chosen.
- The dam of the reservoir is an earth dam. The heights of the survey already form it, with the road on top, so it needs no model. The weir stands at Heimbach.
- Water without a river from border to border, such as the lake, lies still. That includes the Rhine at the edge of Ruhrort.

## Starts and deposits

A real place is never symmetrical, so `PlaceLayoutFinder` measures instead of mirroring. It drives every way on the finished streets, around houses and over the bridges.

![Cologne with both starts in red, the deposits as dots. Large dots are contested. Orange is ferrous ore, yellow volatiles, blue silicates, green rare elements.](images/places/cologne-starts.jpg)

*Roads, water and outlines: © OpenStreetMap contributors. Heights: Geobasis NRW, dl-de/zero-2-0.*

1. **Starts** are 256 m squares of open ground beside a main road, at least half a map edge apart by road. Houses inside and within 32 m around them are left out, so that trucks can drive around the base.
2. **Deposits at home** are pairs, one per side, for ferrous ore, volatiles and silicates. Their ways differ by at most 14 %, and the search first tries 3, 6 and 10 %.
3. **Expansion sites** are three pairs. If a place has no equal pair, one site that both sides reach equally fast takes its place. If there is none either, the yards of the fields are the room to expand.
4. **[Fields](ResourceDepositsAndExtraction.md#amounts-and-fields)** lie where both sides need equally long, or in pairs with one on each side. At least one contested field and one with rare elements are required. More follow where there is room, up to the number for the size of the map. In a city up to a fifth of a lot may be covered by houses, which then go away.
   The ways to a yard differ by at most 15 %, those to its deposits by at most 25 %, because they lie around it.
5. **Level ground.** Bases and deposits become flat, because the real ground has ditches and embankments that no truck crosses. Everything else keeps its height.

A deposit prefers a spot that fits: ore at rail yards, works and stations, fuel at harbors, works and substations, sand at building sites, harbors and rail yards. Sites carry the name of what lies around them.

The finished map then passes `StrategicMapAudit`, the same check as a generated map, with two differences. The cells are 8 m instead of 16 m, because a street is narrower than 16 m, and no way may be more than 15 % longer than that of the other side. A layout that fails is dropped, and the next one follows.

| Way by truck, start 1 / start 2 | Cologne | Duisburg-Ruhrort | Rur reservoir |
| :--- | ---: | ---: | ---: |
| Ferrous ore at home | 185 / 191 m | 322 / 307 m | 152 / 152 m |
| Volatiles at home | 220 / 214 m | 233 / 227 m | 169 / 170 m |
| Silicates at home | 232 / 227 m | 372 / 365 m | 223 / 226 m |
| First contested field | 3077 / 3176 m | 1481 / 1488 m | 1548 m, its partner 1542 m |
| Second contested field | none | 2246 / 2160 m | partner of the first |
| Third contested field | none | 2844 / 2858 m | none |
| First rare field | 5170 / 4924 m | 1271 / 1113 m | 2622 / 2534 m |
| Pair of rare fields | none | 2165 / 2782 m and 2690 / 2359 m | none |
| Expansion | 649 / 663 m | 659 / 629 m | 556 / 560 m |
| Mining outpost | 677 / 685 m | 1116 / 1089 m | 635 / 675 m |
| Forward base | 1219 / 1240 m | none | 694 / 701 m |

### Choose the starts

`description.json` can name them, in whole meters on the map and at least 128 m from its edge:

```json
"starts": [[1096, 280], [3832, 3448]],
"sites": [[[1128, 792], [3624, 2984]]]
```

`starts` holds the middle of both bases, `sites` up to three pairs, that of the first start first. Without `starts` the search looks at the whole place. Cologne and Ruhrort name the two starts that the search had found, so that loading does not repeat it. Chosen starts pass the same check, and an unfair choice does not load.

### Trucks on uneven ground

The ground of a place is measured and never quite even. Maps with cells below 16 m therefore follow two rules, and all other maps stay as they are:

- A cell is closed if its steepest spot is too steep, not only its middle. Before, trucks drove onto narrow banks and stood there for good.
- When a vehicle looks ahead, the ground may differ by 1 m from a straight line. The step it really takes is still checked exactly. Before, trucks saw only a few meters ahead and crawled at 4 m/s on average instead of 6.3 m/s.

### Supply behind banks and walls

Real roads often lie in a cutting or behind a wall. The air distance then says little about the way of a truck:

- **The road that a truck reaches first.** A building connects to the road with the shortest drive, not to the one that is closest as the crow flies.
- **Short ways without a road.** Buildings of one side that are at most 500 m apart by truck supply each other directly.
- **Longer searches.** The search for a way may use four times as much memory as on maps with 16 m cells. In Ruhrort it gave up before, and the trucks stood still with their load.
- **Steep ground beside a truck.** A truck that stands at the edge of a steep cell finds its way out.

| First 27 minutes, two opponents on Hard | Deliveries before | after | Typical delivery after |
| :--- | ---: | ---: | ---: |
| Cologne | 34 / 49 | 48 / 43 | 480 m in 73 s |
| Duisburg-Ruhrort | 2 / 2 | 48 / 38 | 510 m in 83 s |
| Rur reservoir | 20 / 25 | 33 / 42 | 420 m in 85 s |

On every map, a truck that came to a halt some millimeters above or below its height can now make way again. Before, each of its steps was refused.

### Opponents between the houses

These rules hold on every map, but only narrow streets made them necessary:

- The supply truck stops 16 m from its scout, where it can already hand over supplies. When both face each other in a street, the truck makes way. Before, they waited for each other for good.
- Opponents keep the spot of an extractor and its ramp free on every deposit.
- A squad that keeps a truck from leaving its loading bay steps aside.

`dotnet run --project benchmarks/ForgeLine.Simulation.Benchmarks --configuration Release -- --place-matches assets/source/maps/cologne` plays 40 matches between opponents of the same level, every pair of commanders on both sides, and writes one line per match with the winner, the strength and the losses of both sides. Four more values pick the first match, the step, the number of matches and the longest match in ticks, for example `0 2 20 60000`.

The first four matches of 60,000 ticks (50 minutes) on Hard ended open: both sides built up equally strong (at most 9 % apart), and nobody lost anything, because nobody attacked. A full series only says something about the starts once opponents attack in time.

## Licences

[LICENCES.md](../assets/source/maps/LICENCES.md) holds the notices, and the [text of the ODbL](../assets/source/maps/ODbL-1.0.txt) lies beside the data. The credits screen names all providers, and the game package contains both files. Whoever changes a place source and passes it on must offer it under the ODbL as well.

Google Maps is not a source: its terms do not allow building a product from its content.

## Checks

`python -m unittest discover -s build/places -p "test_*.py"` compares the projection with reference values from PROJ, tests clipping and simplification, rebuilds every place from its inputs, and checks fields, sizes and licence entries. CI runs it.

`PlaceTerrainTests` loads Cologne and checks the values above, the seams between chunks, the pinned SHA-256 and that a changed file does not load. `PlaceInfrastructureTests` checks that all roads stay connected, also after any deck has fallen, and that water, blockers and bridges agree. `PlaceBuildingTests` checks coverage, free streets, overlap and classes, and lets a squad enter every new model, hold it against a tank and leave its ruin. For the landmarks it checks that no building stands inside them, that all streets around them stay open, and that three double arches stand on the railway bridge. `PlaceLayoutTests` measures the ways of both sides on every place, builds every building in both bases, lets two computer opponents set up their supply and a scout get past its supply truck in a narrow street. `PlaceMatchTests` plays on Cologne: a fallen section sends convoys and tanks over another bridge, and a saved match goes on the same. `PlacePictureTests` compares decks, piers, water, roads and the minimap with the simulation. `PlaceLandUseTests`, `PlaceSceneryTests` and `PlaceGroundCoverTests` check the table of grounds, the share without gaps, that nothing stands in a house, a street or water, the rows and hedges of a field, that trees stand in the cells that hide and slow units, and the ground in all four climates. `RoadAccessTests` checks the two rules for supply behind walls. `RealPlaceTests` compares the shipped file with its source, rejects a damaged file, checks that both sides of Ruhrort supply themselves, and saves, loads and replays every match type on every place. `PlaceChoiceTests` and `SeededSkirmishNativeTests` check the page in New Game, its preview and both languages, and that every place can be drawn with its water. `LandscapeBeltTests` checks that the ground continues with the real heights beyond the border.
