"""Author the military map symbols: frames that show the side, and signs that show the type (Python + Pillow).

    python build/Author-MapSymbols.py [--preview table.png]

Shapes follow the public idea of military map symbols, redrawn in a simplified form that stays readable at 24 pixels.
Everything is white, or black for outlines, because the player multiplies it with the colour of the side.
Run Author-UiAtlas.py afterwards.
"""
import argparse
import hashlib
import importlib.util
import json
import math
from pathlib import Path

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "assets/source/ui/directorate/symbols"
SIZES = (16, 24, 32, 48, 64)
spec = importlib.util.spec_from_file_location("skin_authoring", ROOT / "build/Author-DirectorateUiSkin.py")
skin = importlib.util.module_from_spec(spec)
spec.loader.exec_module(skin)
WHITE, DARK, VEIL = (255, 255, 255, 255), (6, 8, 9, 255), (6, 8, 9, 190)


class Sign:
    """Draws in a field of 64 units at any pixel size."""

    def __init__(self, size):
        self.size, self.drawing = size, skin.Drawing(size, size, density=1)

    def at(self, points):
        return [(x * self.size / 64, y * self.size / 64) for x, y in points]

    def line(self, *points, width=5.5, color=WHITE):
        points = self.at(points)
        self.drawing.line(points, color, max(1.25, width * self.size / 64))
        # Square ends, so that strokes meet without gaps.
        half = max(1.25, width * self.size / 64) / 2
        for x, y in (points[0], points[-1]):
            self.drawing.ring(x, y, half, color)

    def area(self, *points, color=WHITE):
        self.drawing.polygon(self.at(points), color)

    def box(self, left, top, right, bottom, color=WHITE):
        self.area((left, top), (right, top), (right, bottom), (left, bottom), color=color)

    def arc(self, x, y, radius, start=0, end=360, width=5.5, stretch=1):
        steps = 48
        self.line(*[(x + math.cos(math.radians(start + (end - start) * i / steps)) * radius * stretch,
                     y + math.sin(math.radians(start + (end - start) * i / steps)) * radius) for i in range(steps + 1)], width=width)

    def dot(self, x, y, radius):
        k = self.size / 64
        self.drawing.ring(x * k, y * k, radius * k, WHITE)

    def arrow(self, x, bottom, top, head=8, width=5.5):
        self.line((x, bottom), (x, top + 2), width=width)
        self.line((x - head, top + head), (x, top), (x + head, top + head), width=width)


def clover(radius=16, offset=13):
    """Outline of four overlapping circles."""
    points = []
    for quarter, (cx, cy) in enumerate(((32, 32 - offset), (32 + offset, 32), (32, 32 + offset), (32 - offset, 32))):
        reach = 180 - math.degrees(math.acos(min(1, offset / math.sqrt(2) / radius))) + 45 - 45
        middle = -90 + quarter * 90
        for i in range(25):
            angle = math.radians(middle - reach * .75 + reach * 1.5 * i / 24)
            points.append((cx + math.cos(angle) * radius, cy + math.sin(angle) * radius))
    return points


FRAMES = {
    "own": [(4, 14), (60, 14), (60, 50), (4, 50)],
    "enemy": [(32, 2), (62, 32), (32, 62), (2, 32)],
    "neutral": [(10, 10), (54, 10), (54, 54), (10, 54)],
    "unknown": clover(),
}


def frame(s, name, reported):
    outline = FRAMES[name]
    if not reported:
        s.area(*outline, color=DARK)
        middle = lambda p, inset: tuple(32 + (v - 32) * (1 - inset / 30) for v in p)
        inner = [(x + 3, y + 3) if x < 32 and y < 32 else (x - 3, y + 3) if x > 32 and y < 32 else (x - 3, y - 3) if x > 32 else (x + 3, y - 3)
                 for x, y in outline] if name in ("own", "neutral") else [middle(p, 3.6) for p in outline]
        s.area(*inner)
        return
    s.area(*outline, color=VEIL)
    # A broken line marks a report that is old or uncertain.
    closed = [tuple(32 + (v - 32) * .94 for v in p) for p in outline]
    closed.append(closed[0])
    lengths = [math.dist(a, b) for a, b in zip(closed, closed[1:])]
    total, dashes = sum(lengths), 12 if name != "unknown" else 16

    def point(distance):
        for a, b, length in zip(closed, closed[1:], lengths):
            if distance <= length:
                return tuple(p + (q - p) * distance / length for p, q in zip(a, b))
            distance -= length
        return closed[-1]
    # Dashes are centered on the corners, so the shape stays clear.
    for i in range(dashes):
        middle = total * i / dashes
        steps = [middle + total / dashes * .3 * (j / 6 - 1) for j in range(13)]
        s.line(*[point(d % total) for d in steps], width=5)


def soldier(s):
    """A soldier from the front, with helmet, vest and rifle."""
    s.arc(32, 14, 7, 180, 360, width=5); s.dot(32, 15, 6.5); s.box(23, 14, 41, 17)
    s.area((20, 27), (25, 23), (39, 23), (44, 27), (46, 41), (41, 42), (40, 33), (40, 43), (24, 43), (24, 33), (23, 42), (18, 41))
    s.area((24, 44), (31, 44), (30, 62), (23, 62)); s.area((33, 44), (40, 44), (41, 62), (34, 62))


def sign(s, name):
    """All signs stay in the square from 18 to 46, which fits into every frame."""
    if name == "infantry":
        s.line((20, 20), (44, 44)); s.line((44, 20), (20, 44))
    elif name == "machine_gun":
        s.arrow(32, 45, 19); s.line((22, 45), (42, 45))
    elif name == "anti_tank":
        s.line((20, 44), (32, 20), (44, 44))
    elif name == "mortar":
        s.arrow(32, 34, 18, head=7, width=5); s.arc(32, 40, 5, width=5)
    elif name == "marksman":
        s.arc(32, 32, 9, width=4.5)
        for a, b in (((32, 18), (32, 25)), ((32, 39), (32, 46)), ((18, 32), (25, 32)), ((39, 32), (46, 32))): s.line(a, b, width=4.5)
    elif name == "medic":
        s.line((32, 20), (32, 44), width=7.5); s.line((20, 32), (44, 32), width=7.5)
    elif name == "engineer":
        s.line((20, 42), (20, 24), (44, 24), (44, 42)); s.line((32, 24), (32, 42))
    elif name == "reconnaissance":
        s.line((20, 44), (44, 20), width=7)
    elif name in ("armor", "light_armor", "infantry_carrier"):
        wide = name == "infantry_carrier"
        r, half = (11, 5) if wide else (8, 7)
        w = 4 if wide else 5
        points = [(32 + half + math.cos(math.radians(a)) * r, 32 + math.sin(math.radians(a)) * r) for a in range(-90, 91, 10)] + \
                 [(32 - half + math.cos(math.radians(a)) * r, 32 + math.sin(math.radians(a)) * r) for a in range(90, 271, 10)]
        s.line(*points, points[0], width=w)
        if wide: s.line((25, 25), (39, 39), width=w); s.line((39, 25), (25, 39), width=w)
        if name == "light_armor": s.line((22, 45), (42, 19), width=w)
    elif name == "artillery":
        s.dot(32, 32, 9.5)
    elif name == "air_defence":
        s.arc(32, 44, 13, 180, 360); s.line((32, 44), (32, 20))
    elif name == "cargo":
        s.line((19, 27), (45, 27), width=7); s.arc(24, 40, 4, width=4.5); s.arc(40, 40, 4, width=4.5)
    elif name in ("supply", "supply_depot"):
        s.line((20, 22), (44, 22), (44, 43), (20, 43), (20, 22), width=4); s.box(20, 33, 44, 43)
    elif name == "helicopter":
        s.area((17, 21), (33, 32), (17, 43)); s.area((47, 21), (31, 32), (47, 43))
    elif name == "aircraft":
        s.arc(24, 32, 6, width=5); s.arc(40, 32, 6, width=5)
    elif name == "drone":
        s.area((16, 24), (32, 33), (48, 24), (32, 43))
    elif name == "observer":
        s.arc(32, 45, 19, 222, 318, width=4.5); s.arc(32, 19, 19, 42, 138, width=4.5); s.dot(32, 32, 4.5)
    elif name == "assault":
        s.line((19, 32), (32, 20), (45, 32)); s.line((19, 45), (32, 33), (45, 45))
    elif name in ("patrol_vehicle", "troop_truck", "missile_carrier"):
        # Two wheels, as on the cargo truck, under the sign of the troops.
        s.dot(24, 43, 3.6); s.dot(40, 43, 3.6)
        if name != "missile_carrier": s.line((21, 35), (43, 19), width=5.5)
        if name == "troop_truck": s.line((43, 35), (21, 19), width=5.5)
        if name == "missile_carrier": s.line((20, 35), (32, 18), (44, 35), width=5)
    elif name == "troop_carrier":
        sign(s, "hull")
        for x in (25, 32, 39): s.dot(x, 32, 2.9)
    elif name == "hull":
        points = [(37 + math.cos(math.radians(a)) * 11, 32 + math.sin(math.radians(a)) * 11) for a in range(-90, 91, 10)] + \
                 [(27 + math.cos(math.radians(a)) * 11, 32 + math.sin(math.radians(a)) * 11) for a in range(90, 271, 10)]
        s.line(*points, points[0], width=4)
    elif name == "drone_team":
        s.area((17, 17), (32, 24), (47, 17), (32, 32)); s.line((25, 34), (39, 46), width=4.5); s.line((39, 34), (25, 46), width=4.5)
    elif name == "attack_drone":
        s.area((17, 18), (32, 25), (47, 18), (32, 33)); s.line((32, 33), (32, 44), width=4.5); s.area((25, 38), (39, 38), (32, 47))
    elif name == "jamming":
        s.line((18, 34), (24, 20), (31, 35), (37, 20), (45, 34), width=4.5); s.line((22, 44), (42, 44), width=5)
    elif name == "command":
        s.line((23, 19), (23, 45), width=4.5); s.box(23, 18, 45, 33)
    elif name == "radar":
        s.dot(23, 41, 4.5); s.arc(23, 41, 12, -90, 0, width=4.5); s.arc(23, 41, 21, -90, 0, width=4.5)
    elif name == "extraction":
        s.line((20, 20), (44, 20)); s.area((22, 26), (42, 26), (32, 46))
    elif name == "smelter":
        s.area((25, 23), (39, 23), (46, 42), (18, 42))
    elif name == "refinery":
        s.area((32, 17), (41, 31), (42, 37), (38, 44), (32, 46), (26, 44), (22, 37), (23, 31))
    elif name == "electronics":
        s.box(24, 24, 40, 40)
        for v in (27, 37):
            for a, b in (((v, 18), (v, 22)), ((v, 42), (v, 46)), ((18, v), (22, v)), ((42, v), (46, v))): s.line(a, b, width=3.5)
    elif name == "ammunition":
        s.area((25, 45), (25, 28), (28, 21), (32, 17), (36, 21), (39, 28), (39, 45))
    elif name == "vehicle_production":
        s.area((18, 45), (18, 27), (27, 20), (27, 27), (36, 20), (36, 27), (46, 27), (46, 45))
    elif name == "infantry_production":
        s.line((20, 44), (20, 30), (32, 20), (44, 30), (44, 44), (20, 44), width=5)
    elif name == "storage":
        s.line((20, 22), (44, 22), (44, 43), (20, 43), (20, 22), width=4.5); s.line((20, 31), (44, 31), width=4.5)
    elif name == "logistics_hub":
        s.line((19, 26), (44, 26), width=4.5); s.line((38, 20), (45, 26), (38, 32), width=4.5)
        s.line((45, 39), (20, 39), width=4.5); s.line((26, 33), (19, 39), (26, 45), width=4.5)
    elif name == "power":
        s.area((36, 16), (21, 35), (31, 35), (27, 48), (44, 28), (34, 28))
    elif name == "fortification":
        s.area((17, 43), (17, 24), (23, 24), (23, 31), (29, 31), (29, 24), (35, 24), (35, 31), (41, 31), (41, 24), (47, 24), (47, 43))
    elif name == "gun_position":
        s.dot(32, 27, 7.5); s.line((19, 36), (19, 44), (45, 44), (45, 36), width=4.5)
    elif name == "aid_station":
        s.line((32, 18), (32, 36), width=6.5); s.line((23, 27), (41, 27), width=6.5); s.line((19, 45), (45, 45), width=4.5)
    elif name == "barbed_wire":
        for x in (18, 32): s.line((x, 25), (x + 14, 39), width=4); s.line((x + 14, 25), (x, 39), width=4)
    elif name == "tank_traps":
        s.line((32, 18), (32, 45)); s.line((19, 25), (45, 40)); s.line((45, 25), (19, 40))
    elif name == "minefield":
        for x, y in ((22, 39), (32, 24), (42, 39)): s.dot(x, y, 5)
    elif name == "bunker":
        s.area((23, 20), (41, 20), (43, 29), (21, 29)); s.area((18, 45), (20, 34), (44, 34), (46, 45))
    elif name == "helipad":
        s.arc(32, 32, 14.5, width=4); s.line((27, 25), (27, 39), width=4.5); s.line((37, 25), (37, 39), width=4.5); s.line((27, 32), (37, 32), width=4)
    elif name == "field_helipad":
        s.line((26, 18), (26, 37)); s.line((38, 18), (38, 37)); s.line((26, 27.5), (38, 27.5), width=4.5); s.line((19, 45), (45, 45), width=4.5)
    else:
        raise ValueError(name)


UNITS = ("infantry machine_gun anti_tank mortar marksman medic engineer reconnaissance armor light_armor infantry_carrier artillery air_defence "
         "cargo supply helicopter aircraft drone observer assault patrol_vehicle troop_truck troop_carrier missile_carrier drone_team attack_drone jamming").split()
BUILDINGS = ("command radar extraction smelter refinery electronics ammunition vehicle_production infantry_production storage logistics_hub supply_depot power "
             "fortification gun_position aid_station barbed_wire tank_traps minefield bunker helipad field_helipad").split()
SHAPES = {**{f"frame_{side}{suffix}": (lambda s, side=side, suffix=suffix: frame(s, side, bool(suffix))) for side in FRAMES for suffix in ("", "_reported")},
          "plate": lambda s: s.box(0, 0, 64, 64),
          "structure": lambda s: (s.box(17, 1, 47, 10, DARK), s.box(19.5, 3.5, 44.5, 8)),
          "soldier": soldier,
          **{f"sign_{name}": (lambda s, name=name: sign(s, name)) for name in UNITS + BUILDINGS}}


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def preview(path):
    colors = skin.palette()
    sides = [("own", colors["Own"]), ("enemy", colors["Enemy"]), ("neutral", colors["Neutral"]), ("unknown", colors["Unknown"])]
    font = ImageFont.load_default(size=15)
    row, names = 62, UNITS + BUILDINGS
    sheet = Image.new("RGB", (2 * 760, 60 + row * ((len(names) + 1) // 2)), "#4b5240")
    paint = ImageDraw.Draw(sheet)

    def tinted(name, size, color):
        image = Image.open(OUT / f"{name}_{size}.png").convert("RGBA")
        bands = [band.point(lambda v, c=c: v * c // 255) for band, c in zip(image.split()[:3], color)]
        return Image.merge("RGBA", (*bands, image.getchannel("A")))

    for index, name in enumerate(names):
        x, y = (index % 2) * 760 + 12, 50 + index // 2 * row
        paint.text((x, y + 18), name.replace("_", " "), font=font, fill="white")
        x += 170
        for size in (48, 24):
            for side, color in sides:
                for grey in ((False, True) if size == 24 else (False,)):
                    tone = color if not grey else (round(sum(a * b for a, b in zip(color, (.299, .587, .114)))),) * 3
                    for part, tint in ((f"frame_{side}", tone), (f"sign_{name}", (6, 8, 9))) + ((("structure", tone),) if name in BUILDINGS else ()):
                        image = tinted(part, size, tint)
                        sheet.paste(image, (x, y + (52 - size) // 2), image)
                    x += size + 8
        for side, color in (sides[1], sides[3]):
            for part in (f"frame_{side}_reported", f"sign_{name}"):
                image = tinted(part, 32, color)
                sheet.paste(image, (x, y + 10), image)
            x += 40
    for column in (0, 760):
        paint.text((column + 182, 14), "own, enemy, neutral, unknown             24 pixels, colour and grey                                  old report", font=font, fill="white")
    sheet.save(path)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--preview", type=Path)
    arguments = parser.parse_args()
    OUT.mkdir(parents=True, exist_ok=True)
    sprites = []
    for name, draw in SHAPES.items():
        vector = Sign(64)
        draw(vector)
        master = OUT / f"{name}.svg"
        master.write_text("\n".join(vector.drawing.svg + ["</svg>", ""]), encoding="utf-8", newline="\n")
        for size in SIZES if name != "plate" else SIZES[:1]:
            drawing = Sign(size)
            draw(drawing)
            image = drawing.drawing.image
            # The outermost pixels stay transparent for clean filtering.
            clear = Image.new("RGBA", image.size)
            clear.paste(image if name == "plate" else image.crop((1, 1, size - 1, size - 1)), (0, 0) if name == "plate" else (1, 1))
            path = OUT / f"{name}_{size}.png"
            clear.save(path, optimize=False)
            sprites.append({"id": f"ui.symbol.directorate.{name}.p{size}", "logicalRole": f"symbol.{name}", "file": path.name, "editableSource": master.name,
                            "width": size, "height": size, "insets": [0] * 4, "contentPadding": [0] * 4, "scaling": "fixed", "sha256": digest(path)})
    (OUT / "symbols.catalog.json").write_text(json.dumps({"schemaVersion": 1, "purpose": "map-symbol-authoring-contract", "provenance": "Drawn by build/Author-MapSymbols.py.",
                                                         "sprites": sprites}, indent=2) + "\n", encoding="utf-8", newline="\n")
    if arguments.preview:
        preview(arguments.preview)
    print(f"Authored {len(SHAPES)} shapes in {len(SIZES)} sizes.")


if __name__ == "__main__":
    main()
