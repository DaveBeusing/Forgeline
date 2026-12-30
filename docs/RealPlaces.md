# Maps of real places

[Documentation](README.md) · [Complete catalog](DocumentationIndex.md)

A real place becomes a reproducible source for a battlefield. This page covers the import. Terrain, roads, buildings and the finished map follow in their own steps; no map of the game uses a place source yet.

![Imported layers of Cologne. The red frame is the map, the area around it is the margin.](images/places/cologne-layers.jpg)

*© OpenStreetMap contributors, heights produced using Copernicus WorldDEM-30.*

## Import a place

```powershell
python -m pip install -r build/places/requirements.txt
python build/places/fetch_place_inputs.py cologne
python build/places/build_place_source.py cologne
python build/places/draw_place.py cologne overview.png
```

1. Write `assets/source/maps/<place>/description.json`: name, center in WGS84 as latitude and longitude, edge length and margin in meters, rotation in degrees clockwise, and the Overture release. Edge and margin are whole chunks of 256 m.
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

Cologne uses the Copernicus model with one height every 30 m. It contains roofs and treetops, so dense quarters lie too high and the banks of the Rhine are blurred. The 1 m model of North Rhine-Westphalia shows the bare ground and is meant to replace it. Only the heights input changes then.

## Licences

[LICENCES.md](../assets/source/maps/LICENCES.md) holds the notices, and the [text of the ODbL](../assets/source/maps/ODbL-1.0.txt) lies beside the data. The credits screen names all providers, and the game package contains both files. Whoever changes a place source and passes it on must offer it under the ODbL as well.

Google Maps is not a source: its terms do not allow building a product from its content.

## Checks

`python -m unittest discover -s build/places -p "test_*.py"` compares the projection with reference values from PROJ, tests clipping and simplification, rebuilds every place from its inputs, and checks fields, sizes and licence entries. CI runs it.
