import json
import math
import pathlib
import re
import struct
import sys
import tempfile
import unittest

sys.path.insert(0, str(pathlib.Path(__file__).parent))
import build_place_source as builder  # noqa: E402
import place_geometry as geometry  # noqa: E402

PLACES = sorted(path.parent for path in builder.ROOT.glob("*/description.json"))
FRAME = {"center": [50.94, 6.964], "edgeMeters": 4096, "marginMeters": 512, "rotationDegrees": 0}


class Projection(unittest.TestCase):
    # Reference values from PROJ 9.
    KNOWN = ((32, 50.94129, 6.95817, 356551.097, 5645281.277), (32, 50.6, 6.4, 316007.088, 5608571.819),
             (33, 52.516272, 13.377722, 389919.255, 5819698.771), (31, 48.85837, 2.294481, 448250.577, 5411951.588),
             (56, -33.856784, 151.215297, 334900.261, -3747709.478))

    def test_known_places(self):
        for zone, latitude, longitude, east, north in self.KNOWN:
            found = geometry.to_utm(latitude, longitude, zone)
            self.assertAlmostEqual(found[0], east, delta=0.002)
            self.assertAlmostEqual(found[1], north, delta=0.002)

    def test_there_and_back(self):
        for zone, latitude, longitude, _, _ in self.KNOWN:
            back = geometry.to_geographic(*geometry.to_utm(latitude, longitude, zone), zone)
            self.assertAlmostEqual(back[0], latitude, delta=2e-8)  # two millimeters
            self.assertAlmostEqual(back[1], longitude, delta=2e-8)

    def test_map_axes(self):
        frame = geometry.Frame(FRAME)
        x, z = frame.local(6.964, 50.94)
        self.assertAlmostEqual(x, 2048, places=6)
        self.assertAlmostEqual(z, 2048, places=6)
        self.assertLess(frame.local(6.964, 50.95)[1], z, "North is up, so z shrinks.")
        self.assertGreater(frame.local(6.97, 50.94)[0], x)

    def test_rotation_turns_east_up_and_keeps_distances(self):
        frame = geometry.Frame({**FRAME, "rotationDegrees": 90})
        x, z = frame.local(*reversed(geometry.to_geographic(frame.east + 100, frame.north, 32)))
        self.assertAlmostEqual(x, 2048, delta=0.002)
        self.assertAlmostEqual(z, 1948, delta=0.002)
        for point in ((0, 0), (300, 4000)):
            back = frame.local(*reversed(frame.geographic(*point)))
            self.assertAlmostEqual(math.dist(back, point), 0, delta=0.002)

    def test_only_whole_chunks(self):
        with self.assertRaises(ValueError):
            geometry.Frame({**FRAME, "edgeMeters": 4000})


class Shapes(unittest.TestCase):
    BOX = (0, 0, 10, 10)

    def test_ring_is_cut_at_the_edge(self):
        ring = geometry.clip_ring([(-5, 2), (5, 2), (5, 8), (-5, 8)], self.BOX)
        self.assertEqual(abs(geometry.area(ring)), 30)
        self.assertTrue(all(0 <= x <= 10 for x, _ in ring))
        self.assertEqual(geometry.clip_ring([(20, 20), (30, 20), (30, 30)], self.BOX), [])

    def test_line_leaves_and_returns(self):
        pieces = geometry.clip_line([(-5, 5), (5, 5), (5, 15), (8, 15), (8, 5)], self.BOX)
        self.assertEqual(pieces, [[(0, 5), (5, 5), (5, 10)], [(8, 10), (8, 5)]])
        self.assertEqual(geometry.clip_line([(-5, -5), (-5, 20)], self.BOX), [])

    def test_simplification_stays_within_half_a_meter(self):
        curve = [(i / 4, 20 * math.sin(i / 40)) for i in range(400)]
        short = geometry.simplify_line(curve, 0.5)
        self.assertLess(len(short), 40)
        for point in curve:
            self.assertLessEqual(min(distance(point, a, b) for a, b in zip(short, short[1:])), 0.5 + 1e-9)

    def test_outline_does_not_depend_on_its_first_point(self):
        ring = [(0, 0), (5, 0.1), (10, 0), (10, 10), (5, 10.2), (0, 10)]
        self.assertEqual({tuple(geometry.simplify_ring(ring[i:] + ring[:i], 0.5)) for i in range(6)}, {((0, 0), (10, 0), (10, 10), (0, 10))})

    def test_well_known_binary(self):
        point = struct.pack("<BIdd", 1, 1, 6.5, 50.5)
        line = struct.pack("<BII4d", 1, 2, 2, 1, 2, 3, 4)
        self.assertEqual(geometry.read_wkb(struct.pack("<BII", 1, 7, 2) + point + line), [("point", (6.5, 50.5)), ("line", [(1, 2), (3, 4)])])


class Import(unittest.TestCase):
    def test_bridge_is_cut_out_and_tunnel_is_dropped(self):
        row = {"road_flags": [{"values": ["is_bridge"], "between": [0.25, 0.5]}, {"values": ["is_tunnel"], "between": [0.75, 1.0]}]}
        pieces = [(line, facts) for line, facts in builder.split([(0, 0), (100, 0)], row)]
        self.assertEqual([(line[0][0], line[-1][0], facts.get("bridge", False), facts["skip"]) for line, facts in pieces],
                         [(0, 25, False, False), (25, 50, True, False), (50, 75, False, False), (75, 100, False, True)])

    def test_neighbouring_height_windows_become_one(self):
        def window(west, north, columns, rows, first):
            return {"west": west, "north": north, "stepX": 1, "stepY": 1, "columns": columns, "rows": rows, "meters": [first + i for i in range(columns * rows)]}
        parts = [window(2, 9, 1, 2, 20), window(0, 9, 2, 2, 0), window(0, 7, 3, 1, 50)]
        joined, = builder.join(list(builder.join(parts, "x")), "y")
        self.assertEqual((joined["columns"], joined["rows"], joined["meters"]), (3, 3, [0, 1, 20, 2, 3, 21, 50, 51, 52]))
        with self.assertRaises(ValueError):
            list(builder.join([window(0, 9, 2, 2, 0), window(5, 9, 2, 2, 0)], "x"))

    def test_heights_on_the_lattice_are_taken_as_they_are(self):
        frame = geometry.Frame({**FRAME, "edgeMeters": 256, "marginMeters": 0})
        heights = [4000 + i % 7 for i in range(65 * 65)]
        count, base, samples = builder.heights(frame, {"samplesPerSide": 65, "centimeters": heights})
        self.assertEqual((count, base, list(samples)), (65, 4000, [i % 7 for i in range(65 * 65)]))
        with self.assertRaisesRegex(ValueError, "another area"):
            builder.heights(frame, {"samplesPerSide": 64, "centimeters": heights})


class PlaceSources(unittest.TestCase):
    def test_there_is_a_place(self):
        self.assertTrue(PLACES)

    def test_files_follow_from_the_recorded_inputs(self):
        for folder in PLACES:
            for name, data in builder.build(folder).items():
                self.assertEqual((folder / name).read_bytes(), data, f"{folder.name}/{name}: run build_place_source.py")

    def test_changed_input_is_refused(self):
        with tempfile.TemporaryDirectory() as target:
            target = pathlib.Path(target)
            (target / "inputs").mkdir()
            (target / "description.json").write_text(json.dumps({**FRAME, "id": "x", "name": {}, "country": "DE"}), encoding="utf-8")
            (target / "inputs/water.json.gz").write_bytes(b"other")
            (target / "inputs/record.json").write_text('[{"layer": "water", "sha256": "0"}]', encoding="utf-8")
            with self.assertRaisesRegex(ValueError, "differs from the record"):
                builder.build(target)

    def test_heights_stretch_only_within_limits(self):
        for percent in (99, 201, 1.5, "150"):
            with tempfile.TemporaryDirectory() as target:
                target = pathlib.Path(target)
                (target / "description.json").write_text(json.dumps({**FRAME, "heightPercent": percent}), encoding="utf-8")
                with self.assertRaisesRegex(ValueError, "heightPercent"):
                    builder.build(target)

    def test_pins_are_complete_and_on_the_map(self):
        frame = {**FRAME, "edgeMeters": 4096}
        good = {"starts": [[1096, 280], [3832, 3448]], "sites": [[[900, 900], [3000, 3000]]]}
        self.assertEqual({}, builder.pins(frame))
        self.assertEqual(good, builder.pins({**frame, **good}))
        for bad in ({"starts": [[1096, 280]]}, {"sites": good["sites"]}, {**good, "sites": [[[900, 900]]]}, {"starts": [[1096, 280], [3832, 4000]]}, {"starts": [[1096.5, 280], [3832, 3448]]}):
            with self.assertRaises(ValueError):
                builder.pins({**frame, **bad})

    def test_landmarks_name_a_model_a_place_and_an_angle(self):
        frame, good = {**FRAME, "edgeMeters": 4096}, {"model": "fair_tower", "at": [2478, 1564.6], "degrees": 8}
        self.assertEqual({}, builder.landmarks(frame))
        self.assertEqual({"landmarks": [good]}, builder.landmarks({**frame, "landmarks": [good]}))
        for bad in ({"model": "Fair tower"}, {"at": [2478]}, {"at": [2478, 4096]}, {"degrees": "8"}, {"degrees": 400}, {"height": 85}):
            with self.assertRaises(ValueError):
                builder.landmarks({**frame, "landmarks": [{**good, **bad}]})

    def test_schema_size_and_licences(self):
        allowed = {"buildings.json": {"use", "floors", "heightMeters", "roof", "outline", "holes"},
                   "roads.json": {"class", "surface", "widthMeters", "bridge", "level", "disused", "line"},
                   "rails.json": {"class", "surface", "widthMeters", "bridge", "level", "disused", "line"},
                   "water.json": {"class", "outline", "holes", "line"}, "landuse.json": {"class", "outline", "holes", "line"},
                   "structures.json": {"class", "outline", "holes", "line"}, "objects.json": {"class", "at"}}
        for folder in PLACES:
            place = json.loads((folder / "place.json").read_text(encoding="utf-8"))
            self.assertLess(sum(path.stat().st_size for path in folder.rglob("*") if path.is_file()), 20_000_000)
            low, high = -place["marginMeters"] * 10, (place["edgeMeters"] + place["marginMeters"]) * 10
            for name, fields in allowed.items():
                features = json.loads((folder / name).read_text(encoding="utf-8"))
                self.assertEqual(len(features), place["files"][name]["count"])
                for feature in features:
                    # Only known fields and plain class words: no names, addresses or house numbers.
                    self.assertLessEqual(set(feature), fields)
                    for value in feature.values():
                        if isinstance(value, str):
                            self.assertRegex(value, r"^[a-z_]+$")
                    for flat in (feature.get("outline"), feature.get("line"), feature.get("at")):
                        self.assertTrue(flat is None or low <= min(flat) and max(flat) <= high)
            side = place["heights"]["samplesPerSide"]
            self.assertEqual((folder / "heights.bin").stat().st_size, side * side * 2)
            for source in place["sources"]:
                self.assertTrue(all(source[key] for key in ("provider", "licence", "address", "release", "retrieved")))
                self.assertTrue(re.fullmatch("[0-9a-f]{64}", source["sha256"]))
        self.assertIn("Open Database License", (builder.ROOT / "ODbL-1.0.txt").read_text(encoding="utf-8"))


def distance(point, a, b):
    dx, dz = b[0] - a[0], b[1] - a[1]
    t = min(1, max(0, ((point[0] - a[0]) * dx + (point[1] - a[1]) * dz) / (dx * dx + dz * dz)))
    return math.dist(point, (a[0] + t * dx, a[1] + t * dz))


if __name__ == "__main__":
    unittest.main()
