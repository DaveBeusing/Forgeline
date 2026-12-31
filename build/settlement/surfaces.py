"""Paint the settlement atlas: walls, roofs, vehicles, crops and foliage.

Every cell is drawn from a fixed seed with NumPy. No photo, scan or outside texture is used.
"""
import zlib
import numpy as np
from PIL import Image

GRID = 16            # cells per side
CELL = 128           # final pixels per cell
SCALE = 2            # cells are painted at twice the size
SIDE = CELL * SCALE
GUTTER = 6           # final pixels around a cell that the geometry never samples

WALLS = {
    # name: (kind, base colour, trim colour)
    'plaster_cream': ('plaster', (196, 180, 146), (226, 218, 200)),
    'plaster_white': ('plaster', (198, 196, 188), (120, 96, 72)),
    'plaster_ochre': ('plaster', (172, 142, 96), (222, 208, 182)),
    'plaster_blue': ('plaster', (128, 144, 152), (214, 214, 208)),
    'brick_red': ('brick', (138, 74, 56), (206, 198, 184)),
    'brick_yellow': ('brick', (172, 146, 100), (196, 188, 172)),
    'panel_grey': ('panel', (152, 152, 146), (206, 206, 200)),
    'panel_beige': ('panel', (176, 164, 134), (198, 190, 172)),
    'wood_dark': ('wood', (84, 66, 50), (178, 168, 148)),
    'wood_red': ('wood', (108, 54, 46), (200, 192, 178)),
    'sheet_grey': ('sheet', (140, 144, 144), (94, 98, 100)),
    'sheet_blue': ('sheet', (88, 112, 132), (72, 78, 84)),
    'sheet_rust': ('sheet', (142, 98, 68), (90, 74, 62)),
}
# The walls of a dry country. Their cells follow all others.
DRY_WALLS = {
    'clay': ('plaster', (184, 148, 106), (150, 112, 76)),
    'lime': ('plaster', (214, 202, 178), (112, 132, 138)),
    'sandstone': ('brick', (188, 158, 116), (206, 186, 150)),
}
# Large churches. Their windows fill a whole bay, so they have cells of their own.
CHURCH_WALLS = {
    'gothic': ((104, 98, 88), (132, 125, 112)),
    'tuff': ((178, 160, 126), (202, 190, 164)),
}
CHURCH_PARTS = ('plain', 'window', 'tracery', 'trim')
WALL_PARTS = ('plain', 'window', 'window_dark', 'door')
SURFACES = (
    'roof_tile_red', 'roof_tile_brown', 'roof_slate', 'roof_sheet', 'roof_sheet_rust', 'roof_bitumen', 'roof_gravel',
    'concrete', 'stone', 'brick_bare', 'timber', 'metal', 'metal_rust', 'glass', 'shopfront', 'roller_door',
    'paint_red', 'paint_white', 'paint_blue', 'paint_green', 'paint_yellow', 'paint_burnt', 'rubber', 'lamp',
    'leaf_green', 'leaf_olive', 'leaf_gold', 'leaf_rust', 'bark', 'wheat', 'crop', 'furrow', 'hay', 'rubble',
    'interior', 'floorboards', 'awning_red', 'awning_green', 'glass_wall', 'container_rib')

CELLS = {f'{wall}.{part}': row * 4 + column
         for row, wall in enumerate(WALLS) for column, part in enumerate(WALL_PARTS)}
CELLS |= {name: len(WALLS) * 4 + index for index, name in enumerate(SURFACES)}
# Later cells follow the earlier ones, so no model has to be written again when the atlas grows.
ADDITIONS = (
    *(f'{wall}.trim' for wall in WALLS), *(f'{wall}.worn' for wall in WALLS),
    'roof_tile_red_worn', 'roof_tile_brown_worn', 'roof_slate_worn', 'roof_sheet_worn', 'roof_bitumen_worn', 'roof_tile_grey',
    'shutter_green', 'shutter_blue', 'shutter_brown', 'door_green', 'door_blue', 'door_brown', 'door_steel',
    'pane_broken', 'pane_boarded', 'pane_blind', 'gutter', 'grille', 'sign_red', 'sign_blue', 'sign_green', 'sign_yellow',
    'cloth_white', 'cloth_red', 'cloth_blue', 'firewood', 'soil', 'sand', 'greenhouse', 'mesh_wire', 'clock', 'louvre',
    'pumpkin', 'canvas', *(f'{wall}.{part}' for wall in DRY_WALLS for part in (*WALL_PARTS, 'trim', 'worn')), 'roof_clay', 'dome',
    *(f'{wall}.{part}' for wall in CHURCH_WALLS for part in CHURCH_PARTS), 'glass_vault', 'roof_lead', 'steel_green')
CELLS |= {name: len(CELLS) + index for index, name in enumerate(ADDITIONS)}
# Which fine surface covers a cell: paint, metal, concrete, brick, wood, fabric and rubber. Glass, leaves, crops and loose ground have none.
FINE = dict(plaster='c', panel='c', concrete='c', stone='c', interior='c', rubble='c', brick='b', roof_tile='b', roof_slate='b', wood='w', timber='w',
            floorboards='w', shutter='w', door='w', firewood='w', bark='w', pane_boarded='w', sheet='p', roof_sheet='p', container='p', paint='p', shopfront='p',
            roller='p', sign='p', louvre='p', door_steel='p', gutter='m', metal='m', gothic='c', tuff='c', steel_green='p', roof_lead='p', grille='m', awning='f', cloth='f', roof_bitumen='r', rubber='r')


def fine_rows():
    """The fine surface of every cell for the material, one row of the atlas per text."""
    rows = [['-'] * GRID for _ in range(GRID)]
    for name, index in CELLS.items():
        found = [prefix for prefix in FINE if name.startswith(prefix)]
        if found: rows[index // GRID][index % GRID] = FINE[max(found, key=len)]
    return [''.join(row) for row in rows]


if len(CELLS) > GRID * GRID:
    raise ValueError('Settlement atlas is full')


def uv_rect(name):
    row, column = divmod(CELLS[name], GRID)
    inset = GUTTER / CELL
    return ((column + inset) / GRID, (row + inset) / GRID, (column + 1 - inset) / GRID, (row + 1 - inset) / GRID)


class Cell:
    """Colour, height (metres), roughness, metalness and occlusion of one cell."""

    def __init__(self, name, colour, rough=.85, metal=0.):
        self.rng = np.random.default_rng(zlib.crc32(name.encode()))
        self.colour = np.ones((SIDE, SIDE, 3)) * np.array(colour) / 255
        self.height = np.zeros((SIDE, SIDE))
        self.rough = np.full((SIDE, SIDE), rough)
        self.metal = np.full((SIDE, SIDE), metal)
        self.occlusion = np.ones((SIDE, SIDE))
        self.y, self.x = np.mgrid[0:SIDE, 0:SIDE] / SIDE   # y grows downwards

    def noise(self, frequency, octaves=3):
        """Smooth periodic noise in [-1, 1]."""
        total, weight = np.zeros((SIDE, SIDE)), 0
        for octave in range(octaves):
            n = min(frequency * 2 ** octave, SIDE // 2)
            grid = self.rng.uniform(-1, 1, (n, n))
            u, v = self.x * n, self.y * n
            i, j = u.astype(int) % n, v.astype(int) % n
            fu, fv = u % 1, v % 1
            fu, fv = fu * fu * (3 - 2 * fu), fv * fv * (3 - 2 * fv)
            a = grid[j, i] * (1 - fu) + grid[j, (i + 1) % n] * fu
            b = grid[(j + 1) % n, i] * (1 - fu) + grid[(j + 1) % n, (i + 1) % n] * fu
            total += (a * (1 - fv) + b * fv) * .5 ** octave
            weight += .5 ** octave
        return total / weight

    def shade(self, factor):
        self.colour *= np.asarray(factor)[..., None]

    def blend(self, mask, colour):
        mask = np.clip(mask, 0, 1)[..., None]
        self.colour = self.colour * (1 - mask) + np.array(colour) / 255 * mask

    def box(self, x0, y0, x1, y1):
        return ((self.x >= x0) & (self.x < x1) & (self.y >= y0) & (self.y < y1)).astype(float)

    def patch(self, area, colour, height=None, rough=None, metal=None):
        self.blend(area, colour)
        on = area > .5
        for field, value in ((self.height, height), (self.rough, rough), (self.metal, metal)):
            if value is not None:
                field[on] = value


def weather(cell, strength=.12):
    cell.shade(1 + strength * cell.noise(4, 4) + .04 * cell.noise(48, 1))


def bricks(cell, columns, rows, mortar=(168, 160, 148), depth=.012):
    v = cell.y * rows
    row = v.astype(int)
    u = cell.x * columns + (row % 2) * .5
    tone = cell.rng.uniform(.78, 1.18, (rows, columns))[row % rows, u.astype(int) % columns]
    cell.shade(tone)
    joint = (np.minimum(v % 1, 1 - v % 1) < .09) | (np.minimum(u % 1, 1 - u % 1) < .04)
    cell.blend(joint * .8, mortar)
    cell.height += np.where(joint, -depth, 0)


def wall_base(name):
    kind, colour, _ = (WALLS | DRY_WALLS)[name]
    cell = Cell(name, colour)
    if kind == 'plaster':
        weather(cell, .09)
        fallen = np.clip((cell.noise(3, 3) - .42) * 9, 0, 1)
        cell.blend(fallen * .75, (128, 100, 80))
        cell.height -= fallen * .015
    elif kind == 'brick':
        if name == 'sandstone':
            bricks(cell, 5, 9, (150, 128, 96), .02)
        else:
            bricks(cell, 12, 36)
        weather(cell, .1)
    elif kind == 'panel':
        weather(cell, .07)
        seam = (cell.x < .012) | (cell.x > .988) | (cell.y < .014) | (cell.y > .986)
        cell.blend(seam * .75, (74, 72, 68))
        cell.height += np.where(seam, -.03, 0)
        streak = np.clip(cell.noise(9, 2) * .5 + .1, 0, 1) * (1 - cell.y)
        cell.shade(1 - .28 * streak)
    elif kind == 'wood':
        boards = (cell.x * 14).astype(int)
        cell.shade(cell.rng.uniform(.75, 1.2, 14)[boards])
        gap = (cell.x * 14) % 1 < .1
        cell.shade(np.where(gap, .45, 1) * (1 + .1 * cell.noise(30, 2)))
        cell.height += np.where(gap, -.02, 0)
    else:
        wave = np.sin(cell.x * 2 * np.pi * 12)
        cell.height += .02 * wave
        cell.shade(1 + .1 * wave)
        weather(cell, .08)
        rust = np.clip((cell.noise(5, 4) - .2) * 4, 0, 1) * (.9 if 'rust' in name else .3)
        cell.blend(rust, (112, 66, 42))
        cell.rough[:] = .55 + .35 * rust
        cell.metal[:] = .5 * (1 - rust)
    # Dirt washes down from the eaves and splashes up from the ground on every storey.
    cell.shade(1 - .1 * np.clip((cell.y - .86) * 7, 0, 1))
    return cell


def wear(cell, kind):
    """Damp, soot and the layer below the surface. Each material ages in its own way."""
    if kind == 'plaster':
        fallen = np.clip((cell.noise(3, 4) + .3 * (cell.y - .5) - .12) * 12, 0, 1)
        rows, columns = 40, 13
        row = (cell.y * rows).astype(int)
        joint = (cell.y * rows % 1 < .16) | ((cell.x * columns + row % 2 * .5) % 1 < .07)
        below = np.where(joint[..., None], (150, 140, 126), (134, 78, 58))
        mask = fallen[..., None]
        cell.colour = cell.colour * (1 - mask) + below / 255 * mask
        cell.height -= fallen * (.025 + .008 * joint)
    elif kind == 'brick':
        salt = np.clip((cell.noise(3, 3) - .1) * 3, 0, 1)
        cell.blend(salt * .45, (178, 168, 154))
        missing = np.clip((cell.noise(9, 2) - .5) * 12, 0, 1)
        cell.blend(missing * .8, (70, 48, 40))
        cell.height -= missing * .03
    elif kind == 'panel':
        crack = np.abs(cell.noise(3, 4)) < .022
        cell.blend(crack * .75, (62, 58, 54))
        cell.height -= crack * .02
        spall = np.clip((cell.noise(4, 3) - .42) * 12, 0, 1)
        cell.blend(spall * .8, (120, 112, 100))
        bars = spall * (np.abs(cell.x * 8 % 1 - .5) < .05)
        cell.blend(bars * .9, (118, 66, 40))
        cell.height -= spall * .03
    elif kind == 'wood':
        grey = np.clip(cell.noise(4, 3) + .35, 0, 1)
        cell.blend(grey * .55, (120, 114, 104))
        gone = (cell.rng.random(14) < .16)[(cell.x * 14).astype(int)] * (cell.y > .35)
        cell.blend(gone * .9, (24, 22, 20))
    else:
        rust = np.clip((cell.noise(5, 4) + .1) * 3, 0, 1)
        cell.blend(rust * .85, (116, 66, 40))
        cell.rough[:] = np.maximum(cell.rough, .55 + .35 * rust)
        cell.metal *= 1 - rust
        dent = cell.noise(3, 2)
        cell.height += .02 * dent
    run = np.clip(cell.noise(12, 2) + .15, 0, 1) * np.clip(1.1 - cell.y * 1.2, 0, 1)
    cell.shade(1 - .3 * run)
    damp = np.clip((cell.y - .72) * 3.2 + .35 * cell.noise(6, 2), 0, 1)
    cell.blend(damp * .4, (74, 76, 60))


def opening(cell, x0, y0, x1, y1, trim, glass, bars, broken=False):
    border = .035
    cell.patch(cell.box(x0 - border, y0 - border, x1 + border, y1 + border), trim, .03, .8, 0)
    cell.patch(cell.box(x0 - .06, y1 + .02, x1 + .06, y1 + .055), [c * .9 for c in trim], .07, .8, 0)
    area = cell.box(x0, y0, x1, y1)
    cell.patch(area, glass, -.09, .16 if not broken else .9, 0)
    sky = np.clip((y1 - cell.y) / (y1 - y0), 0, 1)
    if not broken:
        cell.colour += (area * sky * .1 * (1 + .6 * cell.noise(3, 2)))[..., None] * np.array([.8, 1, 1.15])
        curtain = area * (cell.noise(6, 1) > .25) * (abs(cell.x - (x0 + x1) / 2) > (x1 - x0) * .27)
        cell.blend(curtain * .4, (190, 182, 166))
    cell.occlusion[area > .5] = .6
    for bar in range(1, bars):
        x = x0 + (x1 - x0) * bar / bars
        cell.patch(cell.box(x - .012, y0, x + .012, y1), trim, 0, .7, 0)
    cell.patch(cell.box(x0, y0 + (y1 - y0) * .32, x1, y0 + (y1 - y0) * .32 + .02), trim, 0, .7, 0)
    # The lintel throws a little shade on the glass.
    cell.shade(1 - .45 * area * np.clip(1 - (cell.y - y0) / .09, 0, 1))


def wall_cell(name, part):
    kind, _, trim = (WALLS | DRY_WALLS)[name]
    if part == 'trim':
        cell = Cell(f'{name}.trim', trim, .8)
        weather(cell, .08)
        cell.shade(1 - .22 * np.clip(cell.noise(7, 2) - .1, 0, 1))
        return cell
    cell = wall_base(name)
    if part == 'worn':
        wear(cell, kind)
        return cell
    wide = kind in ('panel', 'sheet')
    x0, x1 = (.2, .8) if wide else (.29, .71)
    if part == 'window':
        opening(cell, x0, .22, x1, .7, trim, (38, 48, 56), 3 if wide else 2)
    elif part == 'window_dark':
        opening(cell, x0, .22, x1, .7, trim, (14, 14, 15), 3 if wide else 2, broken=True)
        soot = cell.box(x0 - .1, 0, x1 + .1, .24) * np.clip(.35 + cell.noise(5, 3), 0, 1) * cell.y * 3.4
        cell.blend(soot * .65, (30, 27, 25))
    elif part == 'door':
        cell.patch(cell.box(.29, .2, .71, 1), trim, .03, .8, 0)
        cell.patch(cell.box(.33, .24, .67, .98), (92, 68, 48) if kind != 'sheet' else (70, 76, 82), -.05, .6, 0)
        for y in (.32, .64):
            cell.patch(cell.box(.39, y, .61, y + .24), (74, 54, 38) if kind != 'sheet' else (56, 62, 68), -.07, .6, 0)
        cell.patch(cell.box(.62, .6, .645, .63), (190, 180, 150), 0, .3, .9)
    return cell


def church_cell(name, part):
    """Weathered stone with one window for a whole bay. Gothic windows are pointed, the older ones round."""
    colour, trim = CHURCH_WALLS[name]
    cell = Cell(f'{name}.{part}', trim if part == 'trim' else colour)
    pointed = name == 'gothic'
    if part != 'trim':
        bricks(cell, 8, 18, tuple(c * .8 for c in colour), .015)
    weather(cell, .14)
    # Rain washes the edges and leaves soot below them.
    soot = np.clip(cell.noise(10, 3) + .15, 0, 1) * np.clip(1.1 - cell.y, 0, 1)
    cell.shade(1 - (.5 if pointed else .25) * soot)
    if part in ('plain', 'trim'):
        if part == 'plain' and pointed:
            # Blind tracery: thin ribs that end in pointed arches.
            u = cell.x * 4 % 1
            rib = np.minimum(u, 1 - u) < .07
            cell.blend(rib * .55, trim)
            cell.height += np.where(rib, .05, 0)
        return cell
    # The cell covers a bay that is much higher than wide, so arches and circles are drawn flat.
    tall = 2.4 if pointed else 1.7
    x0, x1, top, low = (.14, .86, .05, .95) if part == 'window' else (.24, .76, .12, .9)

    def light(left, right, crown, foot, grow=0.):
        """The inside of an arch, grown on all sides."""
        half, middle = (right - left) / 2, (left + right) / 2
        across = np.abs(cell.x - middle) / half
        arch = np.sqrt(np.clip(4 - (across + 1) ** 2, 0, None)) if pointed else np.sqrt(np.clip(1 - across ** 2, 0, None))
        springing = crown + half * (np.sqrt(3) if pointed else 1) / tall
        across = np.abs(cell.x - middle) - grow
        return ((across < half) & (cell.y > springing - half * arch / tall - grow * (1.4 if pointed else 1) / tall) & (cell.y < foot + grow / tall)).astype(float)
    cell.patch(light(x0, x1, top, low, .07), trim, .07, .85, 0)
    whole = light(x0, x1, top, low)
    cell.patch(whole, (30, 34, 42), -.1, .3, 0)
    count = (4 if part == 'window' else 2) if pointed else 1 if part == 'window' else 2
    if count > 1:
        # Stone fills the arch. Narrow lights with a circle above each pair leave holes in it.
        cell.patch(whole, trim, -.02, .85, 0)
        wide, bar = (x1 - x0) / count, .018
        crown = top + (x1 - x0) * (.95 if pointed else .35) / tall
        for k in range(count):
            cell.patch(light(x0 + wide * k + bar, x0 + wide * (k + 1) - bar, crown, low - .01) * whole, (30, 34, 42), -.1, .3, 0)
        circles = [((x0 + x1) / 2, top + (x1 - x0) * .52 / tall, (x1 - x0) * .19)] if pointed else []
        if count == 4:
            circles += [((x0 + x1) / 2 + side * wide, crown - wide * .1 / tall, wide * .42) for side in (-1, 1)]
        for x, y, radius in circles:
            cell.patch((np.hypot(cell.x - x, (cell.y - y) * tall) < radius).astype(float) * whole, (30, 34, 42), -.1, .3, 0)
    glass = (cell.height < -.09).astype(float)
    tint = np.clip(cell.noise(14, 2), 0, 1) * glass
    cell.blend(tint * .35, (96, 70, 62))
    cell.occlusion[glass > .5] = .6
    return cell


def roof(name, cell):
    if 'tile' in name or 'slate' in name:
        rows, columns = (14, 18) if 'tile' in name else (18, 14)
        v = cell.y * rows
        row = v.astype(int)
        u = cell.x * columns + (row % 2) * .5
        cell.shade(cell.rng.uniform(.7, 1.2, (rows, columns))[row, u.astype(int) % columns])
        cell.height += .02 * (v % 1) + (.012 * np.sin((u % 1) * np.pi) if 'tile' in name else 0)
        cell.shade(np.where(v % 1 < .14, .55, 1) * np.where(u % 1 < .07, .75, 1))
        moss = np.clip((cell.noise(4, 4) - .3) * 3, 0, 1)
        cell.blend(moss * .4, (84, 88, 58))
    elif 'sheet' in name:
        wave = np.sin(cell.x * 2 * np.pi * 16)
        cell.height += .02 * wave
        cell.shade(1 + .12 * wave)
        lap = (cell.y * 3 % 1) < .03
        cell.shade(np.where(lap, .6, 1))
        rust = np.clip((cell.noise(4, 4) - (-.05 if 'rust' in name else .35)) * 3, 0, 1)
        cell.blend(rust * .85, (120, 72, 46))
        cell.rough[:] = .5 + .4 * rust
        cell.metal[:] = .55 * (1 - rust)
    elif name == 'roof_bitumen':
        weather(cell, .16)
        cell.shade(np.where((cell.x * 3 % 1) < .02, .6, 1))
        puddle = np.clip((cell.noise(3, 2) - .35) * 5, 0, 1)
        cell.shade(1 - .3 * puddle)
        cell.rough[:] = .9 - .4 * puddle
    else:
        grain = cell.noise(90, 1)
        cell.shade(1 + .22 * grain + .08 * cell.noise(4, 3))
        cell.height += .01 * grain


def worn_roof(name):
    """Missing and replaced pieces, moss and stains on the same roof."""
    cell = surface_cell(name)
    if 'tile' in name or 'slate' in name:
        rows, columns = (14, 18) if 'tile' in name else (18, 14)
        row = (cell.y * rows).astype(int)
        column = ((cell.x * columns + (row % 2) * .5) % columns).astype(int)
        draw = cell.rng.random((rows, columns))[row, column]
        cell.blend((draw < .07) * .95, (34, 28, 24))
        cell.height -= (draw < .07) * .03
        cell.blend((draw > .93) * .7, (176, 128, 98) if 'tile' in name else (112, 116, 120))
        cell.blend(np.clip((cell.noise(3, 4) - .02) * 3, 0, 1) * .6, (82, 90, 54))
    elif 'sheet' in name:
        rust = np.clip((cell.noise(4, 4) + .02) * 3, 0, 1)
        cell.blend(rust * .9, (116, 66, 40))
        cell.rough[:] = np.maximum(cell.rough, .5 + .4 * rust)
        cell.metal *= 1 - rust
        patch = cell.box(.55, .3, .85, .62)
        cell.blend(patch * .8, (152, 156, 156))
    else:
        for x0, y0, x1, y1 in ((.1, .15, .45, .4), (.5, .55, .92, .8)):
            cell.blend(cell.box(x0, y0, x1, y1) * .7, (44, 44, 46))
            cell.height += cell.box(x0, y0, x1, y1) * .015
        cell.blend(np.clip((cell.noise(4, 3) - .15) * 4, 0, 1) * .5, (86, 90, 62))
    return cell


def letters(cell, colour):
    """Marks that read as lettering from a distance without being words."""
    x = .12
    while x < .84:
        width = cell.rng.uniform(.03, .06)
        cell.patch(cell.box(x, .32, x + width * .35, .7), colour, .015)
        top = cell.rng.uniform(.32, .55)
        cell.patch(cell.box(x, top, x + width, top + .1), colour, .015)
        x += width + (.02 if cell.rng.random() < .8 else .07)


def addition(name):
    if name.partition('.')[0] in CHURCH_WALLS:
        return church_cell(*name.split('.'))
    if name.endswith('_worn'):
        return worn_roof(name[:-5])
    colours = {
        'roof_tile_grey': (104, 104, 104), 'shutter_green': (62, 88, 66), 'shutter_blue': (70, 92, 116), 'shutter_brown': (98, 66, 44),
        'door_green': (54, 78, 58), 'door_blue': (58, 78, 102), 'door_brown': (94, 62, 42), 'door_steel': (96, 102, 106),
        'pane_broken': (12, 12, 14), 'pane_boarded': (120, 96, 68), 'pane_blind': (176, 170, 154), 'gutter': (118, 120, 118),
        'grille': (72, 76, 78), 'sign_red': (142, 46, 38), 'sign_blue': (48, 78, 122), 'sign_green': (52, 96, 66),
        'sign_yellow': (188, 150, 62), 'cloth_white': (212, 210, 202), 'cloth_red': (160, 62, 54), 'cloth_blue': (92, 118, 152),
        'firewood': (92, 68, 46), 'soil': (78, 60, 44), 'sand': (184, 164, 122), 'greenhouse': (150, 168, 164),
        'mesh_wire': (92, 94, 92), 'clock': (196, 190, 172), 'louvre': (76, 66, 54), 'pumpkin': (204, 108, 34), 'canvas': (118, 112, 82),
        'roof_clay': (190, 160, 118), 'dome': (74, 128, 132), 'glass_vault': (92, 112, 118),
        'roof_lead': (98, 106, 104), 'steel_green': (86, 112, 98)}
    cell = Cell(name, colours[name])
    if name == 'roof_tile_grey':
        roof(name, cell)
    elif name.startswith('shutter_') or name == 'louvre':
        n = 16
        cell.shade(np.where((cell.y * n) % 1 < .3, .55, 1))
        cell.height += .01 * ((cell.y * n) % 1)
        frame = 1 - cell.box(.1, .06, .9, .94)
        cell.patch(np.maximum(frame, cell.box(0, .47, 1, .53)), colours[name], .02)
        weather(cell, .1)
    elif name.startswith('door_'):
        weather(cell, .07)
        if name == 'door_steel':
            cell.metal[:] = .4
            cell.rough[:] = .5
            cell.shade(np.where(np.abs(cell.x - .5) < .01, .4, 1))
        for y0, y1 in ((.08, .42), (.5, .92)):
            for x0, x1 in ((.12, .46), (.54, .88)):
                cell.patch(cell.box(x0, y0, x1, y1), [c * .78 for c in colours[name]], -.02)
        cell.patch(cell.box(.86, .46, .93, .5), (190, 180, 150), .02, .3, .9)
    elif name == 'pane_broken':
        cell.rough[:] = .9
        for _ in range(9):
            a = cell.rng.uniform(0, 2 * np.pi)
            u, v = (cell.x - .5) * np.cos(a) + (cell.y - .5) * np.sin(a), -(cell.x - .5) * np.sin(a) + (cell.y - .5) * np.cos(a)
            shard = (u > .26 + np.abs(v) * cell.rng.uniform(1, 2.4)).astype(float)
            cell.patch(shard, (74, 92, 102), 0, .14, 0)
        for x in (0, .48, .96):
            cell.patch(cell.box(x, 0, x + .04, 1), (92, 84, 72), .02, .8, 0)
    elif name == 'pane_boarded':
        n = 5
        cell.shade(cell.rng.uniform(.7, 1.15, n)[(cell.y * n).astype(int)] * (1 + .15 * cell.noise(24, 2)))
        gap = (cell.y * n) % 1 < .12
        cell.blend(gap * .9, (18, 17, 16))
        cell.height -= gap * .04
    elif name == 'pane_blind':
        cell.shade(np.where((cell.y * 14) % 1 < .25, .72, 1))
        cell.patch(cell.box(0, .78, 1, 1), (38, 48, 56), 0, .16, 0)
        cell.patch(cell.box(.48, 0, .52, 1), (206, 200, 186), .02)
    elif name == 'gutter':
        weather(cell, .14)
        cell.rough[:], cell.metal[:] = .5, .5
    elif name == 'grille':
        wave = np.sin(cell.y * 2 * np.pi * 14)
        cell.shade(1 + .5 * wave)
        cell.height += .02 * wave
        cell.rough[:], cell.metal[:] = .5, .5
    elif name.startswith('sign_'):
        weather(cell, .06)
        cell.rough[:] = .5
        letters(cell, (226, 220, 202) if name != 'sign_yellow' else (52, 44, 34))
    elif name == 'pumpkin':
        # Ribs from the stem to the ground, one cell is one side of the fruit.
        rib = np.abs(((cell.x * 3) % 1) - .5) * 2
        cell.shade(.72 + .36 * np.sqrt(np.clip(1 - rib ** 2, 0, 1)))
        cell.shade(1 + .10 * cell.noise(9))
        cell.height -= .012 * rib ** 3
        cell.rough[:] = .55
    elif name == 'roof_clay':
        weather(cell, .1)
        crack = np.abs(cell.noise(5, 4)) < .02
        cell.blend(crack * .5, (132, 104, 72))
        cell.height -= crack * .006
    elif name == 'dome':
        # Glazed tiles in rings, some of them pale or gone.
        rows, columns = 9, 9
        row = (cell.y * rows).astype(int)
        draw = cell.rng.random((rows, columns))[row, ((cell.x * columns + row % 2 * .5) % columns).astype(int)]
        cell.shade(.86 + .28 * draw)
        cell.blend((draw > .93) * .8, (186, 168, 132))
        cell.blend(((cell.y * rows) % 1 < .08) * .6, (52, 84, 88))
        cell.rough[:] = .42
    elif name == 'glass_vault':
        # Dirty glass between slim bars, brighter towards the ridge.
        weather(cell, .16)
        cell.rough[:] = .22
        cell.blend(np.clip(cell.noise(5, 3), 0, 1) * .5, (52, 62, 66))
        bars = ((cell.x * 6) % 1 < .09) | ((cell.y * 3) % 1 < .07)
        cell.patch(bars.astype(float), (70, 86, 78), .03, .6, .2)
    elif name == 'roof_lead':
        weather(cell, .14)
        seam = (cell.x * 5) % 1 < .08
        cell.shade(np.where(seam, .7, 1))
        cell.height += np.where(seam, .03, 0)
        cell.blend(np.clip((cell.noise(6, 3) - .1) * 2, 0, 1) * .4, (128, 146, 134))
        cell.rough[:], cell.metal[:] = .6, .3
    elif name == 'steel_green':
        weather(cell, .1)
        rust = np.clip((cell.noise(6, 4) - .3) * 4, 0, 1)
        cell.blend(rust * .7, (112, 70, 48))
        cell.rough[:], cell.metal[:] = .55, .3
    elif name == 'canvas':
        cell.shade(1 + .10 * cell.noise(6, 4) - .10 * (np.abs(((cell.x * 4) % 1) - .5) > .47))
        cell.height += .004 * cell.noise(60, 1)
        cell.rough[:] = .92
    elif name.startswith('cloth_'):
        fold = np.sin(cell.x * 2 * np.pi * 5 + cell.noise(3, 2) * 2)
        cell.shade(1 + .12 * fold)
        cell.height += .02 * fold
        if name == 'cloth_blue':
            cell.blend(((cell.x * 6) % 1 < .3) * .6, (214, 212, 204))
    elif name == 'firewood':
        n = 9
        v = cell.y * n
        row = v.astype(int)
        u = cell.x * n + (row % 2) * .5
        far = np.hypot(u % 1 - .5, v % 1 - .5)
        tone = cell.rng.uniform(.8, 1.2, (n, n))[row % n, u.astype(int) % n]
        cell.patch((far < .45).astype(float), (178, 142, 98), 0)
        cell.shade(np.where(far < .45, tone * (1 - .25 * (np.sin(far * 40) > .4)), .5))
        cell.height -= (far >= .45) * .05
    elif name in ('soil', 'sand'):
        lumps = cell.noise(26, 3)
        cell.shade(1 + (.45 if name == 'soil' else .12) * lumps)
        cell.height += (.04 if name == 'soil' else .015) * lumps
    elif name == 'greenhouse':
        cell.rough[:] = .2
        cell.blend(np.clip(cell.noise(6, 3) + .2, 0, 1) * (cell.y > .4) * .6, (72, 96, 56))
        frame = ((cell.x * 4) % 1 < .07) | ((cell.y * 4) % 1 < .07)
        cell.patch(frame.astype(float), (196, 196, 190), .02, .6, 0)
    elif name == 'mesh_wire':
        wire = ((cell.x + cell.y) * 16 % 1 < .16) | ((cell.x - cell.y) * 16 % 1 < .16)
        cell.shade(np.where(wire, 1.35, .5))
        cell.metal[:] = .4
    elif name == 'clock':
        x, y = cell.x - .5, cell.y - .5
        far, angle = np.hypot(x, y), np.arctan2(y, x)
        cell.patch((far > .44).astype(float), (62, 56, 48), .02)
        marks = (far > .33) & (far < .41) & (np.abs((angle / (np.pi / 6) + .5) % 1 - .5) < .1)
        cell.blend(marks, (30, 28, 26))
        for turn, reach, thick in ((-2.2, .22, .022), (-.4, .33, .014)):
            u, v = x * np.cos(turn) + y * np.sin(turn), -x * np.sin(turn) + y * np.cos(turn)
            cell.blend((u > -.05) & (u < reach) & (np.abs(v) < thick), (24, 22, 20))
    return cell


def leaf(cell):
    clumps, fine = cell.noise(14, 2), cell.noise(44, 1)
    cell.shade(np.clip(1 + .55 * clumps + .4 * fine, .4, 1.7))
    cell.height += .05 * clumps + .03 * fine
    cell.occlusion[:] = np.clip(.8 + .5 * clumps, .35, 1)


def surface_cell(name):
    colours = {
        'roof_tile_red': (132, 74, 56), 'roof_tile_brown': (96, 66, 52), 'roof_slate': (72, 76, 82),
        'roof_sheet': (134, 138, 138), 'roof_sheet_rust': (128, 104, 84), 'roof_bitumen': (62, 62, 62),
        'roof_gravel': (134, 130, 120), 'concrete': (146, 144, 136), 'stone': (134, 126, 110),
        'brick_bare': (134, 76, 58), 'timber': (118, 92, 64), 'metal': (128, 130, 130), 'metal_rust': (110, 74, 54),
        'glass': (34, 44, 52), 'shopfront': (40, 50, 56), 'roller_door': (128, 132, 132),
        'paint_red': (112, 44, 38), 'paint_white': (196, 196, 190), 'paint_blue': (62, 78, 98),
        'paint_green': (62, 82, 58), 'paint_yellow': (164, 134, 66), 'paint_burnt': (46, 38, 34), 'rubber': (26, 26, 26),
        'lamp': (222, 214, 186), 'leaf_green': (58, 70, 38), 'leaf_olive': (80, 84, 48), 'leaf_gold': (146, 112, 48),
        'leaf_rust': (124, 76, 44), 'bark': (84, 70, 56), 'wheat': (168, 142, 88), 'crop': (76, 92, 48),
        'furrow': (92, 70, 50), 'hay': (178, 148, 86), 'rubble': (122, 112, 100), 'interior': (150, 140, 124),
        'floorboards': (110, 84, 58), 'awning_red': (150, 48, 40), 'awning_green': (56, 98, 72),
        'glass_wall': (52, 70, 80), 'container_rib': (118, 70, 52)}
    cell = Cell(name, colours[name])
    if name.startswith('roof_'):
        roof(name, cell)
    elif name.startswith('leaf_'):
        leaf(cell)
    elif name == 'brick_bare':
        bricks(cell, 10, 30)
        weather(cell)
    elif name == 'stone':
        bricks(cell, 5, 10, (104, 98, 86), .05)
        weather(cell, .16)
    elif name in ('timber', 'floorboards', 'bark'):
        n = 9 if name != 'bark' else 5
        cell.shade(cell.rng.uniform(.75, 1.2, n)[(cell.y * n).astype(int)])
        cell.shade(np.where((cell.y * n) % 1 < .1, .5, 1) * (1 + .15 * cell.noise(26, 2)))
        cell.height += np.where((cell.y * n) % 1 < .1, -.02, 0)
    elif name in ('wheat', 'crop', 'hay'):
        streak = np.sin(cell.x * 2 * np.pi * 34 + 3 * cell.noise(8, 2)) + cell.noise(60, 1)
        cell.shade(np.clip(1 + .28 * streak, .4, 1.6) * (.62 + .5 * (1 - cell.y)))
        cell.height += .02 * streak
    elif name in ('furrow', 'rubble'):
        lumps = cell.noise(22, 3)
        cell.shade(1 + .6 * lumps)
        cell.height += .06 * lumps
    elif name in ('glass', 'glass_wall', 'shopfront'):
        cell.rough[:] = .14
        cell.colour += (.16 * (1 - cell.y) * (1 + .7 * cell.noise(3, 2)))[..., None] * np.array([.8, 1, 1.12])
        if name == 'glass_wall':
            frame = ((cell.x * 4) % 1 < .05) | ((cell.y * 3) % 1 < .06)
            cell.patch(frame.astype(float), (120, 124, 126), .03, .4, .7)
            band = ((cell.y * 3) % 1 > .72).astype(float) * (1 - frame)
            cell.patch(band, (66, 78, 84), None, .4, 0)
        if name == 'shopfront':
            for x in (0, .32, .64, .97):
                cell.patch(cell.box(x, 0, x + .035, 1), (110, 108, 102), .03, .5, .4)
            cell.patch(cell.box(0, 0, 1, .16), (150, 60, 44), .05, .7, 0)
            cell.patch(cell.box(.12, .05, .88, .11), (214, 206, 186), .055, .7, 0)
            cell.patch(cell.box(0, .88, 1, 1), (116, 110, 100), .02, .8, 0)
    elif name in ('roller_door', 'container_rib'):
        axis = cell.y * 16 if name == 'roller_door' else cell.x * 12
        wave = np.sin(axis * 2 * np.pi)
        cell.height += .015 * wave
        cell.shade(1 + .14 * wave)
        weather(cell, .14)
        cell.rough[:] = .55
        cell.metal[:] = .3
    elif name.startswith('paint_'):
        weather(cell, .05 if name != 'paint_burnt' else .4)
        cell.rough[:] = .38 if name != 'paint_burnt' else .95
        cell.metal[:] = 0
        cell.shade(np.where(np.abs(cell.x - .5) < .006, .6, 1))
    elif name.startswith('awning'):
        cell.blend(((cell.x * 8) % 1 < .5) * .85, (206, 200, 184))
        weather(cell, .1)
    else:
        weather(cell, .14)
        if name in ('metal', 'metal_rust'):
            cell.rough[:] = .5 if name == 'metal' else .85
            cell.metal[:] = .6 if name == 'metal' else .15
        if name == 'interior':
            cell.blend(np.clip((cell.noise(3, 3) - .1) * 3, 0, 1) * .6, (58, 50, 44))
    return cell


def build():
    """Return base colour, normal and occlusion/roughness/metal images as uint8 arrays."""
    size = GRID * CELL
    base = np.full((size, size, 3), 128, np.uint8)
    normal = np.full((size, size, 3), (128, 128, 255), np.uint8)
    orm = np.full((size, size, 3), (255, 220, 0), np.uint8)
    for name, index in CELLS.items():
        wall, _, part = name.partition('.')
        cell = church_cell(wall, part) if wall in CHURCH_WALLS else wall_cell(wall, part) if part else addition(name) if name in ADDITIONS else surface_cell(name)
        row, column = divmod(index, GRID)
        area = np.s_[row * CELL:(row + 1) * CELL, column * CELL:(column + 1) * CELL]

        def reduce(values):
            return values.reshape(CELL, SCALE, CELL, SCALE, -1).mean((1, 3))
        base[area] = np.clip(reduce(cell.colour) * 255 + .5, 0, 255).astype(np.uint8)
        pixel = 3 / SIDE   # one cell covers three metres
        dx = (np.roll(cell.height, -1, 1) - np.roll(cell.height, 1, 1)) / (2 * pixel)
        dy = (np.roll(cell.height, -1, 0) - np.roll(cell.height, 1, 0)) / (2 * pixel)
        n = np.dstack((-dx, dy, np.ones_like(dx)))
        n = reduce(n / np.linalg.norm(n, axis=2, keepdims=True))
        n /= np.linalg.norm(n, axis=2, keepdims=True)
        normal[area] = np.clip((n * .5 + .5) * 255 + .5, 0, 255).astype(np.uint8)
        packed = np.dstack((cell.occlusion, cell.rough, cell.metal))
        orm[area] = np.clip(reduce(packed) * 255 + .5, 0, 255).astype(np.uint8)
    return base, normal, orm


def write(directory):
    directory.mkdir(parents=True, exist_ok=True)
    for name, image in zip(('base', 'normal', 'orm'), build()):
        Image.fromarray(image).save(directory / f'settlement_{name}.png')
