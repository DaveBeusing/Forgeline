"""Author the military map symbols, the signs of orders and the mouse pointers (Python + Pillow).

    python build/Author-MapSymbols.py [--preview table.png]

Shapes follow the public idea of military map symbols, redrawn in a simplified form that stays readable at 24 pixels.
Everything is white, or black for outlines, because the player multiplies it with the colour of the side.
A mouse pointer gets a dark edge, so that it stays visible on snow, sand, asphalt and at dusk.
Run Author-UiAtlas.py afterwards.
"""
import argparse
import hashlib
import importlib.util
import json
import math
from pathlib import Path

from PIL import Image, ImageDraw, ImageFilter, ImageFont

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
    elif name == "heavy_armor":
        # The oval of the tank, filled.
        s.area(*[(32 + side * 7 + math.cos(math.radians(a)) * 10, 32 + math.sin(math.radians(a)) * 10)
                 for side, start in ((1, -90), (-1, 90)) for a in range(start, start + 181, 10)])
    elif name == "artillery":
        s.dot(32, 32, 9.5)
    elif name == "air_defence":
        s.arc(32, 44, 13, 180, 360); s.line((32, 44), (32, 20))
    elif name == "air_defence_team":
        # The arc of the air defence with a missile above the two men of a team.
        s.arc(32, 45, 13, 180, 360); s.line((32, 45), (32, 26)); s.area((26, 28), (38, 28), (32, 16))
    elif name == "air_defence_launcher":
        # The same missile and arc on two wheels.
        s.arc(32, 37, 11, 180, 360, width=5); s.line((32, 38), (32, 24), width=5); s.area((26, 26), (38, 26), (32, 15))
        s.dot(24, 43.5, 3.6); s.dot(40, 43.5, 3.6)
    elif name == "cargo":
        s.line((19, 27), (45, 27), width=7); s.arc(24, 40, 4, width=4.5); s.arc(40, 40, 4, width=4.5)
    elif name in ("supply", "supply_depot"):
        s.line((20, 22), (44, 22), (44, 43), (20, 43), (20, 22), width=4); s.box(20, 33, 44, 43)
    elif name == "helicopter":
        s.area((17, 21), (33, 32), (17, 43)); s.area((47, 21), (31, 32), (47, 43))
    elif name == "transport_helicopter":
        sign(s, "helicopter"); s.line((24, 49), (40, 49), width=4.5)
    elif name == "gunship":
        # The rotor of a helicopter above the point of an attack.
        sign(s, "helicopter"); s.line((22, 45), (32, 53), (42, 45), width=4.5)
    elif name == "ground_attack_aircraft":
        # The wings of an aircraft above the point of an attack.
        sign(s, "aircraft"); s.line((32, 36), (32, 47), width=4.5); s.area((24, 45), (40, 45), (32, 55))
    elif name == "fighter":
        # The wings of an aircraft below a point that looks up.
        s.arc(24, 37, 6, width=5); s.arc(40, 37, 6, width=5); s.area((24, 25), (40, 25), (32, 14))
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
    elif name == "flak_position":
        s.arc(32, 36, 9.5, 180, 360, width=4.5); s.line((32, 37), (32, 18), width=4.5); s.line((19, 34), (19, 44), (45, 44), (45, 34), width=4.5)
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
    elif name == "airfield":
        s.line((24, 18), (24, 46), width=4); s.line((40, 18), (40, 46), width=4)
        for y in (19, 29.5, 40): s.box(30.3, y, 33.7, y + 6)
    else:
        raise ValueError(name)


def cloud(s, x=0, y=0, k=1):
    for cx, cy, r in ((18, 38, 9), (30, 29, 12), (45, 36, 10)): s.dot(cx * k + x, cy * k + y, r * k)
    s.box(18 * k + x, 36 * k + y, 45 * k + x, 47 * k + y); s.dot(18 * k + x, 40 * k + y, 7 * k); s.dot(45 * k + x, 38.5 * k + y, 8.5 * k)


def reticle(s, x=32, y=32, r=15, width=5):
    s.arc(x, y, r, width=width)
    for dx, dy in ((1, 0), (-1, 0), (0, 1), (0, -1)): s.line((x + dx * r * .55, y + dy * r * .55), (x + dx * r * 1.5, y + dy * r * 1.5), width=width)


def way(s, *points, head=9, width=6):
    """A line with an arrow head at its last point."""
    s.line(*points, width=width)
    (ax, ay), (bx, by) = points[-2:]
    angle = math.atan2(by - ay, bx - ax)
    s.line(*[(bx - math.cos(angle + turn) * head * 1.3, by - math.sin(angle + turn) * head * 1.3) for turn in (.72,)], (bx, by),
           *[(bx - math.cos(angle - .72) * head * 1.3, by - math.sin(angle - .72) * head * 1.3)], width=width)


def curve(x, y, rx, ry, start, end, steps=20):
    return [(x + math.cos(math.radians(start + (end - start) * i / steps)) * rx, y + math.sin(math.radians(start + (end - start) * i / steps)) * ry) for i in range(steps + 1)]


def soldier_bust(s, x, y, k=1):
    s.dot(x, y - 11 * k, 7 * k); s.area(*[(px, py) for px, py in curve(x, y + 13 * k, 13 * k, 14 * k, 180, 360)])


def order(s, name):
    """Signs of orders and controls. They stay in the square from 8 to 56 and have no frame."""
    if name == "attack": reticle(s)
    elif name == "attack_move": reticle(s, 40, 25, 11, 5); way(s, (8, 54), (25, 39), head=8)
    elif name == "move": way(s, (10, 32), (53, 32), head=13, width=7)
    elif name == "stop": s.box(16, 16, 48, 48)
    elif name == "hold": s.area((32, 8), (52, 15), (51, 34), (44, 47), (32, 56), (20, 47), (13, 34), (12, 15))
    elif name == "retreat": way(s, (54, 50), (54, 32), *curve(40, 28, 14, 12, 0, -180), (26, 46), head=10)
    elif name == "fire_mission": way(s, *curve(32, 50, 21, 36, 190, 352), head=9, width=5); s.dot(11, 52, 5)
    elif name == "cease_fire": order(s, "fire_mission"); s.line((14, 14), (50, 54), width=5)
    elif name == "recover": order(s, "repair")
    elif name == "repair": s.line((17, 49), (39, 27), width=9); s.arc(43, 21, 9, 0, 270, width=6.5)
    elif name == "hold_fire": reticle(s, r=14); s.line((12, 52), (52, 12), width=6)
    elif name == "return_fire": way(s, (10, 22), (52, 22), head=9); way(s, (54, 43), (12, 43), head=9)
    elif name == "fire_at_will":
        for y in (16, 32, 48): s.box(12, y - 4, 34, y + 4); s.area((36, y - 4), (44, y - 4), (54, y), (44, y + 4), (36, y + 4))
    elif name == "suppress":
        for a, b, c in (((10, 20), (10, 10), (20, 10)), ((44, 10), (54, 10), (54, 20)), ((54, 44), (54, 54), (44, 54)), ((20, 54), (10, 54), (10, 44))): s.line(a, b, c, width=5)
        for x, y in ((23, 23), (41, 23), (32, 32), (23, 41), (41, 41)): s.dot(x, y, 4)
    elif name == "cover": soldier_bust(s, 32, 27, .95); s.box(8, 36, 56, 41, DARK); s.box(8, 40, 30, 53); s.box(34, 40, 56, 53)
    elif name == "exact": s.dot(32, 32, 7); [s.line(a, b, width=5.5) for a, b in (((32, 8), (32, 18)), ((32, 46), (32, 56)), ((8, 32), (18, 32)), ((46, 32), (56, 32)))]
    elif name == "smoke": cloud(s)
    elif name == "smoke_retreat": cloud(s, 6, -10); way(s, (56, 52), (14, 52), head=8, width=5)
    elif name == "smoke_rounds": cloud(s, 16, 19, .75); way(s, *curve(28, 40, 20, 28, 185, 290), head=8, width=5)
    elif name == "smoke_auto": cloud(s, 0, -8); s.arc(32, 47, 7, width=4.5); s.dot(32, 47, 2.5)
    elif name == "smoke_order": cloud(s, 0, -10); way(s, (32, 57), (32, 44), head=7, width=5)
    elif name.startswith("advance_"):
        marks = {"advance_fast": (12, 27, 42), "advance_balanced": (18, 34), "advance_careful": (30,)}[name]
        for x in marks: s.line((x, 14), (x + 13, 32), (x, 50), width=7)
        if name == "advance_careful": s.line((18, 14), (18, 50), width=6)
    elif name in ("board", "unload", "unload_smoke"):
        s.line((34, 12), (54, 12), (54, 52), (34, 52), width=6)
        if name == "board": way(s, (8, 32), (40, 32), head=10)
        elif name == "unload": way(s, (42, 32), (10, 32), head=10)
        else: way(s, (42, 20), (12, 20), head=8, width=5); cloud(s, 2, 22, .65)
    elif name == "reinforce": soldier_bust(s, 24, 35); s.line((48, 12), (48, 32), width=6); s.line((38, 22), (58, 22), width=6)
    elif name == "combat": s.line((12, 52), (48, 14), width=6); s.line((52, 52), (16, 14), width=6); s.line((10, 38), (24, 52), width=5); s.line((54, 38), (40, 52), width=5)
    elif name == "build": s.line((14, 54), (36, 30), width=8); s.area((22, 16), (34, 8), (56, 28), (48, 38))
    elif name == "process":
        s.arc(32, 32, 13, width=8)
        for i in range(8):
            a = math.radians(i * 45 + 22.5)
            s.line((32 + math.cos(a) * 17, 32 + math.sin(a) * 17), (32 + math.cos(a) * 23, 32 + math.sin(a) * 23), width=7)
    elif name == "units": soldier_bust(s, 17, 38, .8); soldier_bust(s, 47, 38, .8); s.box(20, 22, 44, 58, (0, 0, 0, 0)); soldier_bust(s, 32, 30, .95)
    elif name == "transport":
        s.box(6, 18, 36, 42); s.area((39, 26), (50, 26), (58, 35), (58, 42), (39, 42)); s.dot(18, 46, 7); s.dot(47, 46, 7)
    elif name == "supply":
        s.line((14, 20), (50, 20), (50, 54), (14, 54), (14, 20), width=5); s.line((24, 18), (24, 10), (40, 10), (40, 18), width=5); s.line((32, 28), (32, 46), width=6); s.line((23, 37), (41, 37), width=6)
    elif name == "technology":
        s.dot(32, 32, 5)
        for turn in (30, 90, 150):
            c, d = math.cos(math.radians(turn)), math.sin(math.radians(turn))
            s.line(*[(32 + x * c - y * d, 32 + x * d + y * c) for x, y in curve(0, 0, 24, 9, 0, 360, 40)], width=4)
    elif name == "back": way(s, (54, 32), (12, 32), head=13, width=7)
    elif name == "next": s.line((24, 12), (44, 32), (24, 52), width=8)
    elif name == "previous": s.line((40, 12), (20, 32), (40, 52), width=8)
    elif name in ("close", "remove"): s.line((14, 14), (50, 50), width=8); s.line((50, 14), (14, 50), width=8)
    elif name == "settings":
        for y, x in ((16, 42), (32, 22), (48, 38)): s.line((10, y), (54, y), width=4.5); s.dot(x, y, 6.5)
    elif name in ("more", "less"):
        s.line((12, 32), (52, 32), width=8)
        if name == "more": s.line((32, 12), (32, 52), width=8)
    elif name == "priority":
        for x, y in ((12, 42), (27, 28), (42, 12)): s.box(x, y, x + 10, 54)
    elif name == "repeat": way(s, *curve(32, 32, 20, 20, -60, 200, 40), head=9)
    elif name == "automatic": s.arc(32, 32, 21, width=5); s.line((22, 44), (32, 20), (42, 44), width=5); s.line((26, 36), (38, 36), width=4.5)
    elif name == "limits": s.line((12, 12), (52, 12), width=5); s.line((12, 52), (52, 52), width=5); s.box(20, 26, 44, 47)
    elif name == "apply": s.line((10, 34), (26, 50), (54, 16), width=9)
    elif name == "pause": s.box(15, 12, 27, 52); s.box(37, 12, 49, 52)
    elif name == "resume": s.area((16, 8), (54, 32), (16, 56))
    elif name == "list":
        for y in (16, 32, 48): s.dot(13, y, 4.5); s.line((24, y), (54, y), width=6)
    elif name == "split": way(s, (8, 32), (24, 32), (50, 14), head=9, width=5.5); way(s, (24, 32), (50, 50), head=9, width=5.5)
    elif name == "select":
        for a, b, c in (((10, 22), (10, 10), (22, 10)), ((42, 10), (54, 10), (54, 22)), ((54, 42), (54, 54), (42, 54)), ((22, 54), (10, 54), (10, 42))): s.line(a, b, c, width=6)
        s.dot(32, 32, 6)
    elif name == "formation":
        for x, y in ((32, 14), (18, 32), (46, 32), (8, 50), (56, 50)): s.dot(x, y, 6)
    elif name == "protect":
        s.line((32, 9), (51, 16), (50, 33), (43, 46), (32, 55), (21, 46), (14, 33), (13, 16), (32, 9), width=5.5); s.dot(32, 30, 7)
    elif name == "air_only": s.area((32, 8), (38, 26), (56, 40), (38, 38), (36, 48), (43, 55), (21, 55), (28, 48), (26, 38), (8, 40), (26, 26))
    elif name == "hold_for_air": s.area(*[(32 + (x - 32) * .78, 24 + (y - 32) * .78) for x, y in ((32, 8), (38, 26), (56, 40), (38, 38), (36, 48), (43, 55), (21, 55), (28, 48), (26, 38), (8, 40), (26, 26))]); s.box(23, 47, 29, 58); s.box(35, 47, 41, 58)
    elif name == "crews_first": soldier_bust(s, 32, 32, .9); order(s, "corners")
    elif name == "specialists_first":
        s.area(*[(32 + math.sin(math.radians(i * 36)) * (15 if i % 2 == 0 else 6.5), 33 - math.cos(math.radians(i * 36)) * (15 if i % 2 == 0 else 6.5)) for i in range(10)]); order(s, "corners")
    elif name == "nearest_first": way(s, (32, 56), (32, 30), head=9); s.line((14, 20), (50, 20), width=6); s.dot(14, 8, 3.5); s.dot(32, 8, 3.5); s.dot(50, 8, 3.5)
    elif name == "corners":
        for a, b, c in (((10, 20), (10, 10), (20, 10)), ((44, 10), (54, 10), (54, 20)), ((54, 44), (54, 54), (44, 54)), ((20, 54), (10, 54), (10, 44))): s.line(a, b, c, width=5)
    elif name == "bring_to": s.box(6, 8, 30, 28); s.area((33, 14), (42, 14), (50, 22), (50, 28), (33, 28)); s.dot(16, 31, 6); s.dot(41, 31, 6); way(s, (8, 50), (54, 50), head=9)
    elif name.startswith("drone"):
        x, y, k = {"drone": (32, 32, 1.0), "drone_circle": (32, 32, .55), "drone_back": (32, 21, .7)}[name]
        for dx, dy in ((1, 1), (-1, 1)): s.line((x - dx * 15 * k, y - dy * 15 * k), (x + dx * 15 * k, y + dy * 15 * k), width=5)
        for dx, dy in ((1, 1), (-1, 1), (1, -1), (-1, -1)): s.arc(x + dx * 16 * k, y + dy * 16 * k, 7 * k + 1, width=4)
        s.box(x - 6 * k, y - 6 * k, x + 6 * k, y + 6 * k)
        if name == "drone_circle": way(s, *curve(32, 32, 23, 23, -60, 235), head=8, width=5)
        if name == "drone_back": way(s, (54, 40), (46, 52), (12, 52), head=8, width=5)
    elif name in ("fly_low", "fly_high"):
        s.line((10, 54), (54, 54), width=6)
        if name == "fly_low": way(s, (32, 10), (32, 44), head=10)
        else: way(s, (32, 46), (32, 10), head=10)
    elif name == "hunt":
        # A target inside an area with an open edge, and the way to it.
        for a in (-20, 70, 160): s.arc(32, 32, 25, a, a + 62, width=5)
        way(s, (10, 11), (28, 28), head=9); s.dot(40, 40, 6)
    elif name.startswith("lift_"):
        # The helicopter from the front, and below it what it does.
        s.line((12, 9), (52, 9), width=5); s.line((32, 9), (32, 16), width=5); s.area((22, 16), (42, 16), (46, 23), (41, 31), (23, 31), (18, 23))
        if name == "lift_land": way(s, (32, 34), (32, 50), head=8); s.line((12, 57), (52, 57), width=5.5)
        elif name == "lift_rope": s.line((25, 31), (25, 58), width=4); s.dot(25, 47, 5.5); s.line((39, 31), (39, 58), width=4); s.dot(39, 39, 5.5)
        elif name == "lift_pick_up": way(s, (32, 56), (32, 36), head=8); s.dot(16, 49, 5); s.dot(48, 49, 5)
        elif name == "lift_press_on": way(s, (8, 50), (56, 50), head=9, width=6); [s.line((x, 36), (x, 42), width=4) for x in (20, 32, 44)]
        else: way(s, (52, 39), (52, 54), (12, 54), head=9, width=6)
    elif name.startswith("cargo_"):
        if name in ("cargo_ammunition", "cargo_fuel", "cargo_replacements", "cargo_materials"):
            # The helicopter from the front with its load on a rope.
            s.line((14, 7), (50, 7), width=5); s.area((23, 9), (41, 9), (45, 15), (40, 22), (24, 22), (19, 15)); s.line((32, 22), (32, 33), width=4)
            if name == "cargo_ammunition": [s.area((x - 4, 60), (x - 4, 43), (x, 34), (x + 4, 43), (x + 4, 60)) for x in (19, 32, 45)]
            elif name == "cargo_fuel": s.area((32, 32), (42, 46), (42, 53), (37, 59), (27, 59), (22, 53), (22, 46))
            elif name == "cargo_replacements": s.box(28, 33, 36, 60); s.box(18, 42, 46, 51)
            else: s.box(12, 35, 52, 42); s.box(12, 45, 52, 51); s.box(12, 54, 52, 60)
        elif name == "cargo_once": way(s, (8, 32), (46, 32), head=10, width=6); s.line((54, 16), (54, 48), width=6)
        elif name == "cargo_route": way(s, (10, 26), (10, 14), (52, 14), head=9, width=5.5); way(s, (54, 38), (54, 50), (12, 50), head=9, width=5.5)
        elif name in ("cargo_first", "cargo_later"):
            # The own load before or behind the others.
            s.box(24, 6, 40, 22) if name == "cargo_first" else s.box(24, 42, 40, 58)
            for x in (14, 32, 50): s.dot(x, 50 if name == "cargo_first" else 14, 5)
            way(s, *(((32, 42), (32, 27)) if name == "cargo_first" else ((32, 22), (32, 37))), head=7, width=5)
        else: s.line((12, 12), (12, 56), (52, 56), (52, 12), width=5.5); s.box(17, 38, 47, 51); s.line((17, 28), (47, 28), width=4.5)
    elif name.startswith("gunship_"):
        if name in ("gunship_hover", "gunship_run"):
            # The helicopter from the side: standing in the air, or across its target.
            top = 12 if name == "gunship_hover" else 6
            s.line((14, top), (50, top), width=5); s.area((18, top + 7), (38, top + 5), (46, top + 13), (40, top + 20), (24, top + 20)); s.line((20, top + 11), (6, top + 9), width=5)
            if name == "gunship_hover": [s.line((x, 40), (x, 50), width=4.5) for x in (20, 32, 44)]; s.line((12, 57), (52, 57), width=5)
            else: way(s, (6, 38), (58, 38), head=9, width=5.5); [s.dot(x, 54, 4.5) for x in (18, 32, 46)]
        elif name == "gunship_crew": reticle(s, 32, 24, 13, 5); s.dot(32, 24, 3); s.area((12, 60), (14, 51), (24, 47), (40, 47), (50, 51), (52, 60))
        elif name == "gunship_missiles": s.area((48, 8), (56, 8), (56, 16), (30, 42), (22, 34)); s.area((24, 28), (36, 40), (30, 54), (24, 47), (14, 50), (17, 40), (10, 34)); s.line((14, 50), (7, 57), width=5)
        elif name == "gunship_rockets": [s.area((x - 5, 50), (x - 5, 20), (x, 9), (x + 5, 20), (x + 5, 50)) for x in (14, 32, 50)]; [s.line((x, 54), (x, 60), width=5) for x in (14, 32, 50)]
        else: s.box(8, 10, 36, 28); s.line((34, 19), (58, 19), width=6); s.box(16, 28, 28, 36); [s.line((x, 44), (x, 57), width=6) for x in (14, 26, 38, 50)]
    elif name.startswith("load_"):
        # What falls down points down: one heavy bomb, many small ones, or the front of a pod with rockets.
        def bomb(x, y, size):
            at = lambda *p: [(x + a * size, y + b * size) for a, b in p]
            s.area(*at((0, 1), (.36, .55), (.4, 0), (.16, -.5), (.5, -.75), (.5, -1.05), (-.5, -1.05), (-.5, -.75), (-.16, -.5), (-.4, 0), (-.36, .55)))
        if name == "load_bombs": bomb(32, 32, 26)
        elif name == "load_clusters": [bomb(x, y, 11) for x, y in ((14, 19), (32, 14), (50, 19), (22, 45), (42, 48))]
        else: s.arc(32, 32, 24, 0, 360, width=5); [s.dot(x, y, 6) for x, y in ((23, 23), (41, 23), (23, 41), (41, 41))]
    elif name.startswith("flight_"):
        # An aircraft from above, with its nose up.
        def jet(x, y, size, tilt=0.0):
            turn = lambda a, b: (x + size * (a * math.cos(tilt) - b * math.sin(tilt)), y + size * (a * math.sin(tilt) + b * math.cos(tilt)))
            s.area(*(turn(*p) for p in ((0, -1.1), (.2, -.45), (1, .25), (1, .5), (.2, .35), (.2, .65), (.5, .9), (.5, 1.05), (-.5, 1.05), (-.5, .9), (-.2, .65), (-.2, .35), (-1, .5), (-1, .25), (-.2, -.45))))
        if name == "flight_strike": jet(32, 46, 14); reticle(s, 32, 16, 9, 4.5); s.dot(32, 16, 3)
        elif name == "flight_run": jet(32, 45, 14); way(s, (32, 26), (32, 4), head=9, width=5.5); [s.dot(x, 14, 4) for x in (14, 50)]
        elif name == "flight_patrol": [s.arc(32, 32, 24, a, b, width=5) for a, b in ((20, 160), (200, 340))]; jet(32, 33, 14)
        else: jet(20, 24, 13); jet(44, 42, 13)
    elif name == "jam": s.dot(32, 32, 5); s.line((32, 34), (32, 55), width=5); [s.arc(32, 32, r, a, b, width=5) for r in (13, 22) for a, b in ((-48, 48), (132, 228))]
    elif name == "jam_off": order(s, "jam"); s.line((10, 54), (54, 10), width=11, color=(0, 0, 0, 0)); s.line((10, 54), (54, 10), width=5)
    elif name == "lock": s.box(14, 28, 50, 54); s.arc(32, 27, 11, 180, 360, width=6)
    elif name == "time": s.arc(32, 32, 21, width=5); s.line((32, 18), (32, 33), (43, 39), width=5)
    else:
        raise ValueError(name)


ORDERS = ("attack attack_move move stop hold retreat fire_mission cease_fire recover repair hold_fire return_fire fire_at_will suppress cover exact smoke smoke_retreat "
          "smoke_rounds smoke_auto smoke_order advance_fast advance_balanced advance_careful board unload unload_smoke reinforce combat build process units transport "
          "supply technology back next previous close remove settings more less priority repeat automatic limits apply pause resume list split select formation lock time protect air_only hold_for_air crews_first specialists_first nearest_first bring_to drone drone_circle drone_back fly_low fly_high jam jam_off hunt lift_land lift_rope lift_pick_up lift_press_on lift_break_off cargo_ammunition cargo_fuel cargo_replacements cargo_materials cargo_once cargo_route cargo_first cargo_later cargo_limit gunship_crew gunship_missiles gunship_rockets gunship_gun gunship_hover gunship_run flight_strike flight_run flight_patrol flight_escort load_bombs load_clusters load_rockets").split()
def cursor(s, name):
    """Mouse pointers. The hot spot is the tip of the pointer, or the middle of a mark for a place."""
    tip = lambda k=1: s.area(*[(6 + (x - 6) * k, 6 + (y - 6) * k) for x, y in ((6, 6), (6, 48), (17, 38), (24, 54), (32, 50), (25, 35), (40, 34))])
    if name == "default": tip()
    elif name == "select": tip(.8); [s.line(a, b, c, width=5) for a, b, c in (((46, 12), (56, 12), (56, 22)), ((56, 46), (56, 56), (46, 56)), ((20, 56), (12, 56), (12, 50)))]
    elif name == "move":
        s.dot(32, 32, 4.5)
        for turn in range(4):
            c, d = ((1, 0), (0, 1), (-1, 0), (0, -1))[turn]
            s.line(*[(32 + x * c - y * d, 32 + x * d + y * c) for x, y in ((-10, -26), (0, -15), (10, -26))], width=6)
    elif name == "attack": reticle(s, 32, 32, 16, 5); s.dot(32, 32, 3)
    elif name == "attack_move": reticle(s, 32, 32, 13, 5); s.dot(32, 32, 3); s.line((42, 58), (51, 49), (60, 58), width=5.5)
    elif name == "area_fire": order(s, "suppress")
    elif name == "enter": s.line((36, 10), (56, 10), (56, 54), (36, 54), width=6); way(s, (6, 32), (42, 32), head=11, width=7)
    elif name in ("repair", "supply", "build"):
        tip(.62)
        part = type(s)(s.size)
        part.drawing, at = s.drawing, part.at
        part.at = lambda points: at([(27 + x * .56, 27 + y * .56) for x, y in points])
        order(part, name)
    elif name == "invalid": s.arc(32, 32, 20, width=7); s.line((18, 18), (46, 46), width=7)
    elif name == "pan":
        for turn in range(4):
            c, d = ((1, 0), (0, 1), (-1, 0), (0, -1))[turn]
            s.line((32, 32), (32 + 22 * c, 32 + 22 * d), width=5.5)
            s.area(*[(32 + x * c - y * d, 32 + x * d + y * c) for x, y in ((19, -9), (29, 0), (19, 9))])
    elif name == "drag_select":
        s.line((32, 24), (32, 40), width=5); s.line((24, 32), (40, 32), width=5)
        for a, b, c in (((10, 20), (10, 10), (20, 10)), ((44, 10), (54, 10), (54, 20)), ((54, 44), (54, 54), (44, 54)), ((20, 54), (10, 54), (10, 44))): s.line(a, b, c, width=5)
    else:
        raise ValueError(name)


CURSORS = "default select move attack attack_move area_fire enter build repair supply invalid pan drag_select".split()
POINTED = {"default", "select", "build", "repair", "supply"}
CURSOR_SIZES = (24, 32, 48, 64)


def edged(image, size):
    """The white shape on a dark edge."""
    grow = 2 * round(max(1.3, size / 64 * 2.6) * image.width / size / 2) + 1
    shape = image.getchannel("A")
    result = Image.new("RGBA", image.size, (6, 8, 9, 0))
    result.paste((6, 8, 9, 255), (0, 0), shape.filter(ImageFilter.MaxFilter(grow)))
    result.paste(image, (0, 0), shape)
    return result.resize((size, size), Image.Resampling.LANCZOS)


UNITS = ("infantry machine_gun anti_tank mortar marksman medic engineer reconnaissance armor light_armor heavy_armor infantry_carrier artillery air_defence "
         "cargo supply helicopter aircraft drone observer assault patrol_vehicle troop_truck troop_carrier missile_carrier drone_team air_defence_team air_defence_launcher attack_drone jamming transport_helicopter gunship ground_attack_aircraft fighter").split()
BUILDINGS = ("command radar extraction smelter refinery electronics ammunition vehicle_production infantry_production storage logistics_hub supply_depot power "
             "fortification gun_position flak_position aid_station barbed_wire tank_traps minefield bunker helipad field_helipad airfield").split()
SHAPES = {**{f"frame_{side}{suffix}": (lambda s, side=side, suffix=suffix: frame(s, side, bool(suffix))) for side in FRAMES for suffix in ("", "_reported")},
          "plate": lambda s: s.box(0, 0, 64, 64),
          "structure": lambda s: (s.box(17, 1, 47, 10, DARK), s.box(19.5, 3.5, 44.5, 8)),
          "soldier": soldier,
          **{f"sign_{name}": (lambda s, name=name: sign(s, name)) for name in UNITS + BUILDINGS},
          **{f"order_{name}": (lambda s, name=name: order(s, name)) for name in ORDERS},
          **{f"cursor_{name}": (lambda s, name=name: cursor(s, name)) for name in CURSORS}}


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
        for size in SIZES[:1] if name == "plate" else SIZES[1:4] if name.startswith("order_") else CURSOR_SIZES if name.startswith("cursor_") else SIZES:
            drawing = Sign(size * 8 if name.startswith("cursor_") else size)
            draw(drawing)
            image = drawing.drawing.image
            if name.startswith("cursor_"): image = edged(image, size)
            # The outermost pixels stay transparent for clean filtering.
            clear = Image.new("RGBA", image.size)
            clear.paste(image if name == "plate" else image.crop((1, 1, size - 1, size - 1)), (0, 0) if name == "plate" else (1, 1))
            path = OUT / f"{name}_{size}.png"
            clear.save(path, optimize=False)
            sprites.append({"id": f"ui.symbol.directorate.{name}.p{size}", "logicalRole": f"symbol.{name}", "file": path.name, "editableSource": master.name,
                            "width": size, "height": size, "insets": [0] * 4, "contentPadding": [0] * 4, "scaling": "fixed", "sha256": digest(path),
                            **({"hotspot": [round((6 if name[7:] in POINTED else 32) * size / 64)] * 2} if name.startswith("cursor_") else {})})
    (OUT / "symbols.catalog.json").write_text(json.dumps({"schemaVersion": 1, "purpose": "map-symbol-authoring-contract", "provenance": "Drawn by build/Author-MapSymbols.py.",
                                                         "sprites": sprites}, indent=2) + "\n", encoding="utf-8", newline="\n")
    if arguments.preview:
        preview(arguments.preview)
    print(f"Authored {len(SHAPES)} shapes in {len(SIZES)} sizes.")


if __name__ == "__main__":
    main()
