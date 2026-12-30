"""Draws an overview of a place source: python build/places/draw_place.py cologne overview.png [pixels]. Needs Pillow and numpy."""
import json
import pathlib
import sys

import numpy
from PIL import Image, ImageDraw

ROOT = pathlib.Path(__file__).resolve().parents[2] / "assets/source/maps"
LAND = {"forest": "#8fb183", "wood": "#8fb183", "park": "#bcd6a6", "grass": "#cfdfb8", "meadow": "#cfdfb8", "grassland": "#cfdfb8", "garden": "#cfdfb8", "allotments": "#c5d3a0",
        "cemetery": "#b5cba8", "railway": "#cbbfc9", "industrial": "#d9cbd6", "commercial": "#e6d6cf", "retail": "#e6d6cf", "residential": "#e3e0d8", "farmland": "#e8dfb8", "construction": "#d8cba8"}
ROADS = {"motorway": (18, "#d9604c"), "trunk": (15, "#e58d5a"), "primary": (13, "#eeb765"), "secondary": (11, "#f3dc88"), "tertiary": (9, "#ffffff")}


def main():
    folder, target, size = ROOT / sys.argv[1], sys.argv[2], int(sys.argv[3]) if len(sys.argv) > 3 else 1600
    place = json.loads((folder / "place.json").read_text(encoding="utf-8"))
    low, side = -place["marginMeters"], place["edgeMeters"] + 2 * place["marginMeters"]
    scale = 2 * size / side
    layer = lambda name: json.loads((folder / f"{name}.json").read_text(encoding="utf-8"))
    points = lambda flat: [((x / 10 - low) * scale, (z / 10 - low) * scale) for x, z in zip(flat[::2], flat[1::2])]
    count = place["heights"]["samplesPerSide"]
    heights = numpy.frombuffer((folder / "heights.bin").read_bytes(), "<u2").reshape(count, count).astype(float) / 100
    slope = numpy.gradient(heights, 4)
    shade = numpy.clip(232 - (slope[0] + slope[1]) * 260, 150, 255).astype("uint8")
    image = Image.fromarray(shade).resize((2 * size, 2 * size), Image.BICUBIC).convert("RGB")
    draw = ImageDraw.Draw(image)

    def fill(feature, color):
        if "outline" in feature:
            mask = Image.new("L", image.size)
            pen = ImageDraw.Draw(mask)
            pen.polygon(points(feature["outline"]), fill=215)
            for hole in feature.get("holes", ()):
                pen.polygon(points(hole), fill=0)
            image.paste(color, mask=mask) if feature.get("holes") else draw.polygon(points(feature["outline"]), fill=color)

    size_of = lambda f: -abs(sum(a[0] * b[1] - b[0] * a[1] for a, b in zip(points(f["outline"]), points(f["outline"])[1:]))) if "outline" in f else 0
    for feature in sorted(layer("landuse"), key=size_of):
        fill(feature, LAND.get(feature["class"], "#dfe3d2"))
    for feature in layer("water"):
        fill(feature, "#8db8d8")
        if "line" in feature:
            draw.line(points(feature["line"]), fill="#8db8d8", width=4)
    for feature in layer("rails"):
        draw.line(points(feature["line"]), fill="#6b6570", width=3)
    for wide in (4, 0):
        for feature in sorted(layer("roads"), key=lambda f: ROADS.get(f["class"], (5, ""))[0]):
            meters, color = ROADS.get(feature["class"], (5, "#ffffff"))
            draw.line(points(feature["line"]), fill="#8c8577" if wide else color, width=max(1, round((meters + wide) * scale)), joint="curve")
    for feature in layer("structures"):
        if feature["class"] == "bridge":
            fill(feature, "#5b5b5b")
    for feature in layer("buildings"):
        draw.polygon(points(feature["outline"]), fill="#7b5d50")
    for feature in layer("objects"):
        if feature["class"] == "tree":
            x, z = points(feature["at"])[0]
            draw.ellipse((x - 3, z - 3, x + 3, z + 3), fill="#5f9a58")
    edge = [(0 - low) * scale, (place["edgeMeters"] - low) * scale]
    draw.rectangle((edge[0], edge[0], edge[1], edge[1]), outline="#c02020", width=5)
    image.resize((size, size), Image.LANCZOS).save(target)


if __name__ == "__main__":
    main()
