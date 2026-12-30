# Maps of real places

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

A real place becomes a reproducible source for a battlefield. This page covers the import. Terrain, roads, buildings and the finished map follow in their own steps; no map of the game uses a place source yet.

![Imported layers of Cologne. The red frame is the map, the area around it is the margin.](images/places/cologne-layers.jpg)

*© OpenStreetMap contributors, heights: Geobasis NRW, dl-de/zero-2-0.*

## Import a place

```powershell
python -m pip install -r build/places/requirements.txt
python build/places/fetch_place_inputs.py cologne
python build/places/build_place_source.py cologne
python build/places/draw_place.py cologne overview.png
```

1. Write `assets/source/maps/<place>/description.json`: name, center in WGS84 as latitude and longitude, edge length and margin in meters, rotation in degrees clockwise, the Overture release and the source of the heights. Edge and margin are whole chunks of 256 m.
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

## Licences

[LICENCES.md](../assets/source/maps/LICENCES.md) holds the notices, and the [text of the ODbL](../assets/source/maps/ODbL-1.0.txt) lies beside the data. The credits screen names all providers, and the game package contains both files. Whoever changes a place source and passes it on must offer it under the ODbL as well.

Google Maps is not a source: its terms do not allow building a product from its content.

## Checks

`python -m unittest discover -s build/places -p "test_*.py"` compares the projection with reference values from PROJ, tests clipping and simplification, rebuilds every place from its inputs, and checks fields, sizes and licence entries. CI runs it.
