"""Author text-free Directorate skin primitives (Python + Pillow).

Each editable SVG and PNG is emitted from the same shapes in logical units.
Reference sheets are direction only: no pixels, labels, marks or game values are copied.
This tool is authoring-only; the existing Asset Compiler owns runtime compilation.
"""
import argparse
import hashlib
import json
import math
from pathlib import Path
import re

from PIL import Image, ImageDraw, ImageFont

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT / "assets/source/ui/directorate"
# Source pixels per logical unit, so lines stay sharp on 4K screens and at large interface sizes.
DENSITY = 2


def digest(path):
    return hashlib.sha256(path.read_bytes()).hexdigest()


def palette():
    source = (ROOT / "src/ForgeLine.Presentation/ForgeLineUiPalette.cs").read_text()
    values = {}
    for name, channels in re.findall(r"Vector4 (\w+) = new\(([^)]+)\)", source):
        values[name] = tuple(round(float(c.strip().rstrip("f")) * 255) for c in channels.split(","))
    return values


class Drawing:
    """Emits one shape list twice: as editable SVG and as an antialiased PNG. Shapes use logical units."""
    OVERSAMPLE = 6

    def __init__(self, width, height, density=DENSITY):
        self.density = density
        self.size = (width * density, height * density)
        self.image = Image.new("RGBA", self.size)
        self.svg = [f'<svg xmlns="http://www.w3.org/2000/svg" width="{self.size[0]}" height="{self.size[1]}" viewBox="0 0 {width} {height}">']

    def _paint(self, draw_shapes, color):
        k = self.density * self.OVERSAMPLE
        mask = Image.new("L", tuple(edge * self.OVERSAMPLE for edge in self.size))
        draw_shapes(ImageDraw.Draw(mask), k)
        coverage = mask.resize(self.size, Image.Resampling.BOX)
        layer = Image.new("RGBA", self.size, (*color[:3], 0))
        layer.putalpha(coverage.point(lambda value: round(value * color[3] / 255)))
        self.image.alpha_composite(layer)

    @staticmethod
    def _corners(box, cuts):
        """Outline of a box whose corners are cut by (upper left, upper right, lower right, lower left)."""
        x, y, width, height = box
        r, b = x + width, y + height
        tl, tr, br, bl = cuts
        points = [(x + tl, y), (r - tr, y), (r, y + tr), (r, b - br), (r - br, b), (x + bl, b), (x, b - bl), (x, y + tl)]
        return [point for index, point in enumerate(points) if point != points[index - 1]]

    def fill(self, box, color, cuts=(0, 0, 0, 0)):
        self.polygon(self._corners(box, cuts), color)

    def polygon(self, points, color):
        # Pillow includes the last pixel of a shape, so the far edges end one sample earlier.
        left, top = min(x for x, _ in points), min(y for _, y in points)
        self._paint(lambda draw, k: draw.polygon([(round(x * k) - (x > left), round(y * k) - (y > top))
                                                  for x, y in points], fill=255), color)
        self.svg.append(f'<polygon points="{self._list(points)}" {self._ink("fill", color)}/>')

    def frame(self, box, color, thickness=1, cuts=(0, 0, 0, 0)):
        x, y, width, height = box
        t = thickness
        inner_box = (x + t, y + t, width - 2 * t, height - 2 * t)
        outer = self._corners(box, cuts)
        # A diagonal edge keeps the same thickness as the straight ones.
        inner = self._corners(inner_box, [max(0, cut - t * (2 - math.sqrt(2))) for cut in cuts])

        def shapes(draw, k):
            draw.polygon([(round(px * k) - (px > x), round(py * k) - (py > y)) for px, py in outer], fill=255)
            draw.polygon([(round(px * k) - (px > x + width / 2), round(py * k) - (py > y + height / 2)) for px, py in inner], fill=0)
        self._paint(shapes, color)
        self.svg.append(f'<path d="M{self._list(outer)}Z M{self._list(inner)}Z" fill-rule="evenodd" {self._ink("fill", color)}/>')

    def line(self, points, color, width=1):
        self._paint(lambda draw, k: draw.line([(round(x * k), round(y * k)) for x, y in points],
                                              fill=255, width=round(width * k), joint="curve"), color)
        self.svg.append(f'<polyline points="{self._list(points)}" fill="none" {self._ink("stroke", color)} stroke-width="{width}"/>')

    def ring(self, x, y, radius, color, thickness=0):
        def shapes(draw, k):
            draw.ellipse([(x - radius) * k, (y - radius) * k, (x + radius) * k - 1, (y + radius) * k - 1], fill=255)
            if thickness:
                r = radius - thickness
                draw.ellipse([(x - r) * k, (y - r) * k, (x + r) * k - 1, (y + r) * k - 1], fill=0)
        self._paint(shapes, color)
        if thickness:
            self.svg.append(f'<circle cx="{x}" cy="{y}" r="{radius - thickness / 2}" fill="none" {self._ink("stroke", color)} stroke-width="{thickness}"/>')
        else:
            self.svg.append(f'<circle cx="{x}" cy="{y}" r="{radius}" {self._ink("fill", color)}/>')

    @staticmethod
    def _list(points):
        return " ".join(f"{x:g},{y:g}" for x, y in points)

    @staticmethod
    def _ink(kind, color):
        return f'{kind}="rgb{color[:3]}" {kind}-opacity="{color[3] / 255:.4f}"'


def tint(color, alpha):
    return (*color[:3], round(alpha * 255))


def symbol(d, name, x, y, colors):
    """State picture in a square of 9 units. The shape alone tells the states apart."""
    if name == "active":
        d.polygon([(x + 1.5, y), (x + 8.5, y + 4.5), (x + 1.5, y + 9)], colors["TextPrimary"])
    elif name == "waiting":
        d.ring(x + 4.5, y + 4.5, 4.5, colors["Warning"], 1.25)
        d.line([(x + 4.5, y + 2), (x + 4.5, y + 5), (x + 6.75, y + 5)], colors["Warning"], 1.25)
    elif name == "blocked":
        d.ring(x + 4.5, y + 4.5, 4.5, colors["TextSecondary"], 1.25)
        d.line([(x + 1.6, y + 1.6), (x + 7.4, y + 7.4)], colors["TextSecondary"], 1.25)
    elif name == "failed":
        d.line([(x + .75, y + .75), (x + 8.25, y + 8.25)], colors["Critical"], 2)
        d.line([(x + 8.25, y + .75), (x + .75, y + 8.25)], colors["Critical"], 2)
    elif name == "caution":
        d.polygon([(x + 4.5, y), (x + 9.5, y + 9), (x - .5, y + 9)], colors["Warning"])
        d.fill((x + 4, y + 3, 1, 3), colors["BackgroundDeep"])
        d.fill((x + 4, y + 7, 1, 1), colors["BackgroundDeep"])
    elif name == "ready":
        d.ring(x + 4.5, y + 4.5, 4, colors["Ready"])


def author(name, width, height, kind, colors):
    """Hard edges, one thin line, marks at the corners. Follows docs/MilitaryInterface.md."""
    d = Drawing(width, height)
    line, edge, text = colors["Border"], colors["Edge"], colors["TextPrimary"]
    # The outermost pixel perimeter stays transparent for clean atlas filtering.
    m = 1 / DENSITY
    box = (m, m, width - 2 * m, height - 2 * m)
    right, bottom = width - m, height - m
    if kind == "overlay":
        # Cues live on the edge, so live text and values keep their contrast.
        # The state picture sits in the upper right corner, which never stretches.
        px, py = width - 14, 4
        if name == "hover":
            d.frame(box, edge)
        elif name == "pressed":
            d.frame(box, tint(text, .8), 2)
        elif name == "focus":
            d.frame(box, text, 2)
        elif name == "selected":
            d.frame(box, text)
            d.fill((m, m, 3, height - 2 * m), text)
            symbol(d, "active", px, py, colors)
        elif name == "disabled":
            d.fill(box, tint(colors["BackgroundDeep"], .46))
            symbol(d, "blocked", px, py, colors)
        else:
            picture, color = {"warning": ("caution", "Warning"), "error": ("failed", "Critical"),
                              "pending": ("waiting", "Warning"), "accepted": ("ready", "Ready")}[name]
            d.frame(box, tint(colors[color], .5))
            symbol(d, picture, px, py, colors)
    elif name == "checkmark":
        d.line([(5, 12), (10, 17), (19, 7)], text, 3)
    elif name == "toggle_thumb":
        d.fill((2, 2, width - 4, height - 4), text)
    elif name == "progress_fill":
        # Neutral coverage, multiplied by the semantic bar tint of the renderer.
        d.fill(box, (255, 255, 255, 255))
    elif name in ("progress_track", "slider_track", "scrollbar_track", "toggle_track"):
        d.fill(box, colors["BackgroundDeep"])
        d.frame(box, line)
    elif name in ("slider_thumb", "scrollbar_thumb"):
        d.fill(box, text if name == "slider_thumb" else edge)
    elif name == "separator":
        d.fill((m, 1, width - 2 * m, 1), line)
    elif name in ("portrait", "minimap"):
        d.frame(box, line)
        d.fill((m, m, 11, 2), edge)
        d.fill((m, m, 2, 11), edge)
        d.fill((right - 11, bottom - 2, 11, 2), edge)
        d.fill((right - 2, bottom - 11, 2, 11), edge)
    elif name in ("row", "row_compact"):
        d.fill(box, tint(colors["SurfaceRaised"], .7))
        d.fill((m, height - m - 1, width - 2 * m, 1), line)
    elif name in ("inset", "input", "dropdown", "checkbox"):
        d.fill(box, tint(colors["BackgroundDeep"], .85))
        d.frame(box, line)
    elif name in ("button", "button_compact", "tab"):
        # A soft key belongs to an edge, and a short bright tick shows it.
        d.fill(box, colors["SurfaceRaised"])
        d.frame(box, line)
        d.fill((m, 7, 3, height - 14), edge)
    else:
        cut = 14 if name in ("primary", "dialog") else 8 if name in ("raised", "compact", "banner", "tooltip") else 0
        cuts = (0, cut, 0, cut)
        fill = colors["SurfaceRaised"] if name in ("raised", "tooltip") else colors["Surface"]
        if name == "dialog":
            fill = tint(fill, .97)
        d.fill(box, fill, cuts)
        d.frame(box, line, 1, cuts)
        if cut:
            mark = cut + (4 if cut == 14 else 2)
            d.fill((m, m, mark, 2), edge)
            d.fill((m, m, 2, mark), edge)
            d.fill((right - mark, bottom - 2, mark, 2), edge)
            d.fill((right - 2, bottom - mark, 2, mark), edge)
    return d


SPECS = [
    # family, name, logical width and height, inset, smallest width and height
    ("panel", "primary", 64, 64, 20, 44, 44),
    ("panel", "compact", 48, 48, 12, 28, 28),
    ("panel", "raised", 48, 48, 12, 28, 28),
    ("panel", "inset", 40, 40, 8, 20, 20),
    ("panel", "dialog", 64, 64, 20, 44, 44),
    ("panel", "tooltip", 48, 48, 12, 28, 28),
    ("panel", "portrait", 64, 64, 14, 40, 40),
    ("panel", "minimap", 64, 64, 14, 40, 40),
    ("panel", "resource", 48, 40, 8, 24, 24),
    ("panel", "banner", 64, 40, 12, 28, 28),
    ("control", "button", 64, 40, 8, 28, 28),
    ("control", "button_compact", 48, 28, 8, 24, 24),
    ("control", "tab", 48, 32, 8, 24, 24),
    ("control", "row", 48, 32, 4, 24, 24),
    ("control", "row_compact", 40, 24, 4, 20, 20),
    ("control", "input", 48, 40, 4, 28, 28),
    ("control", "dropdown", 48, 40, 4, 28, 28),
    ("control", "checkbox", 24, 24, 4, 24, 24),
    ("control", "checkmark", 24, 24, 0, 24, 24),
    ("control", "toggle_track", 48, 24, 4, 36, 24),
    ("control", "toggle_thumb", 20, 20, 0, 20, 20),
    ("control", "slider_track", 32, 12, 3, 12, 12),
    ("control", "slider_thumb", 20, 28, 4, 20, 28),
    ("control", "scrollbar_track", 12, 32, 3, 12, 12),
    ("control", "scrollbar_thumb", 12, 32, 3, 12, 16),
    ("control", "separator", 32, 4, 1, 4, 4),
    ("progress", "progress_track", 32, 12, 3, 12, 12),
    ("progress", "progress_fill", 32, 8, 2, 6, 6),
] + [("overlay", name, 64, 40, 15, 32, 32) for name in
     ("hover", "pressed", "focus", "selected", "disabled", "warning", "error", "pending", "accepted")]


def contact_sheet(entries, path):
    # No resampling: all source previews are at native pixel size.
    cell_w, cell_h = 288, 210
    sheet = Image.new("RGB", (cell_w * 4, cell_h * ((len(entries) + 3) // 4)), "#252c2e")
    draw = ImageDraw.Draw(sheet)
    font = ImageFont.load_default()
    for index, entry in enumerate(entries):
        x, y = (index % 4) * cell_w, (index // 4) * cell_h
        draw.text((x + 8, y + 4), entry["id"].removeprefix("ui.skin.directorate."), font=font, fill="white")
        image = Image.open(OUT / entry["file"]).convert("RGBA")
        # Dark/light split exposes black contamination and alpha fringes.
        preview = Image.new("RGBA", image.size, "#11181a")
        ImageDraw.Draw(preview).rectangle((image.width // 2, 0, image.width, image.height), fill="#dad8cf")
        preview.alpha_composite(image)
        sheet.paste(preview.convert("RGB"), (x + 8, y + 26))
    path.parent.mkdir(parents=True, exist_ok=True)
    sheet.save(path)


def state_preview(entries, path):
    """Inspection-only nine-slice composites; never imported by the player."""
    catalog = {entry["id"]: entry for entry in entries}

    k = DENSITY

    def sliced(identifier, size):
        entry = catalog["ui.skin.directorate." + identifier]
        source = Image.open(OUT / entry["file"]).convert("RGBA")
        size = (size[0] * k, size[1] * k)
        left, top, right, bottom = entry["insets"]
        if entry["scaling"] == "fixed":
            assert size == source.size
            return source
        # Like the player, squeeze the corners when a control is smaller than both of them.
        fx, fy = min(1, size[0] / (left + right)), min(1, size[1] / (top + bottom))
        result = Image.new("RGBA", size)
        sx, sy = [0, left, source.width - right, source.width], [0, top, source.height - bottom, source.height]
        dx = [0, round(left * fx), size[0] - round(right * fx), size[0]]
        dy = [0, round(top * fy), size[1] - round(bottom * fy), size[1]]
        for row in range(3):
            for column in range(3):
                region = source.crop((sx[column], sy[row], sx[column + 1], sy[row + 1]))
                target = (dx[column + 1] - dx[column], dy[row + 1] - dy[row])
                if min(target) > 0:
                    result.paste(region.resize(target, Image.Resampling.BILINEAR), (dx[column], dy[row]))
        return result

    sheet = Image.new("RGBA", (780 * k, 760 * k), "#4a5245")
    draw = ImageDraw.Draw(sheet)
    font = ImageFont.load_default(size=14 * k)
    examples = [("READY", []), ("HOVER", ["hover"]), ("PRESSED", ["pressed"]),
                ("ACTIVE", ["selected"]), ("ACTIVE + FOCUS", ["selected", "focus"]),
                ("CAUTION + FOCUS", ["warning", "focus"]),
                ("FAILED", ["error"]), ("WAITING", ["pending"]),
                ("ACCEPTED", ["accepted"]), ("BLOCKED", ["disabled"])]
    for index, (label, states) in enumerate(examples):
        y = 14 + index * 50
        draw.text((12 * k, (y + 10) * k), label, font=font, fill="white")
        for x, grey in [(170, False), (420, True)]:
            button = sliced("control.button", (232, 40))
            for state in states:
                button.alpha_composite(sliced("overlay." + state, (232, 40)))
            ImageDraw.Draw(button).text((17 * k, 11 * k), "Live action", font=font,
                                        fill="#7f8e90" if states == ["disabled"] else "#e9efec")
            if grey:
                alpha = button.getchannel("A")
                button = Image.merge("RGBA", (*[button.convert("L")] * 3, alpha))
            sheet.alpha_composite(button, (x * k, y * k))
        # Small geometry-only checks expose crossed corners without pretending a label fits.
        small = sliced("control.button", (28, 28))
        for state in states:
            small.alpha_composite(sliced("overlay." + state, (28, 28)))
        sheet.alpha_composite(small, (680 * k, (y + 6) * k))
    x = 12
    for identifier, size in [("panel.primary", (230, 90)), ("panel.raised", (150, 60)), ("panel.banner", (150, 40)),
                             ("panel.portrait", (64, 64)), ("panel.minimap", (90, 90))]:
        sheet.alpha_composite(sliced(identifier, size), (x * k, 530 * k))
        x += size[0] + 14
    x = 12
    for identifier, size in [("control.checkbox", (24, 24)), ("control.toggle_track", (48, 24)), ("control.slider_track", (128, 12)),
                             ("control.scrollbar_thumb", (12, 32)), ("progress.progress_track", (128, 12)), ("control.input", (150, 36)),
                             ("control.row", (180, 32))]:
        sheet.alpha_composite(sliced(identifier, size), (x * k, 650 * k))
        x += size[0] + 14
    draw.text((12 * k, 720 * k), "Inspection sheet at twice the logical size. The second column shows the same states in grey.", font=font, fill="white")
    sheet.convert("RGB").save(path)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--preview", type=Path, help="Optional authoring-only contact sheet")
    args = parser.parse_args()
    OUT.mkdir(parents=True, exist_ok=True)
    colors = palette()
    entries = []
    for family, name, width, height, inset, min_w, min_h in SPECS:
        drawing = author(name, width, height, family, colors)
        stem = f"{family}_{name}"
        png, svg = OUT / f"{stem}.png", OUT / f"{stem}.svg"
        drawing.image.save(png, optimize=False)
        svg.write_text("\n".join(drawing.svg + ["</svg>", ""]), encoding="utf-8", newline="\n")
        asset_id = f"ui.skin.directorate.{family}.{name}"
        metadata = {"id": asset_id, "type": "texture", "source": png.name,
                    "textureUsage": "displayImage", "textureColorSpace": "linear",
                    "textureGenerateMipmaps": False, "textureFormat": "rgba8Unorm"}
        (OUT / f"{stem}.asset.json").write_text(json.dumps(metadata, indent=2) + "\n", encoding="utf-8")
        entries.append({"id": asset_id, "file": png.name, "editableSource": svg.name,
                        "width": width * DENSITY, "height": height * DENSITY, "density": DENSITY, "insets": [inset * DENSITY] * 4,
                        "contentPadding": [0] * 4 if name in ("separator", "progress_fill") else [max(inset, 6) * DENSITY] * 4,
                        "minimumSize": [min_w * DENSITY, min_h * DENSITY],
                        "scaling": "fixed" if inset == 0 else "nine_slice",
                        "edgePolicy": "stretch", "centerPolicy": "stretch",
                        "alphaMode": "straight", "sha256": digest(png), "editableSha256": digest(svg)})
    catalog = {"schemaVersion": 1, "purpose": "ui-skin-authoring-contract",
               "runtimeLoader": "none; compile textures through the existing Asset Compiler",
               "referenceCatalog": "assets/reference/ui/directorate/catalog.json",
               "provenance": "Independent vector redraw informed by the reference styling; no reference pixels copied.",
               "rightsEvidence": "Reference catalog records not_recorded; no additional license or redistribution permission asserted.",
               "reviewStatus": "pending_human_review",
               "paletteSource": "src/ForgeLine.Presentation/ForgeLineUiPalette.cs",
               "sprites": entries,
               "states": {"normal": [], **{name: [f"ui.skin.directorate.overlay.{name}"] for name in
                          ("hover", "pressed", "focus", "selected", "disabled", "warning", "error", "pending", "accepted")},
                          "rejected": ["ui.skin.directorate.overlay.error"]},
               "compositionOrder": ["base", "hover_or_pressed", "selected", "semantic_status", "focus", "disabled", "live_text"],
               "disabledSuppresses": ["hover", "pressed", "pending", "accepted"],
               "futureControls": ["input", "dropdown", "checkbox", "toggle", "slider", "scrollbar"],
               "notes": ["Control glyphs and live labels are separate; dropdown needs a semantic chevron.",
                         "Normal means the base sprite with no overlay; focus and selected may coexist.",
                         "Do not scale below minimumSize; choose compact variants or relayout.",
                         "All catalog sizes are source pixels; density is source pixels per logical unit.",
                         "Bounds are the full PNG; the outermost pixel perimeter is transparent.",
                         "Atlas extrusion, renderer mapping and consumer integration are subsequent work."]}
    (OUT / "skin.catalog.json").write_text(json.dumps(catalog, indent=2) + "\n", encoding="utf-8")
    if args.preview:
        contact_sheet(entries, args.preview)
        state_preview(entries, args.preview.with_name(args.preview.stem + "-states.png"))
    print(f"Authored {len(entries)} text-free RGBA PNGs, editable SVGs and texture definitions.")


if __name__ == "__main__":
    main()
