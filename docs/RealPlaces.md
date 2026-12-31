# Maps of real places

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

A real place becomes a reproducible source for a battlefield. This page covers the import and the ground. Roads, water, buildings and the finished map follow in their own steps; no map of the game uses a place source yet.

![Imported layers of Cologne. The red frame is the map, the area around it is the margin.](images/places/cologne-layers.jpg)

*© OpenStreetMap contributors, heights: Geobasis NRW, dl-de/zero-2-0.*

## Import a place

```powershell
python -m pip install -r build/places/requirements.txt
python build/places/fetch_place_inputs.py cologne
python build/places/build_place_source.py cologne
python build/places/draw_place.py cologne overview.png
```

1. Write `assets/source/maps/<place>/description.json`: name, center in WGS84 as latitude and longitude, edge length and margin in meters, rotation in degrees clockwise, if wanted the stretch of the heights (`heightPercent`, 100 to 200), the Overture release and the source of the heights. Edge and margin are whole chunks of 256 m.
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
| `nrw-dgm1-<year>` | North Rhine-Westphalia, one height every meter, bare ground without buildings, trees and bridges |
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
2. **Stretch.** `heightPercent` stretches the heights around their middle. Cologne stays at 100: embankments and the hill in the west already read well from the camera, and at 150 their sides turn into rock.
3. **Level start areas.** Each area of the recipe becomes flat and passes into the surroundings over 96 m.
4. **Lower the beds.** The survey knows only the surface of the water. The bed lies 5 m below it for rivers, 3 m for lakes, basins and canals, 1.5 m for ponds and other small waters, and 0.6 m for streams that are only a line. The banks slope down. `Waters` returns the level of each area.
5. **Level roads and railways.** They are smoothed until no step between two samples is higher than 0.64 m, which is 16 % along an axis. Bridges are left out, the ground below them stays. Where a road touches a bank, the road wins.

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

## Licences

[LICENCES.md](../assets/source/maps/LICENCES.md) holds the notices, and the [text of the ODbL](../assets/source/maps/ODbL-1.0.txt) lies beside the data. The credits screen names all providers, and the game package contains both files. Whoever changes a place source and passes it on must offer it under the ODbL as well.

Google Maps is not a source: its terms do not allow building a product from its content.

## Checks

`python -m unittest discover -s build/places -p "test_*.py"` compares the projection with reference values from PROJ, tests clipping and simplification, rebuilds every place from its inputs, and checks fields, sizes and licence entries. CI runs it.

`PlaceTerrainTests` loads Cologne and checks the values above, the seams between chunks, the pinned SHA-256 and that a changed file does not load. `LandscapeBeltTests` checks that the ground continues with the real heights beyond the border.
