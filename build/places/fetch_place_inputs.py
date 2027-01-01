"""Downloads the open data of a place into a directory of raw inputs. The only step that needs the network.

    python build/places/fetch_place_inputs.py cologne

Vector data comes from an Overture Maps release, restricted to values whose source is OpenStreetMap.
Names and addresses are never read. Heights come from the source that the description names:

- "nrw-dgm1-<year>": bare ground of North Rhine-Westphalia, one height every meter. An area whose tiles were surveyed in
  several years names them all: "nrw-dgm1-2021-2022".
- "copernicus": the whole world, one height every 30 m, with roofs and treetops.

    python build/places/fetch_place_inputs.py cologne --only-heights --tiles folder

keeps the other inputs and reads tiles that were downloaded before.
"""
import argparse
import datetime
import gzip
import hashlib
import io
import json
import pathlib
import re
import urllib.error
import urllib.parse
import urllib.request
from concurrent.futures import ThreadPoolExecutor

import numpy
import pyarrow
import pyarrow.parquet
import tifffile

import build_place_source as builder
import place_geometry as geometry

ROOT = pathlib.Path(__file__).resolve().parents[2] / "assets/source/maps"
OVERTURE = "https://overturemaps-us-west-2.s3.amazonaws.com/"
COPERNICUS = "https://copernicus-dem-30m.s3.amazonaws.com/"
NRW = "https://www.opengeodata.nrw.de/produkte/geobasis/hm/dgm1_tiff/dgm1_tiff/"
LAYERS = {
    "buildings": ("theme=buildings/type=building", ("subtype", "class", "height", "num_floors", "roof_shape", "is_underground")),
    "segments": ("theme=transportation/type=segment", ("subtype", "class", "subclass", "road_flags", "rail_flags", "level_rules", "width_rules", "road_surface")),
    "water": ("theme=base/type=water", ("subtype", "class", "level")),
    "landuse": ("theme=base/type=land_use", ("subtype", "class")),
    "land": ("theme=base/type=land", ("subtype", "class")),
    "infrastructure": ("theme=base/type=infrastructure", ("subtype", "class", "level")),
}
# Infrastructure holds much that no battlefield needs, such as post boxes and hydrants.
INFRASTRUCTURE = {"bridge", "dam", "pier", "quay", "breakwater", "fence", "wall", "city_wall", "retaining_wall", "hedge", "street_lamp",
                  "bench", "parking", "platform", "fountain", "substation", "power_line", "power_tower", "communication_tower", "crane"}


class RemoteFile(io.RawIOBase):
    """Seekable reads of a public object through HTTP ranges."""

    def __init__(self, url, size):
        self.url, self.length, self.position = url, size, 0

    def readable(self):
        return True

    def seekable(self):
        return True

    def tell(self):
        return self.position

    def seek(self, offset, whence=0):
        self.position = offset + (0, self.position, self.length)[whence]
        return self.position

    def readinto(self, buffer):
        end = min(self.length, self.position + len(buffer))
        if end <= self.position:
            return 0
        data = get(self.url, (self.position, end - 1))
        buffer[:len(data)] = data
        self.position += len(data)
        return len(data)


def get(url, span=None):
    request = urllib.request.Request(url, headers={"Range": f"bytes={span[0]}-{span[1]}"} if span else {})
    for attempt in range(5):
        try:
            with urllib.request.urlopen(request, timeout=60) as response:
                data = response.read()
            if span and len(data) != span[1] - span[0] + 1:
                raise OSError("Short read.")
            return data
        except OSError:
            if attempt == 4:
                raise


def objects(prefix):
    listing = get(f"{OVERTURE}?list-type=2&prefix={urllib.parse.quote(prefix)}").decode()
    if "<IsTruncated>true" in listing:
        raise RuntimeError(f"{prefix} has more than 1,000 files.")
    return [(key, int(size)) for key, size in re.findall(r"<Key>([^<]+)</Key>.*?<Size>(\d+)</Size>", listing) if key.endswith(".parquet")]


def matching_rows(key, size, columns, bounds):
    west, south, east, north = bounds
    file = pyarrow.parquet.ParquetFile(io.BufferedReader(RemoteFile(OVERTURE + key, size), 1 << 20), pre_buffer=False)
    names = {file.schema.column(i).path: i for i in range(len(file.schema))}
    groups = []
    for index in range(file.num_row_groups):
        group = file.metadata.row_group(index)
        low = {side: group.column(names[f"bbox.{side}"]).statistics for side in ("xmin", "ymin", "xmax", "ymax")}
        if low["xmin"].min <= east and low["xmax"].max >= west and low["ymin"].min <= north and low["ymax"].max >= south:
            groups.append(index)
    rows = []
    present = [name for name in columns if name in file.schema_arrow.names]
    for index in groups:
        table = file.read_row_group(index, columns=["id", "bbox", "geometry", "sources", *present])
        box = table["bbox"].combine_chunks()
        keep = (numpy.asarray(box.field("xmin")) <= east) & (numpy.asarray(box.field("xmax")) >= west) \
            & (numpy.asarray(box.field("ymin")) <= north) & (numpy.asarray(box.field("ymax")) >= south)
        rows += table.filter(pyarrow.array(keep)).drop_columns(["bbox"]).to_pylist()
    return rows


def openstreetmap_only(row):
    """Drops features and single values that another provider contributed."""
    sources = row.pop("sources") or []
    whole = [source for source in sources if not source.get("property")]
    if not whole or any(source["dataset"] != "OpenStreetMap" for source in whole):
        return None
    for source in sources:
        name = (source.get("property") or "").removeprefix("/properties/").strip("/").split("/")[0]
        if name and source["dataset"] != "OpenStreetMap":
            if name == "geometry":
                return None
            row.pop(name, None)
    row["geometry"] = [[kind, quantize(points)] for kind, points in geometry.read_wkb(row["geometry"])]
    return {name: value for name, value in row.items() if value is not None and name != "id"}


def quantize(points):
    """OpenStreetMap stores coordinates in steps of 0.0000001 degrees, so whole numbers lose nothing."""
    return [quantize(p) for p in points] if isinstance(points, list) else [round(points[0] * 1e7), round(points[1] * 1e7)]


def write(path, value):
    data = json.dumps(value, sort_keys=True, separators=(",", ":"), ensure_ascii=True).encode()
    path.write_bytes(gzip.compress(data, 9, mtime=0))
    return hashlib.sha256(path.read_bytes()).hexdigest()


def ground_tile(name, years, tiles):
    """One tile from the first of these years that has it."""
    for year in years:
        file = f"{name}_{year}.tif"
        try:
            return file, (tiles / file).read_bytes() if tiles else get(NRW + file)
        except (FileNotFoundError, urllib.error.HTTPError) as missing:
            if year == years[-1] or getattr(missing, "code", 404) != 404:
                raise


def ground_heights(frame, years, tiles, target):
    """Takes the median of the 16 nearest 1 m samples at every lattice point, so single walls and gaps do not count."""
    low, _, high, _ = frame.outer()
    steps = numpy.arange(low, high + 1, builder.SPACING)
    x, up = steps[None, :] - frame.edge / 2, frame.edge / 2 - steps[:, None]
    # Sample centers lie half a meter inside their cells. ETRS89 and WGS84 differ by less than a meter here.
    column = numpy.floor(frame.east + x * frame.cos + up * frame.sin - .5).astype(int)
    row = numpy.floor(frame.north - x * frame.sin + up * frame.cos - .5).astype(int)
    near = numpy.stack([numpy.zeros_like(column)] * 16)
    used, columns, rows = [], [column + i for i in range(-1, 3)], [row + j for j in range(-1, 3)]
    for north in range((row.min() - 1) // 1000, (row.max() + 2) // 1000 + 1):
        for east in range((column.min() - 1) // 1000, (column.max() + 2) // 1000 + 1):
            name, data = ground_tile(f"dgm1_{frame.zone}_{east}_{north}_1_nw", years, tiles)
            used.append({"address": NRW + name, "sha256": hashlib.sha256(data).hexdigest()})
            with tifffile.TiffFile(io.BytesIO(data)) as tiff:
                page = tiff.pages[0]
                corner = page.tags["ModelTiepointTag"].value[3:5]
                samples = page.asarray()
            if samples.shape != (1000, 1000) or corner != (east * 1000, north * 1000 + 1000) or samples.min() < -500:
                raise ValueError(f"{name} is not a complete tile of 1 km.")
            samples = numpy.floor(samples[::-1].astype(float) * 100 + .5).astype(int)
            for index in range(16):
                c, r = columns[index % 4] - east * 1000, rows[index // 4] - north * 1000
                inside = (c >= 0) & (c < 1000) & (r >= 0) & (r < 1000)
                near[index][inside] = samples[r[inside], c[inside]]
    near.sort(axis=0)
    middle = (near[7] + near[8] + 1) // 2
    return write(target, {"samplesPerSide": len(steps), "centimeters": middle.ravel().tolist()}), used


def heights(bounds, target):
    """Cuts the window of the area out of every 1-degree tile it touches."""
    west, south, east, north = bounds
    windows, used = [], []
    for latitude in range(int(numpy.floor(south)), int(numpy.floor(north)) + 1):
        for longitude in range(int(numpy.floor(west)), int(numpy.floor(east)) + 1):
            name = f"Copernicus_DSM_COG_10_{'N' if latitude >= 0 else 'S'}{abs(latitude):02}_00_{'E' if longitude >= 0 else 'W'}{abs(longitude):03}_00_DEM"
            data = get(f"{COPERNICUS}{name}/{name}.tif")
            used.append({"address": f"{COPERNICUS}{name}/{name}.tif", "sha256": hashlib.sha256(data).hexdigest()})
            with tifffile.TiffFile(io.BytesIO(data)) as tiff:
                page = tiff.pages[0]
                step_x, step_y = page.tags["ModelPixelScaleTag"].value[:2]
                left, top = page.tags["ModelTiepointTag"].value[3:5]
                samples = page.asarray()
            column = max(0, int((west - left) / step_x) - 2), min(samples.shape[1], int((east - left) / step_x) + 3)
            row = max(0, int((top - north) / step_y) - 2), min(samples.shape[0], int((top - south) / step_y) + 3)
            window = samples[row[0]:row[1], column[0]:column[1]]
            windows.append({"west": left + (column[0] + .5) * step_x, "north": top - (row[0] + .5) * step_y, "stepX": step_x, "stepY": step_y,
                            "columns": window.shape[1], "rows": window.shape[0], "meters": [round(float(v), 3) for v in window.ravel()]})
    return write(target, windows), used


def vectors(release, bounds, inputs, today, workers):
    record = []
    with ThreadPoolExecutor(workers) as pool:
        for layer, (prefix, columns) in LAYERS.items():
            files = objects(f"release/{release}/{prefix}/")
            parts = pool.map(lambda entry: matching_rows(*entry, columns, bounds), files)
            rows = [row for part in parts for row in map(openstreetmap_only, part) if row]
            if layer == "infrastructure":
                rows = [row for row in rows if row["class"] in INFRASTRUCTURE]
            rows.sort(key=lambda row: json.dumps(row, sort_keys=True))
            digest = write(inputs / f"{layer}.json.gz", rows)
            record.append({"layer": layer, "provider": "OpenStreetMap contributors, through Overture Maps", "licence": "ODbL-1.0",
                           "address": f"{OVERTURE}release/{release}/{prefix}/", "release": release, "retrieved": today, "sha256": digest})
            print(layer, len(rows), "features")
    return record


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("place")
    parser.add_argument("--workers", type=int, default=24)
    parser.add_argument("--only-heights", action="store_true", help="keep the recorded vector data")
    parser.add_argument("--tiles", type=pathlib.Path, help="folder with downloaded 1 m tiles, instead of the network")
    arguments = parser.parse_args()
    folder = ROOT / arguments.place
    description = json.loads((folder / "description.json").read_text(encoding="utf-8"))
    frame = geometry.Frame(description)
    inputs, today = folder / "inputs", datetime.date.today().isoformat()
    inputs.mkdir(exist_ok=True)
    if arguments.only_heights:
        record = [entry for entry in json.loads((inputs / "record.json").read_text(encoding="utf-8")) if entry["layer"] != "heights"]
    else:
        record = vectors(description["overtureRelease"], frame.geographic_bounds(), inputs, today, arguments.workers)
    source, target = description.get("heights", "copernicus"), inputs / "heights.json.gz"
    if source.startswith("nrw-dgm1-"):
        year = source.removeprefix("nrw-dgm1-")
        digest, tiles = ground_heights(frame, year.split("-"), arguments.tiles, target)
        about = {"provider": "Geobasis NRW, DGM1", "licence": "Data licence Germany - Zero 2.0", "address": NRW, "release": year}
    elif source == "copernicus":
        digest, tiles = heights(frame.geographic_bounds(), target)
        about = {"provider": "Copernicus DEM GLO-30", "licence": "Copernicus DEM licence, see LICENCES.md", "address": COPERNICUS, "release": "2021"}
    else:
        raise ValueError(f"Unknown source of heights: {source}")
    record.append({"layer": "heights", **about, "retrieved": today, "sha256": digest, "tiles": tiles})
    (inputs / "record.json").write_text(json.dumps(record, indent=2) + "\n", encoding="utf-8", newline="\n")


if __name__ == "__main__":
    main()
