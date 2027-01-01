"""Builds the canonical source of a real place from its recorded inputs. Needs only the Python standard library.

    python build/places/build_place_source.py cologne            writes the place source
    python build/places/build_place_source.py cologne --verify   fails if the committed files differ
"""
import argparse
import gzip
import hashlib
import json
import math
import pathlib
import re
import sys
from array import array

import place_geometry as geometry

ROOT = pathlib.Path(__file__).resolve().parents[2] / "assets/source/maps"
TOLERANCE = 0.5          # meters, largest deviation of a simplified outline
SPACING = 4              # meters, the terrain lattice of the game
MINIMUM_BUILDING = 12.0  # square meters
MINIMUM_AREA = 20.0
DRIVABLE = {"motorway", "trunk", "primary", "secondary", "tertiary", "residential", "living_street", "unclassified", "service", "pedestrian", "track"}
RAILS = {"standard_gauge", "light_rail", "tram", "narrow_gauge", "subway", "unknown"}
LAND_WITHOUT_USE = {"land", "peak", "hill", "island", "islet"}
UNUSED_LAND_USE = {"protected"}


def decimeters(points):
    """Flat list of whole decimeters without repeated points."""
    result = []
    for x, z in points:
        point = [math.floor(x * 10 + 0.5), math.floor(z * 10 + 0.5)]
        if result[-2:] != point:
            result += point
    return result


class Layers:
    def __init__(self, frame):
        self.frame, self.box = frame, frame.outer()

    def local(self, points):
        return [self.frame.local(longitude / 1e7, latitude / 1e7) for longitude, latitude in points]

    def ring(self, points, clip=True):
        ring = self.local(points)
        ring = ring[:-1] if ring[0] == ring[-1] else ring
        if clip:
            ring = geometry.clip_ring(ring, self.box)
        if len(ring) < 3:
            return None
        ring = geometry.simplify_ring(ring, TOLERANCE)
        flat = decimeters(ring)
        if flat[:2] == flat[-2:]:
            flat = flat[:-2]
        points = list(zip(flat[::2], flat[1::2]))
        if len(points) < 3 or geometry.area(points) == 0:
            return None
        return flat if geometry.area(points) > 0 else [v for p in reversed(points) for v in p]

    def polygon(self, rings, minimum, clip=True):
        """Returns the outline and its holes in whole decimeters, clockwise as seen on the map."""
        outline = self.ring(rings[0], clip)
        if outline is None or square_meters(outline) < minimum:
            return None
        holes = [hole for hole in (self.ring(ring, clip) for ring in rings[1:]) if hole and square_meters(hole) >= minimum]
        return {"outline": outline, **({"holes": sorted(holes)} if holes else {})}

    def line(self, points):
        for piece in geometry.clip_line(points, self.box):
            flat = decimeters(geometry.simplify_line(piece, TOLERANCE))
            if len(flat) >= 4:
                yield flat

    def buildings(self, rows):
        low, _, high, _ = (v * 10 for v in self.box)
        for row in rows:
            if row.get("is_underground"):
                continue
            for _, rings in polygons(row):
                shape = self.polygon(rings, MINIMUM_BUILDING, clip=False)
                if shape and all(low <= v <= high for v in shape["outline"]):
                    yield compact(use=row.get("class") or row.get("subtype"), floors=row.get("num_floors"),
                                  heightMeters=row.get("height") and round(row["height"], 1), roof=row.get("roof_shape"), **shape)

    def segments(self, rows, subtype, classes):
        for row in rows:
            kind = row.get("class")
            if row["subtype"] != subtype or kind not in classes:
                continue
            for _, points in lines(row):
                for piece, facts in split(self.local(points), row):
                    if facts.pop("skip"):
                        continue
                    for line in self.line(piece):
                        yield compact(**{"class": kind}, **facts, line=line)

    def areas(self, rows, minimum, skip=()):
        for row in rows:
            kind = row.get("class") or row["subtype"]
            if kind in skip or row["subtype"] in skip or (row.get("level") or 0) < 0:
                continue
            for _, rings in polygons(row):
                shape = self.polygon(rings, minimum)
                if shape:
                    yield {"class": kind, **shape}
            for _, points in lines(row):
                for line in self.line(self.local(points)):
                    yield {"class": kind, "line": line}

    def points(self, rows, kinds):
        low, _, high, _ = self.box
        for row in rows:
            if row.get("class") not in kinds:
                continue
            for kind, point in row["geometry"]:
                if kind == "point":
                    x, z = self.local([point])[0]
                    if low <= x <= high and low <= z <= high:
                        yield {"class": row["class"], "at": decimeters([(x, z)])}


def polygons(row):
    return [part for part in row["geometry"] if part[0] == "polygon"]


def lines(row):
    return [part for part in row["geometry"] if part[0] == "line"]


def compact(**values):
    return {name: value for name, value in values.items() if value is not None}


def square_meters(flat):
    return abs(geometry.area(list(zip(flat[::2], flat[1::2])))) / 100


def split(points, row):
    """Cuts a segment where its bridge, tunnel, level, surface or width changes."""
    rules = [(name, rule) for name in ("road_flags", "rail_flags", "level_rules", "road_surface", "width_rules") for rule in row.get(name) or []]
    marks = sorted({0.0, 1.0, *(edge for _, rule in rules for edge in rule.get("between") or ())})
    lengths = [0.0]
    for a, b in zip(points, points[1:]):
        lengths.append(lengths[-1] + math.dist(a, b))
    if lengths[-1] == 0:
        return
    pieces = []
    for start, end in zip(marks, marks[1:]):
        facts = {"skip": False}
        for name, rule in rules:
            low, high = rule.get("between") or (0.0, 1.0)
            if low > start or high < end:
                continue
            if name in ("road_flags", "rail_flags"):
                facts["skip"] |= any(flag in rule["values"] for flag in ("is_tunnel", "is_indoor", "is_abandoned", "is_under_construction"))
                facts.update({"bridge": True} if "is_bridge" in rule["values"] else {}, **({"disused": True} if "is_disused" in rule["values"] else {}))
            elif name == "level_rules":
                facts.update({"level": rule["value"]} if rule["value"] else {})
            elif name == "road_surface":
                facts["surface"] = rule["value"]
            else:
                facts["widthMeters"] = round(rule["value"], 1)
        if pieces and pieces[-1][2] == facts:
            pieces[-1][1] = end
        else:
            pieces.append([start, end, facts])
    for start, end, facts in pieces:
        yield cut(points, lengths, start * lengths[-1], end * lengths[-1]), facts


def cut(points, lengths, start, end):
    result = []
    for i in range(len(points) - 1):
        a, b = lengths[i], lengths[i + 1]
        if b <= start or a >= end or a == b:
            continue
        for at in ((max(a, start),) if not result else ()) + (min(b, end),):
            t = (at - a) / (b - a)
            result.append(points[i + 1] if t == 1 else points[i] if t == 0 else tuple(p + (q - p) * t for p, q in zip(points[i], points[i + 1])))
    return result


def join(windows, side):
    """Joins neighbouring height windows into one, first side by side, then one below the other."""
    start, step, across, along = ("west", "stepX", "columns", "rows") if side == "x" else ("north", "stepY", "rows", "columns")
    direction, groups = 1 if side == "x" else -1, {}
    for window in windows:
        groups.setdefault(window["north" if side == "x" else "west"], []).append(window)
    for key in sorted(groups):
        first, *others = sorted(groups[key], key=lambda w: w[start] * direction)
        for other in others:
            gap = (other[start] - first[start]) * direction / first[step] - first[across]
            if abs(gap) > 1e-3 or first[along] != other[along] or abs(first[step] - other[step]) > 1e-12:
                raise ValueError("The height windows do not continue each other.")
            if side == "x":
                a, b = first["columns"], other["columns"]
                data = [v for j in range(first["rows"]) for v in first["meters"][j * a:j * a + a] + other["meters"][j * b:j * b + b]]
            else:
                data = first["meters"] + other["meters"]
            first = {**first, across: first[across] + other[across], "meters": data}
        yield first


def heights(frame, windows):
    """Heights on the terrain lattice, in whole centimeters above the lowest one. A 1 m model was already read on the lattice."""
    low, _, high, _ = frame.outer()
    count, coarse = (high - low) // SPACING + 1, 64
    if isinstance(windows, dict):
        samples = windows["centimeters"]
        if windows["samplesPerSide"] != count or len(samples) != count * count:
            raise ValueError("The recorded heights belong to another area.")
        base = min(samples)
        return count, base, array("H", (value - base for value in samples))
    # Latitude and longitude are practically linear over 64 m; the error stays far below a millimeter.
    corners = [[frame.geographic(low + i * coarse, low + j * coarse) for i in range((high - low) // coarse + 1)] for j in range((high - low) // coarse + 1)]
    window, *rest = join(list(join(windows, "x")), "y")
    if rest:
        raise ValueError("The height windows do not form one rectangle.")
    window = {**window, "centimeters": [math.floor(v * 100 + 0.5) for v in window["meters"]]}
    step, samples = coarse // SPACING, []
    for row in range(count):
        j, v = min(row // step, len(corners) - 2), 0
        v = (row - j * step) / step
        for column in range(count):
            i = min(column // step, len(corners) - 2)
            u = (column - i * step) / step
            a, b, c, d = corners[j][i], corners[j][i + 1], corners[j + 1][i], corners[j + 1][i + 1]
            latitude, longitude = (p + (q - p) * u + (r + (s - r) * u - p - (q - p) * u) * v for p, q, r, s in zip(a, b, c, d))
            samples.append(sample(window, latitude, longitude))
    base = math.floor(min(samples))
    return count, base, array("H", (math.floor(value - base + 0.5) for value in samples))


def sample(window, latitude, longitude):
    x, y = (longitude - window["west"]) / window["stepX"], (window["north"] - latitude) / window["stepY"]
    i, j, data, width = int(x), int(y), window["centimeters"], window["columns"]
    if not (0 <= x < width - 1 and 0 <= y < window["rows"] - 1):
        raise ValueError(f"No height for {latitude}, {longitude}.")
    x, y = x - i, y - j
    a, b, c, d = data[j * width + i], data[j * width + i + 1], data[(j + 1) * width + i], data[(j + 1) * width + i + 1]
    upper, lower = a + (b - a) * x, c + (d - c) * x
    return upper + (lower - upper) * y


def encode(features):
    """One feature per line, sorted, so that a changed place gives a readable difference."""
    rows = sorted(json.dumps(feature, sort_keys=True, separators=(",", ":"), ensure_ascii=True) for feature in features)
    return ("[\n" + ",\n".join(rows) + "\n]\n").encode()


def pins(description):
    """Starts and expansion sites that the author chose, in meters on the map. Both are optional."""
    edge, starts, sites = description["edgeMeters"], description.get("starts", []), description.get("sites", [])
    if len(starts) not in (0, 2) or len(sites) > 3 or any(len(pair) != 2 for pair in sites) or sites and not starts:
        raise ValueError("A place pins two starts and up to three pairs of sites, or nothing.")
    for point in [*starts, *(point for pair in sites for point in pair)]:
        if len(point) != 2 or not all(isinstance(value, int) and 128 <= value <= edge - 128 for value in point):
            raise ValueError("Pinned starts and sites are whole meters, at least 128 m from the edge of the map.")
    return {name: value for name, value in (("starts", starts), ("sites", sites)) if value}


def landmarks(description):
    """Models that stand for famous buildings: the middle in meters on the map, and how far the long side turns from +X towards +Z."""
    result = description.get("landmarks", [])
    for item in result:
        numbers = [*item.get("at", []), item.get("degrees", 0)]
        if not re.fullmatch("[a-z][a-z0-9_]*", item.get("model", "")) or set(item) - {"model", "at", "degrees"} or len(numbers) != 3 or \
                any(isinstance(value, bool) or not isinstance(value, (int, float)) for value in numbers) or \
                not all(0 < value < description["edgeMeters"] for value in item["at"]) or not -360 <= numbers[2] <= 360:
            raise ValueError("A landmark has the name of a model, a place on the map and an angle from -360 to 360 degrees.")
    return {"landmarks": result} if result else {}


def build(folder):
    """Returns the files of a place source as a dictionary from name to bytes."""
    description = json.loads((folder / "description.json").read_text(encoding="utf-8"))
    percent = description.get("heightPercent", 100)
    if not isinstance(percent, int) or not 100 <= percent <= 200:
        raise ValueError("heightPercent is a whole number from 100 to 200.")
    pinned = {**pins(description), **landmarks(description)}
    record = json.loads((folder / "inputs/record.json").read_text(encoding="utf-8"))
    frame, rows = geometry.Frame(description), {}
    for entry in record:
        data = (folder / f"inputs/{entry['layer']}.json.gz").read_bytes()
        if hashlib.sha256(data).hexdigest() != entry["sha256"]:
            raise ValueError(f"inputs/{entry['layer']}.json.gz differs from the record.")
        rows[entry["layer"]] = json.loads(gzip.decompress(data))
    layers = Layers(frame)
    structures = {"bridge", "dam", "pier", "quay", "breakwater", "fence", "wall", "city_wall", "retaining_wall", "hedge", "platform", "parking", "substation", "power_line"}
    found = {
        "buildings.json": layers.buildings(rows["buildings"]),
        "roads.json": layers.segments(rows["segments"], "road", DRIVABLE),
        "rails.json": layers.segments(rows["segments"], "rail", RAILS),
        "water.json": layers.areas(rows["water"], MINIMUM_AREA, {"swimming_pool", "waterfall"}),
        "landuse.json": layers.areas(rows["landuse"] + rows["land"], MINIMUM_AREA, LAND_WITHOUT_USE | UNUSED_LAND_USE),
        "structures.json": layers.areas([row for row in rows["infrastructure"] if row["class"] in structures], 0.0),
        "objects.json": [*layers.points(rows["land"], {"tree"}), *layers.points(rows["infrastructure"], {"street_lamp", "bench", "fountain", "crane", "power_tower", "communication_tower"})],
    }
    files, summary = {}, {}
    for name, features in found.items():
        features = list(features)
        files[name] = encode(features)
        summary[name] = {"count": len(features), "sha256": hashlib.sha256(files[name]).hexdigest()}
    count, base, samples = heights(frame, rows["heights"])
    if sys.byteorder == "big":
        samples.byteswap()
    files["heights.bin"] = samples.tobytes()
    summary["heights.bin"] = {"count": len(samples), "sha256": hashlib.sha256(files["heights.bin"]).hexdigest()}
    place = {
        "schemaVersion": 1,
        **{name: description[name] for name in ("id", "name", "country", "edgeMeters", "marginMeters")},
        "projection": {"system": f"WGS84 / UTM zone {frame.zone}", "eastMeters": round(frame.east, 3), "northMeters": round(frame.north, 3),
                       "rotationDegrees": description.get("rotationDegrees", 0)},
        "units": "decimeters, x to the right, z down from the upper left corner of the map; pairs in one list",
        "heights": {"spacingMeters": SPACING, "samplesPerSide": count, "firstSampleMeters": -frame.margin, "baseCentimeters": base, "percent": percent,
                    "format": "unsigned 16-bit little-endian centimeters above the base, row by row"},
        # Railway bridges carry vehicles only if the description says so.
        "railwayBridgesCarryVehicles": description.get("railwayBridgesCarryVehicles") is True,
        **pinned,
        "files": summary,
        "sources": record,
    }
    files["place.json"] = (json.dumps(place, indent=2, ensure_ascii=False) + "\n").encode()
    return files


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("place")
    parser.add_argument("--verify", action="store_true")
    arguments = parser.parse_args()
    folder, different = ROOT / arguments.place, []
    for name, data in build(folder).items():
        path = folder / name
        if arguments.verify:
            if not path.exists() or path.read_bytes() != data:
                different.append(name)
        else:
            path.write_bytes(data)
            print(f"{name:<18}{len(data):>10,} bytes")
    if different:
        print("Differs from its recorded inputs: " + ", ".join(different), file=sys.stderr)
    return 1 if different else 0


if __name__ == "__main__":
    sys.exit(main())
