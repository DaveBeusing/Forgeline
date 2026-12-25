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
    kind, colour, _ = WALLS[name]
    cell = Cell(name, colour)
    if kind == 'plaster':
        weather(cell, .09)
        fallen = np.clip((cell.noise(3, 3) - .42) * 9, 0, 1)
        cell.blend(fallen * .75, (128, 100, 80))
        cell.height -= fallen * .015
    elif kind == 'brick':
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
    kind, _, trim = WALLS[name]
    cell = wall_base(name)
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
        cell = wall_cell(wall, part) if part else surface_cell(name)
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
