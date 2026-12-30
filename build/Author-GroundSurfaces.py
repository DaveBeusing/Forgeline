"""Creates the ground textures of the battlefield. Requires NumPy and Pillow.

Every surface starts as a height field that repeats without a seam. Color, normals, occlusion and roughness follow
from it, so a stone is raised, lit and colored as one thing. The blue channel of the ORM texture holds the height:
the ground has no metal, and the terrain shader uses the height to decide which material wins at a border.
"""
from pathlib import Path
import argparse
import numpy as np
from PIL import Image

ROOT = Path(__file__).resolve().parents[1]
OUTPUT = ROOT / 'assets/source/world/textures'
SIZE = 1024
SMALL = 512
Y, X = np.mgrid[:SIZE, :SIZE].astype(np.float32) / SIZE


def noise(cells, seed, x=X, y=Y):
    """Smooth noise between -1 and 1 that repeats at the border of the texture."""
    grid = np.random.default_rng(seed).uniform(-1, 1, (cells, cells)).astype(np.float32)
    px, py = x * cells, y * cells
    ix, iy = np.floor(px), np.floor(py)
    tx, ty = px - ix, py - iy
    tx, ty = tx * tx * (3 - 2 * tx), ty * ty * (3 - 2 * ty)
    ix, iy = ix.astype(np.int32) % cells, iy.astype(np.int32) % cells
    jx, jy = (ix + 1) % cells, (iy + 1) % cells
    top = grid[iy, ix] * (1 - tx) + grid[iy, jx] * tx
    return top * (1 - ty) + (grid[jy, ix] * (1 - tx) + grid[jy, jx] * tx) * ty


def layers(cells, seed, octaves=5, fall=.5, x=X, y=Y):
    total, weight, share = 0, 0, 1
    for octave in range(octaves):
        if cells << octave > SIZE:
            break
        total = total + noise(cells << octave, seed + octave, x, y) * share
        weight += share
        share *= fall
    return total / weight


class Cells:
    """The nearest and second nearest of scattered points, with a random number set for each point."""

    def __init__(self, cells, seed, warp=0., x=X, y=Y):
        rng = np.random.default_rng(seed)
        points = rng.uniform(.08, .92, (cells, cells, 2)).astype(np.float32)
        self.table = rng.uniform(0, 1, (cells * cells, 4)).astype(np.float32)
        if warp:
            x = x + layers(max(4, cells // 3), seed + 90, 3) * warp / cells
            y = y + layers(max(4, cells // 3), seed + 95, 3) * warp / cells
        px, py = x * cells, y * cells
        ix, iy = np.floor(px).astype(np.int32), np.floor(py).astype(np.int32)
        self.first = np.full(X.shape, 9, np.float32)
        self.second = np.full(X.shape, 9, np.float32)
        self.owner = np.zeros(X.shape, np.int32)
        self.dx, self.dy = np.zeros_like(self.first), np.zeros_like(self.first)
        for oy in (-1, 0, 1):
            for ox in (-1, 0, 1):
                cx, cy = ix + ox, iy + oy
                wx, wy = cx % cells, cy % cells
                point = points[wy, wx]
                dx, dy = px - cx - point[..., 0], py - cy - point[..., 1]
                distance = np.sqrt(dx * dx + dy * dy)
                nearer = distance < self.first
                self.second = np.where(nearer, self.first, np.minimum(self.second, distance))
                self.first = np.where(nearer, distance, self.first)
                self.owner = np.where(nearer, wy * cells + wx, self.owner)
                self.dx, self.dy = np.where(nearer, dx, self.dx), np.where(nearer, dy, self.dy)

    def random(self, index):
        return self.table[self.owner, index]

    def stones(self, share, small=.16, large=.46):
        """Flattened round stones: their height above the ground from 0 to 1, for a share of the points."""
        turn = self.random(3) * np.pi
        a = self.dx * np.cos(turn) + self.dy * np.sin(turn)
        b = -self.dx * np.sin(turn) + self.dy * np.cos(turn)
        radius = small + (large - small) * self.random(1) ** 2
        distance = np.sqrt(a * a + (b * (1.15 + .5 * self.random(2))) ** 2) / radius
        distance = np.maximum(distance, self.first / np.maximum(self.second, .001) * 1.02)
        return np.where(self.random(0) < share, np.clip(1 - distance ** 2.6, 0, 1), 0) ** .6


def smooth(low, high, value):
    t = np.clip((value - low) / (high - low), 0, 1)
    return t * t * (3 - 2 * t)


def paint(height, color, amount, share):
    """Blends a color in where the share is high."""
    share = np.clip(share, 0, 1)[..., None]
    return height * (1 - share) + (np.asarray(color, np.float32) + np.asarray(amount, np.float32)[..., None]) * share


def grass(fresh=(98, 122, 60), old=(150, 138, 86), share=.22, longer=1):
    # Short grass seen from above: thousands of thin strokes over dark soil, each a little higher than those below it.
    rng = np.random.default_rng(11)
    soil = layers(16, 21) * .5 + .5
    height = soil * .25
    lush = smooth(-.35, .45, layers(6, 31, 4))
    color = np.stack([72 + soil * 34, 66 + soil * 32, 40 + soil * 22], -1)
    count = 95_000
    x0, y0 = rng.uniform(0, SIZE, count), rng.uniform(0, SIZE, count)
    keep = rng.uniform(0, 1, count) < .42 + .70 * lush[y0.astype(int), x0.astype(int)]
    x0, y0 = x0[keep], y0[keep]
    # Tufts share their direction.
    lean = layers(24, 41, 3)[y0.astype(int), x0.astype(int)] * 5 + rng.normal(0, .55, x0.size)
    length = rng.uniform(5, 13, x0.size) * longer
    tone = rng.uniform(0, 1, x0.size)
    dry = rng.uniform(0, 1, x0.size) < share
    steps = 14
    for step in range(steps):
        t = step / (steps - 1)
        px = (x0 + np.cos(lean + t * .5) * length * t).astype(int) % SIZE
        py = (y0 + np.sin(lean + t * .5) * length * t).astype(int) % SIZE
        level = .3 + .5 * t * (1 - .35 * t) + .2 * tone
        light = .62 + .42 * t + .22 * (tone - .5)
        shade = np.where(dry[:, None], old, fresh) * light[:, None]
        for ox in ((0, 1) if step < steps * .6 else (0,)):
            higher = level > height[py, (px + ox) % SIZE]
            color[py[higher], (px[higher] + ox) % SIZE] = shade[higher]
            height[py[higher], (px[higher] + ox) % SIZE] = level[higher]
    stones = Cells(26, 51).stones(.10, .12, .30)
    color = paint(color, [128, 122, 108], layers(64, 61, 3) * 22, smooth(.02, .2, stones))
    height = np.maximum(height, stones * .85)
    return height, color, .93 - .05 * stones, 5


def dirt():
    ground = layers(6, 101, 6, .55) * .5 + .5
    clods = Cells(90, 111, .6)
    lumps = np.clip(1 - clods.first * 1.5, 0, 1) * (.35 + .65 * clods.random(0)) * smooth(-.2, .5, layers(8, 121, 3))
    fine = layers(128, 131, 3)
    stones, pebbles = Cells(18, 141).stones(.30, .07, .26), Cells(64, 151).stones(.34, .10, .34)
    height = ground * .42 + lumps * .2 + fine * .035
    color = np.asarray([134, 106, 72], np.float32) + (((ground - .5) * 46 + lumps * 20 + fine * 11 - 6)[..., None] * [1, .94, .82])
    for layer, tall, seed in ((pebbles, .22, 161), (stones, .42, 171)):
        tint = (noise(32, seed) * 16 + fine * 14)
        color = paint(color, [142, 128, 106], tint, smooth(.02, .25, layer) * .9)
        height = np.where(layer > 0, np.maximum(height, height * .6 + layer * tall), height)
    return height, color, .94 - .08 * stones, 9


def mud():
    # Drying mud: mostly smooth and still damp, with fine cracks between slightly bent plates where it is dry already.
    plates = Cells(40, 201, .9)
    gap = plates.second - plates.first
    wet = smooth(-.25, .3, layers(5, 211, 4))
    crack = (1 - smooth(.01, .09, gap)) * (1 - wet) * smooth(-.5, .3, layers(24, 241, 3))
    bend = smooth(0, .55, gap) * .5 + plates.random(0) * .5
    soft = layers(10, 221, 5) * .5 + .5
    fine = layers(128, 231, 3)
    height = .34 + soft * .22 + (bend * .2 + fine * .025) * (1 - wet) - crack * .24 - wet * .10
    tone = (soft - .5) * 26 + (plates.random(1) - .5) * 15 * (1 - wet) + fine * 7 - crack * 22 - wet * 12
    color = np.asarray([104, 82, 58], np.float32) + tone[..., None] * [1, .93, .82]
    return height, color, .92 - .30 * wet - .04 * soft, 8


def rock():
    # Broken layers of stone: tilted blocks in two sizes with open joints between them.
    def blocks(cells, seed, warp, width):
        block = Cells(cells, seed, warp)
        slope = (block.random(0) - .5) * block.dx * 1.9 + (block.random(1) - .5) * block.dy * 1.9
        # Joints open and close along their way, and many blocks touch without one.
        open_joint = smooth(-.25, .45, layers(cells * 2, seed + 5, 3))
        return block, slope + block.random(2) * .8, (1 - smooth(0, width, block.second - block.first)) * open_joint
    large, tall, joint = blocks(11, 301, .45, .07)
    small, low, split = blocks(37, 311, .40, .10)
    strata = np.sin((Y * 14 + layers(5, 321, 4) * 1.6 + large.random(3)) * 2 * np.pi)
    rough = layers(24, 331, 5, .6)
    height = .2 + tall * .5 + low * .20 + strata * .03 + rough * .16 - joint * .22 - split * .07
    dust = smooth(.42, .1, height)
    tone = (tall - .4) * 34 + (low - .4) * 16 + strata * 5 + rough * 30 - joint * 28 - split * 13
    color = np.asarray([131, 129, 119], np.float32) + tone[..., None] * [1, .99, .95]
    color = paint(color, [112, 98, 76], rough * 14, dust * .75)
    return height, color, .84 + .08 * dust, 11


def gravel():
    bed = layers(12, 401, 5) * .5 + .5
    fine, middle, coarse = Cells(150, 411), Cells(84, 421), Cells(34, 431)
    height, color = bed * .22, np.asarray([92, 86, 74], np.float32) + ((bed - .5) * 26)[..., None]
    for cells, share, tall in ((fine, .92, .24), (middle, .72, .40), (coarse, .24, .56)):
        stones = cells.stones(share, .30, .56)
        shade = (cells.random(1) - .5) * 58 + stones * 16 - 8
        warm = (cells.random(2) - .5) * 14
        tint = np.stack([127 + warm, 123 + warm * .4, 111 - warm], -1) + shade[..., None]
        level = stones * tall + height * .35
        top = (stones > .03) & (level > height)
        color = np.where(top[..., None], tint, color)
        height = np.where(top, level, height)
    return height, color, np.full_like(height, .90), 7


def concrete():
    # Poured slabs of a quarter of the texture with worn edges, single cracks and stains.
    edge = np.minimum(np.abs((X * 4 + .5) % 1 - .5), np.abs((Y * 4 + .5) % 1 - .5))
    joint = 1 - smooth(.006, .016, edge + layers(48, 501, 3) * .003)
    worn = (1 - smooth(.01, .07, edge)) * smooth(-.1, .6, layers(24, 511, 4))
    web = Cells(5, 521, 1.6)
    crack = (1 - smooth(.004, .014, web.second - web.first + layers(32, 531, 3) * .006)) * smooth(.05, .3, layers(5, 541, 3))
    stains, fine = layers(5, 551, 6, .6), layers(256, 561, 2)
    pits = Cells(110, 571).stones(.30, .06, .22)
    slab = np.random.default_rng(581).uniform(-1, 1, (4, 4))[(Y * 4).astype(int) % 4, (X * 4).astype(int) % 4]
    height = .62 + stains * .05 + fine * .02 - joint * .45 - crack * .30 - worn * .16 - pits * .10
    tone = stains * 20 + slab * 8 + fine * 6 - joint * 62 - crack * 46 - pits * 14 - worn * 10
    color = np.asarray([153, 151, 140], np.float32) + tone[..., None] * [1, .99, .95]
    return height, color, .86 + .05 * worn, 5


def ash():
    # Rolled cinder: a dark, dense bed with angular grains and smoother paths where wheels went.
    rolled = smooth(-.1, .5, layers(6, 601, 4))
    grains, chips = Cells(130, 611), Cells(46, 621)
    fine, wide = layers(128, 631, 3), layers(5, 641, 5)
    rough = grains.stones(.75, .22, .5) * (1 - .7 * rolled)
    large = chips.stones(.16, .12, .36)
    height = .30 + wide * .08 + fine * .03 + rough * .22 + large * .32
    tone = wide * 12 + fine * 7 + rough * (grains.random(1) - .35) * 44 + large * 24 + rolled * 7
    color = np.asarray([66, 64, 58], np.float32) + tone[..., None]
    return height, color, .95 - .10 * rolled, 7


def fresh_snow():
    # Untouched snow: soft drifts, small dents where clumps fell from above, and grains that catch the light.
    drift = layers(4, 701, 4, .45) * .5 + .5
    ripple = np.sin((Y * 9 + layers(4, 711, 3) * 1.4) * 2 * np.pi) * smooth(-.2, .5, layers(5, 715, 3))
    dents = Cells(22, 721, .4)
    dent = np.clip(1 - dents.first * 2.6, 0, 1) ** 2 * (dents.random(0) < .35)
    grain = layers(256, 731, 2)
    height = .3 + drift * .5 + ripple * .035 - dent * .12 + grain * .012
    # Hollows turn blue, because only the sky reaches them.
    tone = (drift - .5) * 12 + ripple * 3 + grain * 5 - dent * 12
    color = np.asarray([214, 220, 228], np.float32) + tone[..., None] * [1.1, 1, .8]
    return height, color, .82 - .10 * smooth(.2, .8, grain), 5


def trampled_snow():
    # Pressed snow with steps, clods and places where the frozen ground comes through.
    base = layers(7, 751, 5) * .5 + .5
    worn = smooth(-.3, .25, layers(5, 755, 4))
    clods = Cells(74, 771, .4)
    step = np.maximum(Cells(27, 761).stones(.8, .18, .34), Cells(38, 765).stones(.55, .16, .34)) * worn
    lumps = np.clip(1 - clods.first * 1.7, 0, 1) * (.3 + .7 * clods.random(0))
    fine = layers(128, 781, 3)
    height = .36 + base * .28 - step * .13 + lumps * .13 + fine * .03
    color = np.asarray([188, 193, 199], np.float32) + ((base - .5) * 30 - step * 11 + lumps * 12 + fine * 9 + (1 - worn) * 20)[..., None] * [1.06, 1, .88]
    bare = smooth(.10, .34, layers(24, 791, 5, .62) + (.44 - height) * .8) * worn
    color = paint(color, [96, 82, 66], fine * 16 + lumps * 14, bare * .85)
    return height, color, .74 + .18 * bare, 8


def frozen_mud():
    # Churned mud that froze: hard ridges, ice in the hollows and snow blown against the clods.
    churn = layers(9, 801, 6, .6) * .5 + .5
    clods = Cells(30, 811, .7)
    lumps = np.clip(1 - clods.first * 1.35, 0, 1) * (.4 + .6 * clods.random(0))
    fine = layers(128, 821, 3)
    height = churn * .5 + lumps * .26 + fine * .03
    color = np.asarray([82, 73, 63], np.float32) + ((churn - .5) * 40 + lumps * 18 + fine * 9)[..., None] * [1, .95, .86]
    web = Cells(14, 831, 1.1)
    crack = 1 - smooth(.01, .05, web.second - web.first)
    ice = smooth(.31, .24, height)
    color = paint(color, [126, 142, 152], fine * 8 + crack * 38, ice * .85)
    # The wind blows from one side.
    lee = height - np.roll(height, (9, 6), (0, 1))
    snow = smooth(.01, .12, lee + layers(12, 841, 4) * .08) * (1 - ice)
    color = paint(color, [206, 212, 220], fine * 8, snow * .9)
    return height, color, .90 - .62 * ice - .08 * snow, 9


def fallen_leaves(height, color, amount, seed):
    # Flat oval leaves in the colors of the trees. They lie on top and in no order.
    for cells, layer in ((44, 0), (58, 20)):
        leaves = Cells(cells, seed + layer)
        turn = leaves.random(3) * np.pi
        a = leaves.dx * np.cos(turn) + leaves.dy * np.sin(turn)
        b = -leaves.dx * np.sin(turn) + leaves.dy * np.cos(turn)
        shape = np.clip(1 - (a / .36) ** 2 - (b / (.17 * (1 - .5 * np.abs(a) / .36))) ** 2, 0, 1)
        shape = shape * (leaves.random(0) < amount * (.45 + .9 * smooth(-.3, .4, layers(5, seed + layer + 5, 3))))
        vein = smooth(.0, .02, np.abs(b)) * .2 + .8
        kinds = np.asarray([(172, 92, 40), (188, 142, 54), (130, 74, 42), (150, 118, 60)], np.float32)
        leaf = kinds[(leaves.random(1) * 3.999).astype(int)] * (vein * (.78 + .4 * leaves.random(2)))[..., None]
        share = smooth(.02, .16, shape)
        color = color * (1 - share[..., None]) + leaf * share[..., None]
        height = np.where(shape > 0, np.maximum(height, height * .7 + .22 + shape * .05), height)
    return height, color


def golden_grass():
    height, color, rough, relief = grass((168, 142, 72), (196, 166, 96), .5, 1.35)
    height, color = fallen_leaves(height, color, .16, 901)
    return height, color, rough, relief


def wet_dirt():
    # Rain-soaked earth: dark and smooth in the hollows, with leaves that the wind left there.
    height, color, rough, relief = dirt()
    wet = smooth(.10, -.28, layers(5, 921, 4) + (height - .3) * .5)
    color = color * (1 - .30 * wet)[..., None]
    height, color = fallen_leaves(height, color, .22, 941)
    return height, color, rough - .42 * wet, relief


def mossy_concrete():
    # Moss grows from the joints and cracks, rain leaves dark runs.
    height, color, rough, relief = concrete()
    cavity = np.clip((wide_average(height.astype(np.float32), 6) - height) * 6, 0, 1)
    cushion = layers(40, 961, 4)
    moss = smooth(.12, .42, layers(7, 971, 5, .6) + cavity * .5 + cushion * .22)
    color = paint(color, [108, 104, 90], layers(24, 981, 3) * 14, smooth(-.05, .5, layers(4, 985, 5)) * .35)
    color = paint(color, [92, 104, 52], cushion * 34, moss * .88)
    return height + moss * (.10 + .06 * cushion), color, rough + (.95 - rough) * moss, relief


def fine_sand():
    # Loose sand: the wind drew ripples across it. They fork, and in some places it blew them away again.
    drift = layers(4, 1001, 4, .5) * .5 + .5
    bend = layers(4, 1011, 4) * 1.5 + layers(12, 1015, 3) * .22
    phase = (Y * 17 + bend) % 1
    # The side in the lee is steeper than the one that the wind climbs.
    ripple = np.where(phase < .72, phase / .72, (1 - phase) / .28)
    ripple = ripple * ripple * (3 - 2 * ripple) * (.45 + .55 * smooth(-.35, .35, layers(5, 1021, 3)))
    grain, coarse = layers(256, 1031, 2), layers(64, 1041, 3)
    height = .2 + drift * .3 + ripple * .30 + grain * .02
    tone = (ripple - .4) * 17 + grain * 7 + coarse * 4 + (drift - .5) * 10
    color = np.asarray([206, 176, 128], np.float32) + tone[..., None] * [1, .96, .84]
    return height, color, .95 - .06 * smooth(.3, .9, grain), 7


def packed_sand():
    # Sand that wheels and feet pressed hard, with a thin broken crust, loose rests and small stones.
    base = layers(7, 1101, 6, .55) * .5 + .5
    plates = Cells(24, 1111, .9)
    crust = smooth(-.15, .3, layers(6, 1121, 4))
    crack = (1 - smooth(.01, .06, plates.second - plates.first)) * crust
    fine, grain = layers(96, 1131, 3), layers(256, 1141, 2)
    pebbles = Cells(70, 1151).stones(.22, .08, .30)
    height = .34 + base * .26 + crust * (.08 + plates.random(0) * .06) - crack * .15 + fine * .05 + pebbles * .2
    tone = (base - .5) * 28 + (crust - .5) * 9 + fine * 9 + grain * 5 - crack * 24
    color = np.asarray([184, 150, 104], np.float32) + tone[..., None] * [1, .95, .84]
    color = paint(color, [150, 132, 106], fine * 14, smooth(.03, .25, pebbles) * .85)
    return height, color, np.full_like(height, .93), 8


def gravel_plain():
    # The wind carried the sand away and left a pavement of dark, polished stones.
    bed = layers(9, 1201, 5) * .5 + .5
    grain = layers(256, 1211, 2)
    height, color = bed * .24 + grain * .012, np.asarray([178, 148, 106], np.float32) + ((bed - .5) * 26 + grain * 8)[..., None]
    share = .35 + .5 * smooth(-.35, .3, layers(6, 1221, 4))
    for cells, tall, most in ((Cells(128, 1231), .22, 1.), (Cells(72, 1241), .36, .7), (Cells(27, 1251), .52, .24)):
        stones = cells.stones(share * most, .22, .50)
        shade = (cells.random(1) - .5) * 46 + stones * 16 - 10
        warm = (cells.random(2) - .3) * 26
        tint = np.stack([126 + warm, 108 + warm * .5, 88 - warm * .1], -1) + shade[..., None]
        level = stones * tall + height * .4
        top = (stones > .03) & (level > height)
        color, height = np.where(top[..., None], tint, color), np.where(top, level, height)
    return height, color, np.full_like(height, .86), 8


def dry_riverbed():
    # Clay that dried after the last flood: plates in two sizes with raised rims, and sand in the wide cracks.
    plates, small = Cells(13, 1301, .5), Cells(38, 1311, .5)
    gap, split = plates.second - plates.first, small.second - small.first
    crack, fissure = 1 - smooth(.03, .13, gap), (1 - smooth(.02, .10, split)) * (plates.random(3) < .7)
    rim = np.exp(-((gap - .19) / .08) ** 2)
    fine, soft = layers(128, 1321, 3), layers(10, 1331, 4) * .5 + .5
    height = .5 + plates.random(0) * .12 + rim * .10 + soft * .08 + fine * .02 - crack * .42 - fissure * .16
    tone = (plates.random(1) - .5) * 20 + rim * 11 + (soft - .5) * 14 + fine * 6 - fissure * 34
    color = np.asarray([172, 146, 112], np.float32) + tone[..., None] * [1, .95, .86]
    color = paint(color, [122, 94, 62], fine * 14, crack * .85)
    return height, color, .90 + .05 * crack, 9


def desert_rock():
    # The same broken layers as at home, warm in color, with sand in every hollow.
    height, color, rough, relief = rock()
    grey = color.mean(-1, keepdims=True)
    color = np.asarray([172, 134, 92], np.float32) + (grey - grey.mean()) * [1.05, .95, .80]
    sand = smooth(.44, .20, height + layers(24, 1411, 3) * .06)
    color = paint(color, [204, 172, 122], layers(128, 1421, 3) * 9, sand * .9)
    return np.maximum(height, .26 + layers(12, 1431, 3) * .02), color, rough, relief


# These belong to one climate, all others to the terrain of every map.
CLIMATES = {'fine_sand': 'desert', 'packed_sand': 'desert', 'gravel_plain': 'desert', 'dry_riverbed': 'desert', 'desert_rock': 'desert', 'golden_grass': 'autumn', 'wet_dirt': 'autumn', 'mossy_concrete': 'autumn', 'fresh_snow': 'winter', 'trampled_snow': 'winter', 'frozen_mud': 'winter'}

# Texture name, recipe and average color. The averages keep the ground as bright as the maps were tuned for.
SURFACES = {
    'rocky_scrub': (grass, (107, 114, 82)), 'dry_dirt': (dirt, (127, 108, 81)), 'cracked_earth': (mud, (96, 81, 62)),
    'bedrock': (rock, (130, 128, 118)), 'crushed_gravel': (gravel, (121, 117, 103)), 'concrete_base': (concrete, (152, 150, 138)),
    'dark_ash': (ash, (68, 66, 59)),
    'fresh_snow': (fresh_snow, (212, 218, 226)), 'trampled_snow': (trampled_snow, (170, 173, 176)), 'frozen_mud': (frozen_mud, (112, 106, 98)),
    'fine_sand': (fine_sand, (188, 160, 116)), 'packed_sand': (packed_sand, (166, 136, 96)), 'gravel_plain': (gravel_plain, (144, 121, 90)),
    'dry_riverbed': (dry_riverbed, (156, 131, 99)), 'desert_rock': (desert_rock, (152, 122, 87)),
    'golden_grass': (golden_grass, (146, 120, 70)), 'wet_dirt': (wet_dirt, (108, 86, 60)), 'mossy_concrete': (mossy_concrete, (138, 134, 116)),
}


def halve(values):
    return (values[::2, ::2] + values[1::2, ::2] + values[::2, 1::2] + values[1::2, 1::2]) / 4


def wide_average(values, reach=48):
    """Average of the surroundings, repeated at the border."""
    for axis in (0, 1):
        padded = np.concatenate([np.take(values, range(-reach, 0), axis), values, np.take(values, range(reach + 1), axis)], axis)
        total = np.cumsum(padded, axis, dtype=np.float64)
        upper = np.take(total, range(2 * reach + 1, 2 * reach + 1 + SIZE), axis)
        values = ((upper - np.take(total, range(SIZE), axis)) / (2 * reach + 1)).astype(np.float32)
    return values


def save(name, pixels):
    folder = OUTPUT / CLIMATES.get(name.rsplit('_', 1)[0], 'terrain') / 'ground'
    folder.mkdir(parents=True, exist_ok=True)
    Image.fromarray(np.clip(np.rint(pixels), 0, 255).astype(np.uint8)).save(folder / name, optimize=True)


def author(name):
    recipe, average = SURFACES[name]
    height, color, rough, relief = recipe()
    height = height.astype(np.float32)
    # Patches of a different brightness are what the eye finds again in the next tile, so only fine structure stays.
    color = color - .8 * (np.stack([wide_average(color[..., c].astype(np.float32)) for c in range(3)], -1) - color.mean((0, 1)))
    cavity = np.clip((height - wide_average(height, 5)) * 2.2, -.45, 0)
    color = color * (1 + cavity[..., None] * .55)
    color = color + np.asarray(average) - color.mean((0, 1))
    small = halve(height)
    dx = (np.roll(small, -1, 1) - np.roll(small, 1, 1)) * relief
    dy = (np.roll(small, -1, 0) - np.roll(small, 1, 0)) * relief
    normal = np.stack([-dx, -dy, np.ones_like(dx)], -1)
    normal /= np.linalg.norm(normal, axis=2)[..., None]
    low, high = np.percentile(height, (1, 99))
    level = np.clip((small - low) / (high - low), 0, 1)
    save(f'{name}_base.png', color)
    save(f'{name}_normal.png', (normal * .5 + .5) * 255)
    save(f'{name}_orm.png', np.stack([1 + halve(cavity), np.clip(halve(rough), .2, .99), level], -1) * 255)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('names', nargs='*', help='only these textures')
    parser.add_argument('--output', type=Path, default=OUTPUT)
    options = parser.parse_args()
    OUTPUT = options.output
    for name in options.names or SURFACES:
        author(name)
        print('Authored', name, flush=True)
