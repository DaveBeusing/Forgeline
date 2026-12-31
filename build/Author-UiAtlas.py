"""Deterministically pack validated Directorate sources; player consumes compiled containers only."""
import hashlib
import json
from pathlib import Path
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
BASE = ROOT / "assets/source/ui/directorate"
OUT = BASE / "atlas"
SIZE, PAD = 1024, 2


def write(path, data):
    path.write_text(json.dumps(data, indent=2) + "\n", encoding="utf-8", newline="\n")


def place(free, w, h):
    """The lowest place for a sprite in the free rectangles of a page, or nothing. The free rectangles may overlap."""
    best = min(((y, x) for x, y, fw, fh in free if w <= fw and h <= fh), default=None)
    if best is None:
        return None
    y, x = best
    rest = []
    for fx, fy, fw, fh in free:
        if x >= fx + fw or x + w <= fx or y >= fy + fh or y + h <= fy:
            rest.append((fx, fy, fw, fh))
            continue
        rest += [cut for cut in ((fx, fy, x - fx, fh), (x + w, fy, fx + fw - x - w, fh), (fx, fy, fw, y - fy), (fx, y + h, fw, fy + fh - y - h)) if cut[2] > 0 and cut[3] > 0]
    rest = sorted(set(rest))
    free[:] = [a for a in rest if not any(a != b and a[0] >= b[0] and a[1] >= b[1] and a[0] + a[2] <= b[0] + b[2] and a[1] + a[3] <= b[1] + b[3] for b in rest)]
    return x, y


def main():
    OUT.mkdir(exist_ok=True)
    groups = {"core": [], "icons": [], "portraits": []}
    for folder, catalog in [(BASE, "skin.catalog.json"), (BASE / "artwork", "artwork.catalog.json"), (BASE / "symbols", "symbols.catalog.json"), (BASE / "plans", "plans.catalog.json")]:
        for sprite in json.loads((folder / catalog).read_text())["sprites"]:
            if sprite.get("availability", "runtime_required") != "runtime_required":
                continue
            path = folder / sprite["file"]
            assert hashlib.sha256(path.read_bytes()).hexdigest() == sprite["sha256"]
            group = "icons" if sprite.get("logicalRole", "").startswith(("symbol.order_", "symbol.cursor_")) else "core" if folder.name not in ("artwork", "plans") else "portraits" if folder.name == "plans" or sprite["logicalRole"].startswith("portrait.") else "icons"
            groups[group].append((sprite, path))
    pages, sprites, lineage = [], [], []
    for group, entries in groups.items():
        first, images, frees = len(pages), [], []
        for entry, path in sorted(entries, key=lambda e: (-e[0]["height"], e[0]["id"])):
            image = Image.open(path).convert("RGBA")
            w, h = image.size
            assert (w, h) == (entry["width"], entry["height"])
            assert w + PAD * 2 <= SIZE and h + PAD * 2 <= SIZE
            # Tall sprites come first, and small ones fill the gaps that they leave on earlier pages.
            spot, number = None, 0
            for number, free in enumerate(frees):
                spot = place(free, w + PAD * 2, h + PAD * 2)
                if spot is not None:
                    break
            if spot is None:
                number = len(images)
                images.append(Image.new("RGBA", (SIZE, SIZE)))
                frees.append([(0, 0, SIZE, SIZE)])
                pages.append({"id": f"ui.atlas.directorate.{group}.p{number + 1}", "width": SIZE, "height": SIZE, "group": group})
                spot = place(frees[number], w + PAD * 2, h + PAD * 2)
            (x, y), page = spot, images[number]
            # Extrude source boundary pixels, with no color conversion or alpha multiplication.
            page.paste(image, (x + PAD, y + PAD))
            for offset in range(PAD):
                page.paste(image.crop((0, 0, w, 1)), (x + PAD, y + offset))
                page.paste(image.crop((0, h - 1, w, h)), (x + PAD, y + PAD + h + offset))
                page.paste(image.crop((0, 0, 1, h)), (x + offset, y + PAD))
                page.paste(image.crop((w - 1, 0, w, h)), (x + PAD + w + offset, y + PAD))
            for dx, sx in [(0, 0), (PAD + w, w - 1)]:
                for dy, sy in [(0, 0), (PAD + h, h - 1)]:
                    page.paste(image.getpixel((sx, sy)), (x + dx, y + dy, x + dx + PAD, y + dy + PAD))
            inset = lambda values: dict(zip(["left", "top", "right", "bottom"], values))
            hotspot = entry.get("hotspot", [-1, -1])
            density = entry.get("density", 1)
            sprites.append({"id": entry["id"], "page": first + number, "x": x + PAD, "y": y + PAD,
                "width": w, "height": h, "logicalWidth": w / density if density > 1 else w, "logicalHeight": h / density if density > 1 else h, "padding": PAD,
                "insets": inset(entry["insets"]), "contentPadding": inset(entry["contentPadding"]),
                "nineSlice": entry["scaling"] == "nine_slice", "hotspotX": hotspot[0], "hotspotY": hotspot[1]})
            lineage.append({"id": entry["id"], "source": path.relative_to(BASE).as_posix(), "sha256": entry["sha256"]})
        for number, page in enumerate(images, 1):
            name = f"{group}_{number}.png"
            page.save(OUT / name, optimize=False)
            write(OUT / f"{group}_{number}.asset.json", {
                "id": f"ui.atlas.directorate.{group}.p{number}", "type": "texture", "source": name,
                "textureUsage": "displayImage", "textureColorSpace": "linear",
                "textureGenerateMipmaps": False, "textureFormat": "bc7Unorm" if group == "portraits" else "rgba8Unorm",
                **({"textureCompressionQuality": "balanced"} if group == "portraits" else {})})
    # Pages of an earlier run that are not needed any more.
    for old in OUT.glob("*_*.*"):
        if not any(old.name.startswith(page["id"].removeprefix("ui.atlas.directorate.").replace(".p", "_") + ".") for page in pages):
            old.unlink()
    write(OUT / "directorate.skin.json", {"schemaVersion": 1, "pages": pages, "sprites": sprites})
    write(OUT / "directorate.asset.json", {"id": "ui.skin.directorate.compiled", "type": "uiSkin", "source": "directorate.skin.json"})
    write(OUT / "lineage.json", {"schemaVersion": 1, "packing": "lowest free place, by height, then ordinal ID; group isolation; 1024 square RGBA; two-pixel extrusion; mipless", "sources": lineage})
    print(f"Packed {len(sprites)} sprites into {len(pages)} pages; {len(pages) * SIZE * SIZE * 4} decoded bytes.")


if __name__ == "__main__":
    main()
