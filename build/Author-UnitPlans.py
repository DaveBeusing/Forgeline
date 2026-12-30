"""Draw every vehicle and building from above, straight from its game model (Python + Pillow + NumPy).

    python build/Author-UnitPlans.py [--preview table.png]

The list of types and their sizes come from the game content, so a new vehicle or building gets its drawing with the
next run. Infantry has no drawing, because the display shows its soldiers. The front of the vehicle is at the top. A
turret gets a drawing of its own in the same field, so that the player can turn it around its pivot. Everything is white
with transparency, because the player multiplies it with a colour. Run Author-UiAtlas.py afterwards.
"""
import argparse
import base64
import hashlib
import json
import re
import struct
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFilter

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "assets/source/ui/directorate/plans"
DETAIL = 6
# Pixels of the drawing, and how much longer its field is than the longest side of the model. Barrels need the room.
# UnitPlans in the player has the same values.
FIELDS = {"unit": (192, 1.6), "building": (128, 1.15)}
TYPES = {5120: np.int8, 5121: np.uint8, 5122: np.int16, 5123: np.uint16, 5125: np.uint32, 5126: np.float32}
WIDTHS = {"SCALAR": 1, "VEC2": 2, "VEC3": 3, "VEC4": 4, "MAT4": 16}


def load(path):
    """Triangles of a glTF file as an array of (triangle, corner, axis)."""
    raw = path.read_bytes()
    chunk = b""
    if raw[:4] == b"glTF":
        length = struct.unpack_from("<I", raw, 12)[0]
        document = json.loads(raw[20:20 + length])
        chunk = raw[28 + length:]
    else:
        document = json.loads(raw)
    buffers = []
    for buffer in document["buffers"]:
        uri = buffer.get("uri")
        buffers.append(chunk if uri is None else base64.b64decode(uri.split(",", 1)[1]) if uri.startswith("data:") else (path.parent / uri).read_bytes())

    def read(index):
        accessor = document["accessors"][index]
        view = document["bufferViews"][accessor["bufferView"]]
        kind, width = np.dtype(TYPES[accessor["componentType"]]), WIDTHS[accessor["type"]]
        start, step = view.get("byteOffset", 0) + accessor.get("byteOffset", 0), view.get("byteStride") or kind.itemsize * width
        rows = np.lib.stride_tricks.as_strided(np.frombuffer(buffers[view["buffer"]], np.uint8)[start:], (accessor["count"], kind.itemsize * width), (step, 1))
        return np.ascontiguousarray(rows).view(kind).reshape(accessor["count"], width)

    def matrix(node):
        if "matrix" in node:
            return np.array(node["matrix"], float).reshape(4, 4).T
        x, y, z, w = node.get("rotation", (0, 0, 0, 1))
        turn = np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                         [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                         [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])
        result = np.eye(4)
        result[:3, :3] = turn * np.array(node.get("scale", (1, 1, 1)))
        result[:3, 3] = node.get("translation", (0, 0, 0))
        return result

    triangles = []

    def visit(index, parent):
        node = document["nodes"][index]
        world = parent @ matrix(node)
        if "mesh" in node:
            for part in document["meshes"][node["mesh"]]["primitives"]:
                points = read(part["attributes"]["POSITION"]).astype(float) @ world[:3, :3].T + world[:3, 3]
                order = read(part["indices"]).ravel() if "indices" in part else np.arange(len(points))
                triangles.append(points[order].reshape(-1, 3, 3))
        for child in node.get("children", ()):
            visit(child, world)

    for root in document["scenes"][document.get("scene", 0)]["nodes"]:
        visit(root, np.eye(4))
    return np.concatenate(triangles)


def draw(triangles, scale, pixels_wide, field):
    """Looks down on the model: the front (+Z) is at the top, so +X is on the left."""
    size = pixels_wide * DETAIL
    reach = field * max(scale[0], scale[2]) / 2
    points = triangles * np.array(scale)
    across, along, up = (-points[..., 0] / reach + 1) * size / 2, (-points[..., 2] / reach + 1) * size / 2, points[..., 1]
    assert across.min() >= 0 and across.max() <= size and along.min() >= 0 and along.max() <= size, "The model leaves its field."
    height = np.full((size, size), -np.inf)
    tilt = np.zeros((size, size, 3))
    normals = np.cross(points[:, 1] - points[:, 0], points[:, 2] - points[:, 0])
    lengths = np.linalg.norm(normals, axis=1)
    for x, y, z, normal, length in zip(across, along, up, normals, lengths):
        if length < 1e-12:
            continue
        left, right, top, bottom = int(np.floor(x.min())), int(np.ceil(x.max())) + 1, int(np.floor(y.min())), int(np.ceil(y.max())) + 1
        area = (x[1] - x[0]) * (y[2] - y[0]) - (x[2] - x[0]) * (y[1] - y[0])
        if abs(area) < 1e-9:
            continue
        columns, rows = np.meshgrid(np.arange(left, min(right, size)) + .5, np.arange(top, min(bottom, size)) + .5)
        b = ((columns - x[0]) * (y[2] - y[0]) - (x[2] - x[0]) * (rows - y[0])) / area
        c = ((x[1] - x[0]) * (rows - y[0]) - (columns - x[0]) * (y[1] - y[0])) / area
        value = z[0] + b * (z[1] - z[0]) + c * (z[2] - z[0])
        window = (slice(top, top + rows.shape[0]), slice(left, left + rows.shape[1]))
        inside = (b >= 0) & (c >= 0) & (b + c <= 1) & (value > height[window])
        height[window] = np.where(inside, value, height[window])
        tilt[window] = np.where(inside[..., None], normal / length * (1 if normal[1] >= 0 else -1), tilt[window])
    solid = np.isfinite(height)
    ground = np.where(solid, height, points[..., 1].min() - scale[1])
    edge = np.zeros((size, size), bool)
    limit = scale[1] * .035
    for axis in (0, 1):
        step = np.abs(np.diff(ground, axis=axis)) > limit
        fold = (np.diff(tilt, axis=axis) ** 2).sum(-1) > .18
        found = step | fold
        pad = [(0, 0), (0, 0)]
        pad[axis] = (1, 0)
        edge |= np.pad(found, pad)
    outline = np.zeros((size, size), bool)
    for axis in (0, 1):
        for way in (1, -1):
            outline |= solid & ~np.roll(solid, way, axis)

    def thicker(mask, radius):
        result = mask.copy()
        for dy in range(-radius, radius + 1):
            for dx in range(-radius, radius + 1):
                if dx * dx + dy * dy <= radius * radius:
                    result |= np.roll(mask, (dy, dx), (0, 1))
        return result

    light = np.clip(tilt @ np.array([.35, .85, .4]), 0, 1)
    alpha = np.where(solid, .12 + .2 * light, 0)
    alpha = np.where(thicker(edge & solid, 1) & solid, .7, alpha)
    alpha = np.where(thicker(outline, 4) & thicker(solid, 1), 1, alpha)
    cover = Image.fromarray((alpha * 255).astype(np.uint8)).resize((pixels_wide, pixels_wide), Image.Resampling.BOX)
    pixels = np.array(cover)
    pixels[[0, -1]] = 0
    pixels[:, [0, -1]] = 0
    # Only pixels near the drawing are white. Compressed white blocks would keep a little of their alpha.
    near = np.array(Image.fromarray(pixels).filter(ImageFilter.MaxFilter(17))) > 0
    white = Image.fromarray((near * 255).astype(np.uint8))
    return Image.merge("RGBA", (white, white, white, Image.fromarray(pixels)))


def numbers(text):
    return tuple(float(value) for value in re.findall(r"-?[\d.]+(?=f)", text))


def content():
    """Name of the model and size in metres of every type, as the game has them."""
    game, player = ROOT / "src/ForgeLine.Game", ROOT / "src/ForgeLine.Presentation"
    foot = set(re.findall(r"unit == (\w+)", re.search(r"bool IsInfantry.*", (game / "UnitDefinitions.cs").read_text()).group()))
    for group, member, source, size, catalog in (
            ("unit", "UnitIds", "DirectorateContent.cs", r"VisualScale = new Vector3\(([^)]*)\)", "UnitPresentationCatalog.cs"),
            ("building", "BuildingIds", "BuildingDefinitions.cs", r"Footprint = new BuildingFootprint\(([^)]*)\)", "BuildingPresentationCatalog.cs")):
        names = dict(re.findall(rf"\bAdd\(\s*{member}\.(\w+),\s*\"(\w+)\"", (player / catalog).read_text()))
        blocks = re.split(rf"\bId = {member}\.", (game / source).read_text())[1:]
        for block in blocks:
            kind = re.match(r"\w+", block).group()
            if group == "unit" and kind in foot:
                continue
            width, second, third = numbers(re.search(size, block).group(1))
            yield group, names[kind], (width, second, third) if group == "unit" else (width, third, second)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--preview", type=Path)
    arguments = parser.parse_args()
    models = {}
    for folder in ("units", "buildings"):
        for path in (ROOT / "assets/source" / folder).rglob("*.asset.json"):
            asset = json.loads(path.read_text())
            if asset.get("type") == "mesh":
                models[asset["id"]] = path.parent / asset["source"]
    OUT.mkdir(parents=True, exist_ok=True)
    sprites, sheet = [], []
    for group, name, scale in content():
        for part in ("", ".turret"):
            model = models.get(f"{group}.directorate.{name}{part}")
            if model is None:
                assert part, f"{group}.{name} has no model."
                continue
            image = draw(load(model), scale, *FIELDS[group])
            file = f"{group}_{name}{part.replace('.', '_')}.png"
            image.save(OUT / file, optimize=False)
            sheet.append(((group, name, part), image))
            sprites.append({"id": f"ui.plan.directorate.{group}.{name}{part}", "logicalRole": "plan", "file": file, "width": image.width, "height": image.height,
                            "insets": [0] * 4, "contentPadding": [0] * 4, "scaling": "fixed", "sha256": hashlib.sha256((OUT / file).read_bytes()).hexdigest()})
    (OUT / "plans.catalog.json").write_text(json.dumps({"schemaVersion": 1, "purpose": "unit-plan-authoring-contract",
        "provenance": "Drawn by build/Author-UnitPlans.py from the game models.", "sprites": sprites}, indent=2) + "\n", encoding="utf-8", newline="\n")
    if arguments.preview:
        table = Image.new("RGB", (6 * 210, (len(sheet) + 5) // 6 * 220), "#10171a")
        paint = ImageDraw.Draw(table)
        for index, ((_, name, part), image) in enumerate(sheet):
            x, y = index % 6 * 210 + 10, index // 6 * 220 + 4
            table.paste(Image.new("RGB", image.size, "#a8dcc0"), (x, y), image.getchannel("A"))
            paint.text((x, y + 198), name + part, fill="white")
        table.save(arguments.preview)
    print(f"Drew {len(sprites)} plans.")


if __name__ == "__main__":
    main()
