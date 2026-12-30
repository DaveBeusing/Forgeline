"""Real openings, roof courses and fittings for the near form of the settlement buildings.

The painted cells of the reduced forms and the openings here share one layout, so a switch between the forms keeps every
window in its place. Lengths are metres.
"""
import math
import numpy as np

# Openings inside a wall cell: left, top, right, bottom as shares of the drawn part, from its top left corner.
NARROW = (.268, .191, .732, .721)
WIDE = (.169, .191, .831, .721)
DOOR = (.312, .213, .688, 1.)
REVEAL = .17


class Facade:
    """Places faces on a wall by the distance along it, the height and the distance in front of it."""

    def __init__(self, mesh, start, end):
        self.mesh, self.start = mesh, np.asarray(start, float)
        span = np.asarray(end, float) - self.start
        self.length = float(np.linalg.norm(span))
        self.along = span / self.length
        self.out = np.array([-self.along[1], self.along[0]])

    def at(self, s, y, o=0.):
        x, z = self.start + self.along * s + self.out * o
        return x, y, z

    def rect(self, s0, s1, y0, y1, o, cell, span=(0, 0, 1, 1)):
        self.mesh.quad(self.at(s0, y0, o), self.at(s1, y0, o), self.at(s1, y1, o), self.at(s0, y1, o), cell, span=span)

    def block(self, s0, s1, y0, y1, o0, o1, cell, faces='flrtb', top=None):
        """A box on the wall without its hidden back."""
        a, m = self.at, self.mesh
        if 'f' in faces:
            self.rect(s0, s1, y0, y1, o1, cell)
        if 'l' in faces:
            m.quad(a(s0, y0, o0), a(s0, y0, o1), a(s0, y1, o1), a(s0, y1, o0), cell)
        if 'r' in faces:
            m.quad(a(s1, y0, o1), a(s1, y0, o0), a(s1, y1, o0), a(s1, y1, o1), cell)
        if 't' in faces:
            m.quad(a(s0, y1, o1), a(s1, y1, o1), a(s1, y1, o0), a(s0, y1, o0), top or cell)
        if 'b' in faces:
            m.quad(a(s0, y0, o0), a(s1, y0, o0), a(s1, y0, o1), a(s0, y0, o1), cell)

    def recess(self, s0, s1, y0, y1, depth, cell, floor=True):
        """The four sides of an opening that goes into the wall."""
        a, m = self.at, self.mesh
        m.quad(a(s0, y0, 0), a(s0, y0, -depth), a(s0, y1, -depth), a(s0, y1, 0), cell)
        m.quad(a(s1, y0, -depth), a(s1, y0, 0), a(s1, y1, 0), a(s1, y1, -depth), cell)
        m.quad(a(s0, y1, -depth), a(s1, y1, -depth), a(s1, y1, 0), a(s0, y1, 0), cell)
        if floor:
            m.quad(a(s0, y0, 0), a(s1, y0, 0), a(s1, y0, -depth), a(s0, y0, -depth), cell)

    def framed(self, s0, width, y0, height, cell, hole):
        """The wall around an opening, with the picture of the complete cell. Returns the opening."""
        left, top, right, bottom = hole
        a, b, low, high = s0 + left * width, s0 + right * width, y0 + (1 - bottom) * height, y0 + (1 - top) * height
        end, roof = s0 + width, y0 + height
        self.rect(s0, a, y0, roof, 0, cell, (0, 0, left, 1))
        self.rect(b, end, y0, roof, 0, cell, (right, 0, 1, 1))
        self.rect(a, b, high, roof, 0, cell, (left, 0, right, top))
        if bottom < 1:
            self.rect(a, b, y0, low, 0, cell, (left, bottom, right, 1))
        return a, b, low, high


def is_wide(style):
    return style.startswith(('panel', 'sheet'))


def note(f, s0, s1, sill):
    """Remembers an opening from which soldiers can look out: its middle, its lower edge and the way out."""
    x, _, z = f.at((s0 + s1) / 2, 0)
    f.mesh.openings.append((x, z, sill, f.out[0], f.out[1]))


def window(f, s0, width, y0, height, style, dark, rng, rich, shutter=None, proud=.14):
    """One wall bay with a window. The rich form adds a casing, bars and shutters for low houses.
    Nothing stands further in front of the wall than the given distance, so the model keeps its size."""
    hole = WIDE if is_wide(style) else NARROW
    cell = f"{style}.{'window_dark' if dark else 'window'}"
    a, b, low, high = f.framed(s0, width, y0, height, cell, hole)
    trim = f'{style}.trim'
    f.recess(a, b, low, high, REVEAL, trim)
    note(f, a, b, low)
    kind = rng.random()
    if dark and kind < .7:
        f.rect(a, b, low, high, -REVEAL, 'pane_boarded' if kind < .25 else 'pane_broken')
    elif not dark and kind < .12:
        f.rect(a, b, low, high, -REVEAL, 'pane_blind')
    else:
        f.rect(a, b, low, high, -REVEAL, cell, hole)
    if proud > 0:
        f.block(a - .1, b + .1, low - .09, low, 0, proud, trim, 'flrt' if rich else 'ft')
    if not rich:
        return
    edge = min(.05, proud)
    for s, t in ((a - .09, a), (b, b + .09)):
        f.block(s, t, low, high + .1, 0, edge, trim, 'fl' if s < a else 'fr')
    f.block(a, b, high, high + .1, 0, edge, trim, 'ft')
    middle = (a + b) / 2
    if not dark:
        f.block(middle - .03, middle + .03, low, high, -REVEAL, -REVEAL + .05, trim, 'flr')
        rail = low + (high - low) * .68
        f.block(a, b, rail - .025, rail + .025, -REVEAL, -REVEAL + .05, trim, 'ftb')
    if shutter and rng.random() < .9:
        leaf = min((b - a) / 2, a - s0 - .12, s0 + width - b - .12)
        if leaf > .25:
            for s in (a - .1 - leaf, b + .1):
                if not dark or rng.random() < .5:
                    f.block(s, s + leaf, low, high, 0, .06, shutter, 'flrt')
    if not dark and kind > .82 and proud > .12:
        f.block(a, b, low - .02, low + .16, .14, .34, 'timber', 'flrb', top='leaf_green')
        f.rect(a, b, low + .1, low + .3, .22, 'leaf_olive')


def entrance(f, s0, width, y0, height, style, rng, leaf=None, canopy=True):
    """One wall bay with a recessed door."""
    a, b, low, high = f.framed(s0, width, y0, height, f'{style}.door', DOOR)
    trim = f'{style}.trim'
    f.recess(a, b, low, high, REVEAL, trim)
    leaf = leaf or f'{style}.door'
    light = low + (high - low) * .84
    f.rect(a, b, low, light, -REVEAL, leaf, DOOR if leaf.endswith('.door') else (0, 0, 1, 1))
    f.rect(a, b, light, high, -REVEAL, 'glass')
    f.block(a, b, light - .03, light + .03, -REVEAL, -REVEAL + .06, trim, 'ftb')
    for s, t in ((a - .12, a), (b, b + .12)):
        f.block(s, t, low, high + .12, 0, .06, trim, 'fl' if s < a else 'fr')
    f.block(a, b, high, high + .12, 0, .06, trim, 'ft')
    f.block(a - .3, a - .18, high - .35, high - .1, 0, .14, 'lamp')
    if canopy:
        f.block(a - .3, b + .3, high + .2, high + .28, 0, .8, 'timber', top='roof_sheet')
        for s in (a - .2, b + .2):
            f.mesh.beam(f.at(s, high - .35, .02), f.at(s, high + .2, .65), .035, 'timber')


def shopfront(f, s0, width, y0, height, style, sign, rng, door=False):
    """Glass behind a low wall, between pillars and below a sign."""
    pillar, base, head = .16, .32, height * .81
    a, b = s0 + pillar, s0 + width - pillar
    f.block(s0, a, y0, y0 + height, -REVEAL, .06, f'{style}.trim', 'fr')
    f.block(b, s0 + width, y0, y0 + height, -REVEAL, .06, f'{style}.trim', 'fl')
    low = y0 + (.02 if door else base)
    if not door:
        note(f, a, b, low)
        f.block(a, b, y0, low, -REVEAL, .02, 'stone', 'ft')
    pane = (.05, .16, .95, .88)
    f.rect(a, b, low, y0 + head, -REVEAL, 'door_steel' if door and rng.random() < .3 else 'shopfront', pane)
    for t in ((.36, .64) if door else (.5,)):
        s = a + (b - a) * t
        f.block(s - .04, s + .04, low, y0 + head, -REVEAL, -REVEAL + .07, 'metal', 'flr')
    f.block(a, b, y0 + head * .78, y0 + head * .78 + .06, -REVEAL, -REVEAL + .07, 'metal', 'ftb')
    f.block(s0, s0 + width, y0 + head, y0 + height, 0, .13, sign, 'flrtb')


def slope(m, bl, br, tr, tl, cell, tile=4., rows_per_cell=7, lift=.075):
    """A tiled roof surface. Every course lies a little above the one below it, so low light draws its edge."""
    bl, br, tr, tl = (np.asarray(p, float) for p in (bl, br, tr, tl))
    columns = max(1, round(max(np.linalg.norm(br - bl), np.linalg.norm(tr - tl)) / tile))
    cells = max(1, round(max(np.linalg.norm(tl - bl), np.linalg.norm(tr - br)) / tile))
    rows = cells * rows_per_cell
    up = np.array([0, lift, 0])

    def at(u, v):
        return (bl * (1 - u) + br * u) * (1 - v) + (tl * (1 - u) + tr * u) * v
    for row in range(rows):
        v0, v1, k = row / rows, (row + 1) / rows, row % rows_per_cell
        span = (0, 1 - (k + 1) / rows_per_cell, 1, 1 - k / rows_per_cell)
        for column in range(columns):
            u0, u1 = column / columns, (column + 1) / columns
            a, b = at(u0, v0), at(u1, v0)
            m.quad(a + up, b + up, at(u1, v1), at(u0, v1), cell, flip=column % 2 == 1, span=span)
            m.quad(a, b, b + up, a + up, cell, span=(0, span[3] - .02, 1, span[3]))


def ribs(m, bl, br, tr, tl, cell, step=1.15, height=.05):
    """Raised seams of a sheet roof, from the eaves to the ridge."""
    bl, br, tr, tl = (np.asarray(p, float) for p in (bl, br, tr, tl))
    count = max(1, round(np.linalg.norm(br - bl) / step))
    along = (br - bl) / np.linalg.norm(br - bl) * .06
    margin = .07 / np.linalg.norm(br - bl)
    up = np.array([0, height, 0])
    for i in range(count + 1):
        t = min(max(i / count, margin), 1 - margin)
        a, b = bl + (br - bl) * t, tl + (tr - tl) * t
        m.quad(a - along, a + up, b + up, b - along, cell, span=(0, 0, .1, 1))
        m.quad(a + up, a + along, b + along, b + up, cell, span=(.9, 0, 1, 1))


def on_slope(bl, br, tr, tl, u, v):
    bl, br, tr, tl = (np.asarray(p, float) for p in (bl, br, tr, tl))
    return (bl * (1 - u) + br * u) * (1 - v) + (tl * (1 - u) + tr * u) * v


def roof_window(m, corners, u, v, width=.8, length=1.2):
    """A glazed frame that lies on the roof."""
    bl, br, tr, tl = (np.asarray(p, float) for p in corners)
    along, rise = br - bl, (tl + tr - bl - br) / 2
    along, rise = along / np.linalg.norm(along), rise / np.linalg.norm(rise)
    normal = np.cross(along, rise)
    centre = on_slope(*corners, u, v)
    x, y = along * width / 2, rise * length / 2
    low = [centre - x - y, centre + x - y, centre + x + y, centre - x + y]
    high = [p + normal * .16 for p in low]
    for i in range(4):
        k = (i + 1) % 4
        m.quad(low[i], low[k], high[k], high[i], 'metal')
    m.quad(*high, 'glass')


def downpipe(m, x, top, z, wall, ground):
    """From the gutter back to the wall and down to the ground."""
    m.beam((x, top, z), (x, top - .35, wall), .045, 'gutter')
    m.beam((x, top - .35, wall), (x, ground, wall), .045, 'gutter')


def rafters(m, x0, x1, eaves, wall, low, step=1.):
    """Ends of the roof timber below the eaves."""
    count = max(1, round((x1 - x0) / step))
    for i in range(count + 1):
        x = x0 + (x1 - x0) * i / count
        m.beam((x, low + .02, eaves), (x, wall[1], wall[0]), .05, 'timber')


def pots(m, x, z, top, count=2):
    """Clay pots on a chimney."""
    for i in range(count):
        offset = (i - (count - 1) / 2) * .34
        m.cylinder(x + offset, z, top - .32, top, .13, .1, 'roof_tile_red', 8, 'rubber')


def aerial(m, x, z, y0, y1):
    """A television aerial: a mast with short cross bars."""
    m.beam((x, y0, z), (x, y1, z), .025, 'metal')
    m.beam((x - .6, y1 - .12, z), (x + .6, y1 - .12, z), .018, 'metal')
    for i in range(3):
        s = x - .48 + i * .48
        m.beam((s, y1 - .12, z - .3), (s, y1 - .12, z + .3), .014, 'metal')


def dish(f, s, y, radius=.34):
    """A satellite dish on a wall arm."""
    f.mesh.beam(f.at(s, y - .3, 0), f.at(s, y, .16), .03, 'metal')
    centre, points = np.array(f.at(s, y, .18)), []
    out = np.array([f.out[0], .5, f.out[1]])
    out /= np.linalg.norm(out)
    side = np.array([f.along[0], 0, f.along[1]])
    up = np.cross(out, side)
    up *= math.copysign(1, up[1])
    for k in range(8):
        a = math.pi / 4 * k
        points.append(centre + radius * (math.cos(a) * side + math.sin(a) * up))
    if np.dot(np.cross(points[1] - points[0], points[2] - points[0]), out) < 0:
        points.reverse()
    f.mesh.polygon(points, f.mesh.inner_uvs('paint_white', 8))
    f.mesh.polygon(points[::-1], f.mesh.inner_uvs('metal', 8, -1))
    f.mesh.beam(centre, centre + out * .28 - up * .05, .02, 'metal')


def balcony(f, s0, s1, floor, depth, panel, rng):
    """A slab with closed parapet panels, a hand rail and some things of the tenants."""
    f.block(s0, s1, floor - .12, floor, 0, depth, 'concrete')
    t = .06
    f.block(s0, s1, floor + .05, floor + .88, depth - t, depth, panel, 'flrt')
    f.mesh.quad(f.at(s1, floor + .05, depth - t), f.at(s0, floor + .05, depth - t), f.at(s0, floor + .88, depth - t), f.at(s1, floor + .88, depth - t), panel)
    for s, side in ((s0, 'l'), (s1 - t, 'r')):
        f.block(s, s + t, floor + .05, floor + .88, 0, depth - t, panel, 'lrt')
    f.block(s0, s1, floor + .92, floor + .98, depth - .08, depth, 'metal', 'ftb')
    thing = rng.random()
    middle = (s0 + s1) / 2
    if thing < .28:
        a = s0 + .2
        f.rect(a, a + 1.1, floor + .25, floor + .95, depth + .012, ('cloth_white', 'cloth_red', 'cloth_blue')[rng.integers(3)])
    elif thing < .5:
        f.block(s0 + .3, middle, floor + .86, floor + 1.04, depth - .3, depth - .07, 'timber', 'flrb', top='leaf_green')
    elif thing < .65:
        f.block(middle, middle + .8, floor, floor + 1.5, .05, .5, 'wood_dark.plain', 'flrt')


def stairs(m, x0, x1, z0, z1, top, steps, cell='concrete'):
    """Steps that go down along +z from the wall at z0."""
    depth, height = (z1 - z0) / steps, top / steps
    for i in range(steps):
        y = top - i * height
        a = z0 + i * depth
        m.quad((x0, y, a + depth), (x1, y, a + depth), (x1, y, a), (x0, y, a), cell)
        m.quad((x0, y - height, a + depth), (x1, y - height, a + depth), (x1, y, a + depth), (x0, y, a + depth), cell)
        m.quad((x1, 0, a + depth), (x1, 0, a), (x1, y, a), (x1, y, a + depth), cell)
        m.quad((x0, 0, a), (x0, 0, a + depth), (x0, y, a + depth), (x0, y, a), cell)


def railing(m, points, height=1., cell='metal', post=2.):
    """Two rails on posts along a line of points."""
    for start, end in zip(points, points[1:]):
        start, end = np.asarray(start, float), np.asarray(end, float)
        count = max(1, round(np.linalg.norm(end - start) / post))
        up = np.array([0, height, 0])
        for share in (.5, 1):
            m.beam(start + up * share, end + up * share, .025, cell)
        for i in range(count + 1):
            foot = start + (end - start) * i / count
            m.beam(foot, foot + up, .03, cell)


def ladder(m, x, z, y0, y1, out, width=.45, step=.75, cell='metal'):
    """A ladder on a wall that looks along the direction out, given as (x, z)."""
    side = np.array([-out[1], 0, out[0]]) * width / 2
    foot = np.array([x, 0, z])
    for s in (-1, 1):
        m.beam(foot + s * side + (0, y0, 0), foot + s * side + (0, y1, 0), .035, cell)
    for i in range(int((y1 - y0) / step)):
        y = np.array([0, y0 + step * (i + .5), 0])
        m.beam(foot - side + y, foot + side + y, .02, cell)


def ring(m, x, z, y0, y1, radius, cell, sides):
    """A band around a round building."""
    m.cylinder(x, z, y0, y1, radius, radius, cell, sides, cell)


def round_railing(m, x, z, y, radius, sides, height=1.):
    points = [(x + radius * math.sin(2 * math.pi * k / sides), y, z + radius * math.cos(2 * math.pi * k / sides)) for k in range(sides + 1)]
    for start, end in zip(points, points[1:]):
        for share in (.5, 1):
            m.beam((start[0], y + height * share, start[2]), (end[0], y + height * share, end[2]), .025, 'metal')
        m.beam(start, (start[0], y + height, start[2]), .03, 'metal')


def roof_vent(m, x, z, y, height=.7, radius=.16):
    m.cylinder(x, z, y, y + height, radius, radius, 'metal', 6)
    m.cylinder(x, z, y + height, y + height + .2, radius * 1.9, .03, 'metal', 6, 'metal')


def roof_unit(m, x, z, y, half=(.9, .55, .7)):
    """An air handling unit with a grille and a fan."""
    m.box((x - half[0], y + .12, z - half[2]), (x + half[0], y + .12 + half[1] * 2, z + half[2]), 'metal')
    top = y + .12 + half[1] * 2
    m.cylinder(x, z, top, top + .12, half[2] * .7, half[2] * .7, 'rubber', 10, 'grille')
    m.quad((x - half[0] * .8, y + .3, z + half[2] + .01), (x + half[0] * .8, y + .3, z + half[2] + .01),
           (x + half[0] * .8, top - .15, z + half[2] + .01), (x - half[0] * .8, top - .15, z + half[2] + .01), 'grille')
