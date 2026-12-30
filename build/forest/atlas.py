"""Paint the forest atlas: leaf clusters and bark.

Leaves, needles and bark are drawn from fixed seeds with NumPy and Pillow. No photo, scan or outside texture is used.
All seasons share the layout, the normals and the surface image. Summer, autumn and golden autumn differ in their colours. In winter
leafy clusters are bare twigs with frost, and needles carry snow.
"""
import math
import zlib
import numpy as np
from PIL import Image, ImageDraw

GRID = 8             # cells per side
CELL = 256           # final pixels per cell
SCALE = 4            # clusters are drawn at four times the size
GUTTER = 8           # final pixels around a cell that the geometry never samples
SEASONS = ('summer', 'autumn', 'golden', 'winter')

# name: (leaf shape, leaf length as share of the cell, number of leaves, summer colours, autumn colours)
LEAVES = {
    'oak': ('lobed', .13, 210, ((62, 82, 34), (78, 98, 42), (92, 108, 50)), ((128, 82, 34), (150, 98, 38), (112, 92, 42))),
    'beech': ('oval', .11, 330, ((62, 84, 38), (78, 100, 46), (92, 112, 54)), ((146, 88, 40), (160, 108, 46), (122, 78, 38))),
    'birch': ('oval', .085, 480, ((88, 112, 48), (104, 126, 56), (118, 136, 66)), ((166, 136, 52), (178, 150, 62), (138, 126, 54))),
    'poplar': ('kite', .095, 460, ((74, 98, 48), (92, 114, 60), (108, 126, 74)), ((172, 142, 48), (156, 136, 54), (128, 122, 52))),
    'spruce': ('branch', .11, 0, ((36, 58, 38), (46, 70, 44), (58, 82, 50)), ((38, 58, 38), (48, 70, 44), (60, 80, 50))),
    'pine': ('tuft', .20, 26, ((58, 78, 46), (72, 92, 54), (84, 102, 60)), ((64, 80, 46), (78, 92, 54), (92, 98, 56))),
    'hazel': ('oval', .14, 170, ((78, 104, 42), (94, 118, 50), (106, 128, 58)), ((164, 134, 44), (148, 116, 42), (120, 112, 48))),
    'hawthorn': ('lobed', .10, 420, ((54, 80, 36), (68, 94, 42), (82, 104, 50)), ((136, 78, 36), (118, 88, 40), (98, 92, 44))),
    'elder': ('oval', .12, 200, ((66, 98, 44), (82, 112, 52), (96, 122, 60)), ((128, 122, 50), (112, 112, 48), (142, 118, 52))),
    'juniper': ('tuft', .13, 44, ((62, 82, 58), (76, 94, 66), (88, 106, 74)), ((66, 82, 58), (80, 94, 64), (92, 104, 72))),
}
# The colours of a clear October. Elder keeps its leaves green the longest, and so do all conifers.
GOLDEN = {
    'oak': ((122, 72, 30), (152, 92, 36), (116, 98, 42)), 'beech': ((168, 78, 30), (190, 98, 36), (142, 62, 30)),
    'birch': ((196, 152, 40), (212, 172, 56), (172, 140, 44)), 'poplar': ((206, 170, 52), (188, 156, 48), (150, 140, 54)),
    'hazel': ((178, 138, 40), (150, 132, 46), (124, 118, 46)), 'hawthorn': ((140, 46, 30), (160, 66, 34), (118, 76, 36)),
    'elder': ((84, 106, 44), (100, 116, 48), (132, 122, 48)),
}
# Plants of a dry country. Their cells follow all others, so that the older plants keep their pictures.
GREENS = {
    'palm': ('frond', .11, 0, ((92, 112, 62), (108, 126, 74), (126, 138, 86))),
    'acacia': ('oval', .035, 1500, ((86, 102, 48), (102, 116, 58), (118, 126, 70))),
    'thorn': ('thorns', .05, 11, ((112, 114, 74), (128, 126, 86), (142, 132, 96))),
}
LEAVES |= {name: (*recipe, recipe[-1]) for name, recipe in GREENS.items()}
TWIG, FROST = (74, 64, 54), (206, 212, 220)
BARK = {
    # name: (colour, light colour, pattern)
    'bark_oak': ((86, 76, 62), (118, 106, 88), 'ridged'),
    'bark_smooth': ((118, 114, 102), (142, 138, 124), 'smooth'),
    'bark_birch': ((204, 200, 188), (226, 222, 212), 'birch'),
    'bark_pine': ((122, 84, 58), (156, 110, 76), 'plates'),
    'wood_dead': ((132, 124, 110), (164, 156, 142), 'ridged'),
    'wood_cut': ((168, 138, 98), (194, 166, 124), 'rings'),
    'bark_palm': ((112, 88, 62), (150, 124, 92), 'scales'),
    'dates': ((132, 70, 26), (186, 112, 42), 'smooth'),
}
CELLS = {name: index for index, name in enumerate(sorted([*LEAVES, *BARK], key=lambda name: name in GREENS or name in ('bark_palm', 'dates')))}
if len(CELLS) > GRID * GRID:
    raise ValueError('Forest atlas is full')


def rect(index):
    row, column = divmod(index, GRID)
    inset = GUTTER / CELL
    return ((column + inset) / GRID, (row + inset) / GRID, (column + 1 - inset) / GRID, (row + 1 - inset) / GRID)


def uv_rect(name):
    return rect(CELLS[name] if isinstance(name, str) else name)


def leaf_outline(shape, length, angle, x, y):
    if shape == 'lobed':
        profile = ((0, .05), (.15, .22), (.25, .14), (.42, .34), (.52, .2), (.7, .3), (.8, .16), (1, 0))
    elif shape == 'kite':
        profile = ((0, .04), (.22, .42), (.5, .28), (1, 0))
    else:
        profile = ((0, .03), (.2, .24), (.45, .32), (.75, .2), (1, 0))
    outline = [(t, w) for t, w in profile] + [(t, -w) for t, w in reversed(profile)]
    c, s = math.cos(angle), math.sin(angle)
    return [(x + length * (t * c - w * s), y + length * (t * s + w * c)) for t, w in outline]


class Cluster:
    """Colour for every season, coverage and normals of one cluster of leaves."""

    def __init__(self, name):
        self.shape, self.length, self.count, *self.palettes = LEAVES[name]
        self.palettes.append(GOLDEN.get(name, self.palettes[1]))
        self.rng = np.random.default_rng(zlib.crc32(name.encode()))
        self.side = CELL * SCALE
        self.colour = [Image.new('RGB', (self.side, self.side)) for _ in self.palettes]
        self.cover = Image.new('L', (self.side, self.side), 0)
        self.normal = Image.new('RGB', (self.side, self.side), (128, 128, 255))
        self.pens = [ImageDraw.Draw(image) for image in (*self.colour, self.cover, self.normal)]
        getattr(self, {'branch': 'branch', 'tuft': 'tufts', 'frond': 'frond', 'thorns': 'thorns'}.get(self.shape, 'leaves'))()
        self.winter = self.snow() if self.shape in ('branch', 'tuft', 'frond', 'thorns') else self.twigs()

    def paint(self, kind, points, tilt, light, pick, width=1, wood=False):
        colours = [(92, 80, 62)] * len(self.palettes) if wood else [palette[pick % 3] for palette in self.palettes]
        fills = [tuple(int(min(255, c * light)) for c in colour) for colour in colours]
        n = np.array((tilt[0], tilt[1], 1.0))
        n /= np.linalg.norm(n)
        fills += [255, tuple(int(127.5 + 127.5 * v) for v in n)]
        for pen, fill in zip(self.pens, fills):
            if kind == 'line':
                pen.line(points, fill=fill, width=width)
            else:
                pen.polygon(points, fill=fill)

    def leaves(self):
        rng, side = self.rng, self.side
        # Twigs reach outwards from the middle. The leaves of a twig point away from it.
        middle = side / 2
        twigs = 11
        spots = []
        for i in range(twigs):
            angle = math.tau * i / twigs + rng.uniform(-.25, .25)
            reach = side * rng.uniform(.27, .35)
            end = middle + reach * math.cos(angle), middle + reach * math.sin(angle)
            self.paint('line', [(middle, middle), end], (0, 0), .8, 0, 6, True)
            for _ in range(self.count // twigs):
                t = rng.uniform(.12, 1.04) ** .75
                spots.append((middle + (end[0] - middle) * t, middle + (end[1] - middle) * t, angle + rng.normal(0, .85), t))
        # Lower leaves come first and lie in the shade of the upper ones.
        for i, (x, y, angle, t) in enumerate(spots[k] for k in rng.permutation(len(spots))):
            height = i / len(spots)
            length = side * self.length * rng.uniform(.75, 1.2)
            x, y = x + rng.normal(0, side * .02), y + rng.normal(0, side * .02)
            light = (.55 + .55 * height) * rng.uniform(.88, 1.12)
            outline = leaf_outline(self.shape, length, angle, x, y)
            tilt = rng.normal(0, .34, 2)
            self.paint('polygon', outline, tilt, light, rng.integers(3))
            tip = x + length * .9 * math.cos(angle), y + length * .9 * math.sin(angle)
            self.paint('line', [(x, y), tip], tilt, light * 1.18, rng.integers(3), 2)

    def needles(self, x, y, angle, length, spread, count, light):
        for _ in range(count):
            a = angle + self.rng.uniform(-spread, spread)
            reach = length * self.rng.uniform(.7, 1.1)
            tip = x + reach * math.cos(a), y + reach * math.sin(a)
            self.paint('line', [(x, y), tip], self.rng.normal(0, .3, 2), light * self.rng.uniform(.8, 1.2), self.rng.integers(3), 7)

    def branch(self):
        """One flat spruce branch: it starts at the bottom of the cell and ends at the top."""
        rng, side = self.rng, self.side
        self.paint('line', [(side / 2, side * .97), (side / 2, side * .12)], (0, 0), .8, 0, 14, True)
        for level in np.linspace(.92, .14, 28):
            reach = side * .44 * min(1, (1.04 - level) * 3.2, level * 1.35 + .16)
            for sign in (-1, 1):
                angle = -math.pi / 2 + sign * rng.uniform(.75, 1.0)
                end = side / 2 + reach * math.cos(angle) * 1.15, side * level + reach * math.sin(angle) * .75
                self.paint('line', [(side / 2, side * level), end], (0, 0), .7, 0, 6, True)
                for t in np.linspace(.08, 1, 16):
                    x, y = side / 2 + (end[0] - side / 2) * t, side * level + (end[1] - side * level) * t
                    self.needles(x, y, angle, side * .05, 1.2, 7, .7 + .45 * t)

    def tufts(self):
        rng, side = self.rng, self.side
        for i in range(self.count):
            angle, reach = rng.uniform(0, math.tau), side * .36 * math.sqrt(rng.uniform(0, 1))
            x, y = side / 2 + reach * math.cos(angle), side / 2 + reach * math.sin(angle)
            self.paint('line', [(side / 2, side / 2), (x, y)], (0, 0), .7, 0, 7, True)
            self.needles(x, y, angle, side * self.length * .72, math.pi * .8, 70, .6 + .5 * i / self.count)

    def frond(self):
        """One leaf of a date palm from the bottom of the cell to its top: narrow stiff leaflets on both sides of a rib."""
        rng, side = self.rng, self.side
        for t in np.linspace(.04, 1, 58):
            y = side * (.96 - .84 * t)
            reach = side * .40 * min(1, .35 + t * 2.4) * min(1, (1.12 - t) * 2.2)
            for sign in (-1, 1):
                angle = -math.pi / 2 + sign * (1.02 - .62 * t + rng.normal(0, .07))
                length = reach * rng.uniform(.85, 1.08)
                c, s = math.cos(angle), math.sin(angle)
                w = side * .0095
                x = side / 2
                outline = [(x - s * w * .6, y + c * w * .6), (x + c * length * .4 - s * w, y + s * length * .4 + c * w), (x + c * length, y + s * length),
                           (x + c * length * .4 + s * w, y + s * length * .4 - c * w), (x + s * w * .6, y - c * w * .6)]
                self.paint('polygon', outline, (sign * .4, rng.normal(0, .2)), rng.uniform(.72, 1.1), rng.integers(3))
        self.paint('line', [(side / 2, side * .97), (side / 2, side * .12)], (0, 0), 1.25, 1, 16)

    def thorns(self):
        """Tangled dry twigs with tiny leaves."""
        rng, side = self.rng, self.side

        def grow(x, y, angle, length, width):
            for _ in range(4):
                end = x + length / 4 * math.cos(angle), y + length / 4 * math.sin(angle)
                self.paint('line', [(x, y), end], rng.normal(0, .3, 2), rng.uniform(.9, 1.35), 0, width, True)
                for _ in range(5):
                    a, t = rng.uniform(0, math.tau), rng.uniform()
                    px, py = x + (end[0] - x) * t, y + (end[1] - y) * t
                    self.paint('polygon', leaf_outline('oval', side * self.length * rng.uniform(.6, 1.1), a, px, py), rng.normal(0, .4, 2), rng.uniform(.7, 1.15), rng.integers(3))
                (x, y), angle = end, angle + rng.normal(0, .25)
                if width > 6:
                    for sign in (-1, 1):
                        grow(x, y, angle + sign * rng.uniform(.5, 1.1), length * rng.uniform(.4, .62), max(6, int(width * .6)))

        for i in range(self.count):
            grow(side / 2, side / 2, math.tau * i / self.count + rng.uniform(-.25, .25), side * rng.uniform(.26, .36), 15)

    def snow(self):
        """The same needles, white where the light falls: they lie above the others."""
        colour = np.asarray(self.colour[0], float)
        light = colour.max(2) / 110
        load = np.clip((light - .42) * 1.9, 0, .88)[..., None]
        return Image.fromarray(np.uint8(colour * .8 * (1 - load) + np.array(FROST, float) * load)), self.cover

    def twigs(self):
        """A bare branch: side twigs that fork twice, with frost on their upper side."""
        rng, side = np.random.default_rng(self.count), self.side
        colour, cover = Image.new('RGB', (side, side)), Image.new('L', (side, side), 0)
        pens = ImageDraw.Draw(colour), ImageDraw.Draw(cover)

        def grow(x, y, angle, length, width):
            for _ in range(4):
                end = x + length / 4 * math.cos(angle), y + length / 4 * math.sin(angle)
                pens[1].line([(x, y), end], fill=255, width=width)
                shade = rng.uniform(.8, 1.15)
                pens[0].line([(x, y), end], fill=tuple(int(c * shade) for c in TWIG), width=width)
                if rng.uniform() < .75:
                    lift = width * .3
                    pens[0].line([(x, y - lift), (end[0], end[1] - lift)], fill=tuple(int(c * min(1, shade + .05)) for c in FROST), width=max(2, width // 2))
                (x, y), angle = end, angle + rng.normal(0, .16)
                if width > 6:
                    for sign in (-1, 1):
                        grow(x, y, angle + sign * rng.uniform(.4, .9), length * rng.uniform(.38, .6), max(6, int(width * .62)))

        for i in range(9):
            grow(side / 2, side / 2, math.tau * i / 9 + rng.uniform(-.25, .25), side * rng.uniform(.30, .40), 17)
        return colour, cover

    def finish(self):
        """Colour without a dark edge: covered pixels spread their colour into the gaps."""
        size = (CELL, CELL)
        # Neighbouring cells never touch, not even in the smallest picture of the texture.
        edge = GUTTER * SCALE // 2
        result, covers = [], []
        for image, cover in (*((image, self.cover) for image in self.colour), self.winter, (self.normal, self.cover)):
            frame = Image.new('L', cover.size, 0)
            frame.paste(cover.crop((edge, edge, self.side - edge, self.side - edge)), (edge, edge))
            small_cover = np.asarray(frame.resize(size, Image.BOX), float) / 255
            pixels = np.asarray(image, float) * (np.asarray(frame, float) / 255)[..., None]
            small = pixels.reshape(CELL, SCALE, CELL, SCALE, 3).mean((1, 3))
            result.append(fill_gaps(small, small_cover))
            covers.append(small_cover)
        return result[:-1], covers[:-1], result[-1]


def fill_gaps(premultiplied, cover):
    """Return plain colour. Empty pixels take the colour of covered ones nearby."""
    average = premultiplied.sum((0, 1)) / max(cover.sum(), 1e-6)
    total, weight, factor = premultiplied + average * 1e-6, cover + 1e-6, 1.0
    for radius in (2, 6, 18):
        factor *= .02
        total = total + factor * box_blur(premultiplied, radius)
        weight = weight + factor * box_blur(cover, radius)
    return total / weight[..., None]


def box_blur(values, radius):
    width = 2 * radius + 1
    for axis in (0, 1):
        pad = [(radius + 1, radius) if i == axis else (0, 0) for i in range(values.ndim)]
        sums = np.cumsum(np.pad(values, pad), axis)
        values = (np.take(sums, range(width, sums.shape[axis]), axis) - np.take(sums, range(sums.shape[axis] - width), axis)) / width
    return values


def smooth_noise(rng, across, along, octaves=3):
    """Periodic noise in [-1, 1] with its own frequency in both directions."""
    v, u = np.mgrid[0:CELL, 0:CELL] / CELL
    total, weight = np.zeros((CELL, CELL)), 0
    for octave in range(octaves):
        nx, ny = across * 2 ** octave, along * 2 ** octave
        grid = rng.uniform(-1, 1, (ny, nx))
        x, y = u * nx, v * ny
        i, j = x.astype(int), y.astype(int)
        fx, fy = x - i, y - j
        fx, fy = fx * fx * (3 - 2 * fx), fy * fy * (3 - 2 * fy)
        upper = grid[j % ny, i % nx] * (1 - fx) + grid[j % ny, (i + 1) % nx] * fx
        lower = grid[(j + 1) % ny, i % nx] * (1 - fx) + grid[(j + 1) % ny, (i + 1) % nx] * fx
        total += (upper * (1 - fy) + lower * fy) * .5 ** octave
        weight += .5 ** octave
    return total / weight


def bark(name):
    dark, light, pattern = BARK[name]
    rng = np.random.default_rng(zlib.crc32(name.encode()))
    v, u = np.mgrid[0:CELL, 0:CELL] / CELL
    if pattern == 'ridged':
        height = 1 - np.abs(smooth_noise(rng, 14, 3))
    elif pattern == 'plates':
        height = np.clip(np.abs(smooth_noise(rng, 8, 5, 2)) * 3, 0, 1)
    elif pattern == 'rings':
        radius = np.hypot(u - .5, v - .5)
        height = .5 + .5 * np.sin(radius * 150 + 2 * smooth_noise(rng, 3, 3))
    elif pattern == 'scales':
        # The stubs of old leaves in turned rows.
        row = np.floor(v * 9)
        across, down = (u * 6 + row % 2 * .5) % 1 - .5, (v * 9) % 1
        height = np.clip(1.1 - np.abs(across) * 1.5 - down * .8, 0, 1) + .12 * smooth_noise(rng, 24, 24)
    else:
        height = .5 + .5 * smooth_noise(rng, 6, 6)
    shade = height * .8 + .2 * (.5 + .5 * smooth_noise(rng, 24, 24))
    colour = np.array(dark, float) + (np.array(light, float) - dark) * shade[..., None]
    if pattern == 'birch':
        marks = smooth_noise(rng, 5, 28, 2) > .42
        colour[marks] = colour[marks] * .3
        height = np.where(marks, 0, height)
    if pattern in ('ridged', 'plates', 'scales'):
        colour *= (.55 + .45 * np.clip(height, 0, 1))[..., None]
    strength = {'ridged': 7, 'plates': 6, 'scales': 6, 'rings': 1.5}.get(pattern, 2)
    dx = (np.roll(height, -1, 1) - np.roll(height, 1, 1)) * strength
    dy = (np.roll(height, -1, 0) - np.roll(height, 1, 0)) * strength
    normal = np.dstack((-dx, dy, np.ones_like(dx)))
    normal /= np.linalg.norm(normal, axis=2, keepdims=True)
    return colour, normal * 127.5 + 127.5, np.clip(.45 + .55 * height, 0, 1)


class Atlas:
    """All images of the forest, one byte per channel."""

    def __init__(self):
        size = GRID * CELL
        self.base = {season: np.full((size, size, 4), (90, 100, 60, 0), np.uint8) for season in SEASONS}
        self.normal = np.full((size, size, 3), (128, 128, 255), np.uint8)
        self.orm = np.full((size, size, 3), (255, 215, 0), np.uint8)
        for name in LEAVES:
            colours, covers, normal = Cluster(name).finish()
            self.store(CELLS[name], dict(zip(SEASONS, colours)), covers, normal)
        for name in BARK:
            colour, normal, occlusion = bark(name)
            self.store(CELLS[name], dict.fromkeys(SEASONS, colour), [np.ones((CELL, CELL))] * len(SEASONS), normal, occlusion)

    def area(self, index):
        row, column = divmod(index, GRID)
        return np.s_[row * CELL:(row + 1) * CELL, column * CELL:(column + 1) * CELL]

    def store(self, index, colours, covers, normal=None, occlusion=None):
        area = self.area(index)
        for (season, colour), cover in zip(colours.items(), covers):
            self.base[season][area] = np.clip(np.dstack((colour, cover * 255)) + .5, 0, 255).astype(np.uint8)
        if normal is not None:
            self.normal[area] = np.clip(normal + .5, 0, 255).astype(np.uint8)
        if occlusion is not None:
            self.orm[area][..., 0] = np.clip(occlusion * 255 + .5, 0, 255).astype(np.uint8)

    def write(self, folder):
        folder.mkdir(parents=True, exist_ok=True)
        for season, image in self.base.items():
            Image.fromarray(image).save(folder / f'forest_{season}.png')
        Image.fromarray(self.normal).save(folder / 'forest_normal.png')
        Image.fromarray(self.orm).save(folder / 'forest_orm.png')
