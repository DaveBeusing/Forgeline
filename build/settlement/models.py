"""Grow houses, blocks, halls, vehicles, field crops and trees from short recipes.

A model is a function of its recipe, its seed and the wanted detail. Buildings have three forms: 2 is the near form with
real openings, 1 and 0 are the reduced forms with painted windows. Everything else has the forms 1 and 0, and field crops
have the closed form -1 for the far view. Units are metres, +Y is up and the entrance faces +Z. All forms share one outline
and the same windows, so switching between them is hard to see.
"""
import math
import numpy as np
import city
import desert
import details
import industry
import landmarks
import near
import props
from surfaces import uv_rect

BAY = 3.0       # width of one wall panel
STOREY = near.STOREY
PARTS = ('walls', 'floors', 'roof', 'fittings')   # order of the triangles in a file


class Mesh:
    def __init__(self, seed=0, wear=0.):
        self.positions, self.normals, self.uvs, self.indices = [], [], [], []
        self.part, self.parts = PARTS[0], []
        # Windows of the near form, and the edge (x0, z0, x1, z1) and height of a flat roof.
        self.openings, self.flat = [], None
        # Wear repeats in every form. The near form draws its own details from a second stream.
        self.wear, self.wear_share = np.random.default_rng(seed + 7000), wear
        self.extra = np.random.default_rng(seed + 9000)

    @staticmethod
    def inner_uvs(cell, sides, turn=1):
        """A small ring in the middle of a cell, for round pieces of one colour."""
        u0, v0, u1, v1 = uv_rect(cell)
        angles = [2 * math.pi * k / sides * turn for k in range(sides)]
        return [((u0 + u1) / 2 + (u1 - u0) / 8 * math.cos(a), (v0 + v1) / 2 - (v1 - v0) / 8 * math.sin(a)) for a in angles]

    def polygon(self, points, uvs, normals=None):
        points = np.asarray(points, float)
        if normals is None:
            normal = np.cross(points[1] - points[0], points[2] - points[0])
            if np.linalg.norm(normal) < 1e-9:
                normal = np.cross(points[2] - points[0], points[-1] - points[0])
            length = np.linalg.norm(normal)
            if length < 1e-9:
                return
            normals = [normal / length] * len(points)
        first = len(self.positions)
        self.positions.extend(points)
        self.normals.extend(normals)
        self.uvs.extend(uvs)
        for i in range(1, len(points) - 1):
            self.indices.extend((first, first + i, first + i + 1))
            self.parts.append(PARTS.index(self.part))

    def quad(self, bl, br, tr, tl, cell, flip=False, span=(0, 0, 1, 1)):
        """Counter-clockwise seen from outside. The span selects a part of the cell, measured from its top left."""
        u0, v0, u1, v1 = uv_rect(cell)
        a, b, c, d = span
        left, right = u0 + (u1 - u0) * a, u0 + (u1 - u0) * c
        top, bottom = v0 + (v1 - v0) * b, v0 + (v1 - v0) * d
        if flip:
            left, right = right, left
        self.polygon((bl, br, tr, tl), ((left, bottom), (right, bottom), (right, top), (left, top)))

    def triangle(self, a, b, c, cell, width):
        """Gable: a and b on the eaves, c at the ridge."""
        u0, v0, u1, v1 = uv_rect(cell)
        a, b, c = (np.asarray(p, float) for p in (a, b, c))
        t = np.dot(c - a, b - a) / np.dot(b - a, b - a)
        self.polygon((a, b, c), ((u0, v1), (u1, v1), (u0 + (u1 - u0) * t, v0)))

    def sheet(self, bl, br, tr, tl, cell, tile=4.0):
        """A larger surface, split so that every piece shows one cell without stretching."""
        bl, br, tr, tl = (np.asarray(p, float) for p in (bl, br, tr, tl))
        columns = max(1, round(max(np.linalg.norm(br - bl), np.linalg.norm(tr - tl)) / tile))
        rows = max(1, round(max(np.linalg.norm(tl - bl), np.linalg.norm(tr - br)) / tile))

        def at(u, v):
            return (bl * (1 - u) + br * u) * (1 - v) + (tl * (1 - u) + tr * u) * v
        for row in range(rows):
            for column in range(columns):
                u, v, w, h = column / columns, row / rows, 1 / columns, 1 / rows
                corners = at(u, v), at(u + w, v), at(u + w, v + h), at(u, v + h)
                if len({tuple(np.round(p, 6)) for p in corners}) == 4:
                    self.quad(*corners, cell, flip=(row + column) % 2 == 1)
                else:
                    unique = [p for i, p in enumerate(corners) if not np.allclose(p, corners[i - 1])]
                    if len(unique) == 3:
                        self.triangle(*unique, cell, w)

    def box(self, lo, hi, cell, top=None, bottom=False, tile=None):
        (x0, y0, z0), (x1, y1, z1) = lo, hi
        faces = [
            ((x0, y0, z1), (x1, y0, z1), (x1, y1, z1), (x0, y1, z1), cell),
            ((x1, y0, z0), (x0, y0, z0), (x0, y1, z0), (x1, y1, z0), cell),
            ((x1, y0, z1), (x1, y0, z0), (x1, y1, z0), (x1, y1, z1), cell),
            ((x0, y0, z0), (x0, y0, z1), (x0, y1, z1), (x0, y1, z0), cell),
            ((x0, y1, z1), (x1, y1, z1), (x1, y1, z0), (x0, y1, z0), top or cell)]
        if bottom:
            faces.append(((x0, y0, z0), (x1, y0, z0), (x1, y0, z1), (x0, y0, z1), cell))
        for *corners, name in faces:
            if tile:
                self.sheet(*corners, name, tile)
            else:
                self.quad(*corners, name)

    def turned_box(self, centre, half, yaw, cell, pitch=0.):
        """Free-standing box, used for debris."""
        c, s, p, q = math.cos(yaw), math.sin(yaw), math.cos(pitch), math.sin(pitch)
        x, y, z = np.array([c * p, q, -s * p]), np.array([-c * q, p, s * q]), np.array([s, 0, c])
        axes = [axis * size for axis, size in zip((x, y, z), half)]
        centre = np.asarray(centre, float)
        for i in range(3):
            n, a, b = axes[i], axes[(i + 1) % 3], axes[(i + 2) % 3]
            m = centre + n
            self.quad(m - a - b, m + a - b, m + a + b, m - a + b, cell)
            m = centre - n
            self.quad(m + a - b, m - a - b, m - a + b, m + a + b, cell)

    def cylinder(self, x, z, y0, y1, r0, r1, cell, sides, cap=None, storeys=1):
        for k in range(sides):
            a, b = 2 * math.pi * k / sides, 2 * math.pi * (k + 1) / sides
            for s in range(storeys):
                t, w = s / storeys, (s + 1) / storeys
                low, high = r0 + (r1 - r0) * t, r0 + (r1 - r0) * w
                ya, yb = y0 + (y1 - y0) * t, y0 + (y1 - y0) * w
                na, nb = np.array([math.sin(a), 0, math.cos(a)]), np.array([math.sin(b), 0, math.cos(b)])
                u0, v0, u1, v1 = uv_rect(cell)
                self.polygon(((x + low * na[0], ya, z + low * na[2]), (x + low * nb[0], ya, z + low * nb[2]),
                              (x + high * nb[0], yb, z + high * nb[2]), (x + high * na[0], yb, z + high * na[2])),
                             ((u0, v1), (u1, v1), (u1, v0), (u0, v0)), (na, nb, nb, na))
        if cap and r1 > .01:
            u0, v0, u1, v1 = uv_rect(cap)
            ring = [2 * math.pi * k / sides for k in range(sides)]
            self.polygon([(x + r1 * math.sin(a), y1, z + r1 * math.cos(a)) for a in ring],
                         [((u0 + u1) / 2 + (u1 - u0) / 2 * math.sin(a), (v0 + v1) / 2 + (v1 - v0) / 2 * math.cos(a)) for a in ring])

    def beam(self, start, end, radius, cell):
        """A thin square member between two points."""
        start, end = np.asarray(start, float), np.asarray(end, float)
        axis = (end - start) / np.linalg.norm(end - start)
        side = np.cross(axis, (0, 1, 0) if abs(axis[1]) < .9 else (1, 0, 0))
        side *= radius / np.linalg.norm(side)
        up = np.cross(side, axis)
        up *= radius / np.linalg.norm(up)
        ring = (side + up, -side + up, -side - up, side - up)
        for i in range(4):
            a, b = ring[i], ring[(i + 1) % 4]
            points = [start + a, start + b, end + b, end + a]
            if np.dot(np.cross(points[1] - points[0], points[2] - points[0]), a + b) < 0:
                points = [points[1], points[0], points[3], points[2]]
            self.quad(*points, cell)

    def blob(self, centre, radius, cell, sides, rings, rng, rough=.16):
        """Closed lumpy crown with soft normals."""
        centre, radius = np.asarray(centre, float), np.asarray(radius, float)
        bump = 1 + rng.uniform(-rough, rough, (rings + 1, sides))
        u0, v0, u1, v1 = uv_rect(cell)

        def point(r, k):
            lat, lon = math.pi * (r / rings - .5), 2 * math.pi * k / sides
            unit = np.array([math.cos(lat) * math.sin(lon), math.sin(lat), math.cos(lat) * math.cos(lon)])
            scale = bump[r, k % sides] if 0 < r < rings else 1
            normal = unit / radius
            return centre + radius * unit * scale, normal / np.linalg.norm(normal), \
                (u0 + (u1 - u0) * abs(((k + sides % 2 / 4) * 2 / sides) % 2 - 1), v1 + (v0 - v1) * r / rings)
        for r in range(rings):
            for k in range(sides):
                corners = [point(r, k), point(r, k + 1), point(r + 1, k + 1), point(r + 1, k)]
                if r == 0:
                    corners = corners[1:]
                elif r == rings - 1:
                    corners = corners[:3]
                self.polygon([c[0] for c in corners], [c[2] for c in corners], [c[1] for c in corners])


def wall(m, start, end, y0, storeys, style, rng, fine, door=False, windows=.75, dark=.08, storey=STOREY, front=None,
         rich=True, shutter=None, leaf=None, canopy=True, sign='sign_red', proud=.14):
    """One facade from start to end, seen from outside with start on the left."""
    start, end = np.asarray(start, float), np.asarray(end, float)
    bays = max(1, round(np.linalg.norm(end - start) / BAY))
    entrance = bays // 2 if door else -1
    face = details.Facade(m, start, end)
    width = face.length / bays
    m.part = 'walls'
    columns = [windows >= 1 or rng.random() < windows for _ in range(bays)]
    if bays >= 2 and windows > 0 and not any(columns):
        columns[rng.integers(bays)] = True
    for level in range(storeys):
        for bay in range(bays):
            a, b = start + (end - start) * bay / bays, start + (end - start) * (bay + 1) / bays
            low, high = y0 + level * storey, y0 + (level + 1) * storey
            if front and level == 0:
                cell = front if bay != entrance else f'{style}.door'
            elif level == 0 and bay == entrance:
                cell = f'{style}.door'
            elif columns[bay]:
                cell = f'{style}.window_dark' if rng.random() < dark else f'{style}.window'
            else:
                cell = f'{style}.plain'
            if m.wear.random() < m.wear_share and cell.endswith('.plain'):
                cell = f'{style}.worn'
            kind, at = cell.rpartition('.')[2], bay * width
            if fine < 2 or kind in ('plain', 'worn'):
                m.quad((a[0], low, a[1]), (b[0], low, b[1]), (b[0], high, b[1]), (a[0], high, a[1]), cell)
            elif front and level == 0:
                details.shopfront(face, at, width, low, storey, style, sign, m.extra, door=kind == 'door')
            elif kind == 'door':
                details.entrance(face, at, width, low, storey, style, m.extra, leaf, canopy)
            else:
                details.window(face, at, width, low, storey, style, kind == 'window_dark', m.extra, rich, shutter, proud)


def block_walls(m, x0, z0, x1, z1, y0, storeys, style, rng, fine, ends=.4, **options):
    door = options.pop('door', True)
    windows = options.pop('windows', .8)
    front = options.pop('front', None)
    wall(m, (x0, z1), (x1, z1), y0, storeys, style, rng, fine, door=door, windows=windows, front=front, **options)
    wall(m, (x1, z0), (x0, z0), y0, storeys, style, rng, fine, windows=windows, **options)
    wall(m, (x1, z1), (x1, z0), y0, storeys, style, rng, fine, windows=ends, **options)
    wall(m, (x0, z0), (x0, z1), y0, storeys, style, rng, fine, windows=ends, **options)


def gable_roof(m, x0, z0, x1, z1, y, rise, cell, gable, fine, over=.5, hip=0., ground=0.):
    """Ridge along x. A hip moves the ridge ends inwards."""
    mid = (z0 + z1) / 2
    drop = over * rise / ((z1 - z0) / 2)
    left, right, low, back, front = x0 - over, x1 + over, y - drop, z0 - over, z1 + over
    a, b = (left + hip, y + rise, mid), (right - hip, y + rise, mid)
    m.part = 'roof'
    courses = fine == 2 and ('tile' in cell or 'slate' in cell)
    for corners in (((left, low, front), (right, low, front), b, a), ((right, low, back), (left, low, back), a, b)):
        if courses:
            details.slope(m, *corners, cell)
        else:
            m.sheet(*corners, cell)
            if fine == 2:
                details.ribs(m, *corners, cell)
    if hip:
        for corners in (((right, low, front), (right, low, back), b, b), ((left, low, back), (left, low, front), a, a)):
            if courses:
                details.slope(m, *corners, cell)
            else:
                m.triangle(*corners[:3], cell, 1)
    else:
        m.part = 'walls'
        if fine == 2 and gable.endswith('.window'):
            gable = near.attic_windows(m, x0, z0, x1, z1, y, rise, gable.partition('.')[0])
        m.triangle((x1, y, z1), (x1, y, z0), (x1, y + rise, mid), gable, 1)
        m.triangle((x0, y, z0), (x0, y, z1), (x0, y + rise, mid), gable, 1)
        m.part = 'roof'
    if fine:
        # The underside keeps the overhang closed in low views.
        m.quad((left, low, back), (right, low, back), (right, low, front), (left, low, front), 'timber')
        if not hip:
            for x, sign in ((right, 1), (left, -1)):
                for z in (front, back):
                    side = 1 if z == front else -1
                    m.beam((x, low, z), (x, y + rise, mid), .07, 'timber')
        m.beam((a[0], a[1] + .03, mid), (b[0], b[1] + .03, mid), .1, cell)
    if fine == 2:
        near.ridge_and_gutters(m, x0, z0, x1, z1, y, rise, cell, over, hip, ground)


def flat_roof(m, x0, z0, x1, z1, y, cell, wall_cell, fine, parapet=.6):
    t = .3
    m.part = 'roof'
    if m.flat is None or (x1 - x0) * (z1 - z0) > (m.flat[2] - m.flat[0]) * (m.flat[3] - m.flat[1]):
        m.flat = (x0 + t, z0 + t, x1 - t, z1 - t, y)
    m.sheet((x0 + t, y, z1 - t), (x1 - t, y, z1 - t), (x1 - t, y, z0 + t), (x0 + t, y, z0 + t), cell)
    for lo, hi in (((x0, y, z1 - t), (x1, y + parapet, z1)), ((x0, y, z0), (x1, y + parapet, z0 + t)),
                   ((x0, y, z0 + t), (x0 + t, y + parapet, z1 - t)), ((x1 - t, y, z0 + t), (x1, y + parapet, z1 - t))):
        m.box(lo, hi, wall_cell, top='concrete', tile=6 if fine else 12)


def chimney(m, x, z, y0, y1, fine, half=.35):
    m.part = 'fittings'
    if fine == 2:
        m.box((x - half, y0, z - half), (x + half, y1 - .4, z + half), 'brick_bare')
        m.box((x - half - .08, y1 - .52, z - half - .08), (x + half + .08, y1 - .4, z + half + .08), 'concrete', bottom=True)
        m.box((x - half - .06, y0, z - half - .06), (x + half + .06, y0 + .5, z + half + .06), 'gutter')
        details.pots(m, x, z, y1)
        return
    m.box((x - half, y0, z - half), (x + half, y1, z + half), 'brick_bare')
    if fine:
        m.box((x - half - .08, y1 - .18, z - half - .08), (x + half + .08, y1, z + half + .08), 'concrete')


def debris(m, rng, count, x, z, size, cells=('rubble', 'concrete', 'brick_bare')):
    m.part = 'floors'
    for _ in range(count):
        half = rng.uniform(.25, 1, 3) * size
        m.turned_box((rng.uniform(-x, x), half[1] * .5, rng.uniform(-z, z)), half, rng.uniform(0, math.pi),
                     cells[rng.integers(len(cells))], rng.uniform(-.35, .35))


def house(m, r, rng, fine):
    w, d, storeys, style, cell = r['width'] / 2, r['depth'] / 2, r['storeys'], r['wall'], r['roof']
    base = .35
    m.part = 'floors'
    m.box((-w - .08, 0, -d - .08), (w + .08, base, d + .08), 'stone', tile=4 if fine else 9)
    block_walls(m, -w, -d, w, d, base, storeys, style, rng, fine, shutter=r.get('shutter'), leaf=r.get('leaf'), canopy=not r.get('porch'))
    top, rise = base + storeys * STOREY, r['rise']
    gable_roof(m, -w, -d, w, d, top, rise, cell, f"{style}.{'window' if d > 3.4 else 'plain'}", fine, hip=r.get('hip', 0), ground=base)
    cx = r.get('chimney', .5) * w
    chimney(m, cx, .7, top + rise * .5, top + rise + .9, fine)
    if 'wing' in r:
        ww, wd = r['wing']
        x0, x1 = (w - ww, w) if r.get('wing_right', True) else (-w, -w + ww)
        z1 = d + wd
        wall(m, (x0, z1), (x1, z1), base, 1, style, rng, fine, windows=1)
        wall(m, (x1, z1), (x1, d), base, 1, style, rng, fine, windows=.5)
        wall(m, (x0, d), (x0, z1), base, 1, style, rng, fine, windows=.5)
        m.box((x0 - .08, 0, d), (x1 + .08, base, z1 + .08), 'stone', tile=4)
        ridge = (x0 + x1) / 2
        h, y, o = r['wing_rise'], base + STOREY, .4
        deep = max(-d * .2, d - h / rise * d)
        m.part = 'roof'
        for corners in (((x0 - o, y - .2, deep), (x0 - o, y - .2, z1 + o), (ridge, y + h, z1 + o), (ridge, y + h, deep)),
                        ((x1 + o, y - .2, z1 + o), (x1 + o, y - .2, deep), (ridge, y + h, deep), (ridge, y + h, z1 + o))):
            if fine == 2:
                details.slope(m, *corners, cell)
                m.beam((corners[0][0], y - .16, z1 + o - .06), (ridge, y + h - .04, z1 + o - .06), .055, 'timber')
            else:
                m.sheet(*corners, cell)
        m.part = 'walls'
        m.triangle((x0, y, z1), (x1, y, z1), (ridge, y + h, z1), f'{style}.plain', 1)
    if fine == 2:
        near.house(m, r, w, d, base, top, rise, style, BAY)
    elif fine:
        m.box((-.9 + r.get('step', 0), 0, d), (.9 + r.get('step', 0), .3, d + 1.1), 'concrete')
    if fine:
        for x in r.get('dormers', ()):
            y, z = top + rise * .28, d * .62
            if fine == 2:
                near.dormer(m, x, y, z, style, cell)
                continue
            m.box((x - .8, y, z - 1.8), (x + .8, y + 1.3, z), f'{style}.window', top=cell)
            m.box((x - 1, y + 1.3, z - 2), (x + 1, y + 1.45, z + .2), cell)
        if r.get('porch'):
            # An even number of wall panels has its door beside the middle.
            m.part = 'roof'
            bays = max(1, round(2 * w / BAY))
            door = 0 if bays % 2 else w / bays
            m.box((door - 1.9, 2.5, d), (door + 1.9, 2.65, d + 1.8), cell, bottom=fine == 2)
            m.part = 'fittings'
            for x in (door - 1.7, door + 1.7):
                m.beam((x, 0, d + 1.6), (x, 2.5, d + 1.6), .07, 'timber')


def apartment(m, r, rng, fine):
    w, d, storeys, style = r['width'] / 2, r['depth'] / 2, r['storeys'], r['wall']
    base, storey = .7, 2.8
    m.part = 'floors'
    flat = dict(storey=storey, rich=False, proud=.09)
    m.box((-w - .1, 0, -d - .1), (w + .1, base, d + .1), 'concrete', tile=6 if fine else 14)
    broken = r.get('broken')
    if broken:
        # A direct hit opens one end of the block: the storeys behind it stand free.
        cut = w - broken
        wall(m, (-w, d), (cut, d), base, storeys, style, rng, fine, windows=1, dark=.7, **flat)
        wall(m, (cut, -d), (-w, -d), base, storeys, style, rng, fine, windows=1, dark=.7, **flat)
        wall(m, (-w, -d), (-w, d), base, storeys, style, rng, fine, windows=.3, dark=.7, **flat)
        flat_roof(m, -w, -d, cut, d, base + storeys * storey, 'roof_bitumen', f'{style}.plain', fine)
        for level in range(storeys):
            y = base + level * storey
            left = max(0, storeys - 1 - level) / storeys
            reach = cut + broken * left * rng.uniform(.5, 1)
            m.part = 'walls'
            m.quad((cut, y, d), (cut, y, -d), (cut, y + storey, -d), (cut, y + storey, d), 'interior')
            if reach > cut + .5:
                m.part = 'floors'
                m.box((cut, y + storey - .3, -d), (reach, y + storey, d), 'concrete', top='floorboards', bottom=True, tile=6)
                wall(m, (reach, -d), (cut, -d), y, 1, style, rng, fine, windows=.6, dark=1, storey=storey - .3, rich=False, proud=.09)
                if fine == 2:
                    near.torn_edge(m, reach, y + storey, d)
        m.part = 'floors'
        for _ in range(26 if fine else 10):
            half = rng.uniform(.3, 1.4, 3)
            m.turned_box((rng.uniform(cut + 1, w - 1.5), half[1] * .7, rng.uniform(-d + 1.5, d - 1.5)), half,
                         rng.uniform(0, 3), ('rubble', 'concrete', f'{style}.plain')[rng.integers(3)], rng.uniform(-.4, .4))
        m.box((cut, 0, -d), (w, base + .5, d), 'rubble', tile=4)
        if fine == 2:
            near.flat_roof(m, -w, -d, cut, d, base + storeys * storey, .55, 0)
        return
    wall(m, (-w, d), (w, d), base, storeys, style, rng, fine, windows=1, dark=r.get('dark', .1), **flat)
    wall(m, (w, -d), (-w, -d), base, storeys, style, rng, fine, windows=1, dark=r.get('dark', .1), **flat)
    wall(m, (w, d), (w, -d), base, storeys, style, rng, fine, windows=.3, **flat)
    wall(m, (-w, -d), (-w, d), base, storeys, style, rng, fine, windows=.3, **flat)
    top = base + storeys * storey
    flat_roof(m, -w, -d, w, d, top, r.get('roof', 'roof_bitumen'), f'{style}.plain', fine)
    stairs = r['stairs']
    for i in range(stairs):
        x = -w + (i + .5) * 2 * w / stairs
        m.part = 'roof'
        m.box((x - 1.6, top, -1.8), (x + 1.6, top + 2.3, 1.8), f'{style}.plain', top='roof_bitumen')
        if fine == 2:
            near.stairwell(m, x, d, top, style, i == 0)
        elif fine:
            m.box((x - 1.8, 2.7, d), (x + 1.8, 2.9, d + 1.6), 'concrete', bottom=True)
            m.quad((x - 1.2, .1, d + .04), (x + 1.2, .1, d + .04), (x + 1.2, 2.7, d + .04), (x - 1.2, 2.7, d + .04), f'{style}.door')
            m.box((x - 1.6, 0, d), (x + 1.6, .2, d + 1.8), 'concrete')
            for z in (-3.6, 3.4):
                m.box((x + 3, top, z - .3), (x + 3.7, top + 1.2, z + .3), 'brick_bare')
    if fine == 2:
        near.flat_roof(m, -w, -d, w, d, top, 2.2)
        near.corner_pipes(m, w, d, .1, top + .3)
    if fine and r.get('balconies'):
        front = details.Facade(m, (-w, d), (w, d))
        bays = round(2 * w / BAY)
        for bay in range(bays):
            if bay % r['balconies'] != 1:
                continue
            x0 = -w + bay * 2 * w / bays + .15
            x1 = x0 + 2 * w / bays - .3
            for level in range(1, storeys):
                y = base + level * storey
                panel = ('panel_grey.plain', 'sheet_blue.plain', 'wood_dark.plain')[rng.integers(3)]
                if fine == 2:
                    details.balcony(front, x0 + w, x1 + w, y, 1.1, panel, m.extra)
                    continue
                m.box((x0, y - .1, d), (x1, y + .95, d + 1.1), panel, top='floorboards', bottom=True)


def shop(m, r, rng, fine):
    w, d, storeys, style = r['width'] / 2, r['depth'] / 2, r['storeys'], r['wall']
    block_walls(m, -w, -d, w, d, .15, storeys, style, rng, fine, ends=.35, windows=1, front='shopfront', storey=3.2,
                rich=storeys < 3, proud=.045, sign=r.get('sign', 'sign_red'))
    m.part = 'floors'
    m.box((-w - .05, 0, -d - .05), (w + .05, .15, d + .05), 'concrete', tile=8)
    top = .15 + storeys * 3.2
    flat_roof(m, -w, -d, w, d, top, r['roof'], f'{style}.plain', fine, parapet=.9)
    m.box((-w * .4 - 1.4, top, -d * .3 - 1.4), (-w * .4 + 1.4, top + 2.1, -d * .3 + 1.4), f'{style}.plain', top='roof_bitumen')
    if fine == 2:
        near.shop(m, r, w, d, top, style, BAY)
    elif fine:
        m.box((w * .4 - 1, top, -d * .2 - .8), (w * .4 + 1, top + 1.1, -d * .2 + .8), 'metal')
        m.box((w * .4 - .7, top + 1.1, -d * .2 - .5), (w * .4 + .7, top + 1.25, -d * .2 + .5), 'rubber')
        m.box((-w - .12, .15 + 3.2 - .15, d - .1), (w + .12, .15 + 3.2 + .12, d + .18), 'concrete')
        for x in np.arange(-w + BAY, w - BAY / 2, BAY * 2):
            m.sheet((x, 2.55, d + 1.5), (x + BAY, 2.55, d + 1.5), (x + BAY, 3.15, d + .05), (x, 3.15, d + .05), r['awning'])
            m.sheet((x + BAY, 2.5, d + 1.5), (x, 2.5, d + 1.5), (x, 3.1, d + .05), (x + BAY, 3.1, d + .05), 'timber')


def office(m, r, rng, fine):
    w, d, storeys = r['width'] / 2, r['depth'] / 2, r['storeys']
    h = 3.4
    for level in range(storeys):
        y = level * h
        cell = 'shopfront' if level == 0 else 'glass_wall'
        for a, b in (((-w, d), (w, d)), ((w, d), (w, -d)), ((w, -d), (-w, -d)), ((-w, -d), (-w, d))):
            m.part = 'walls'
            if fine == 2 and level < r.get('open', storeys):
                near.glass_front(m, a, b, y, h, cell)
            else:
                if fine == 2:
                    near.painted_glass(m, a, b, y)
                m.sheet((a[0], y, a[1]), (b[0], y, b[1]), (b[0], y + h, b[1]), (a[0], y + h, a[1]), cell, 3.4 if fine else 6.8)
        if fine:
            m.part = 'floors'
            m.box((-w - .15, y + h - .25, -d - .15), (w + .15, y + h, d + .15), 'concrete', bottom=True, tile=12)
    flat_roof(m, -w, -d, w, d, storeys * h, 'roof_gravel', 'concrete', fine, 1)
    m.box((-4, storeys * h, -3), (3, storeys * h + 2.8, 3), 'sheet_grey.plain', top='roof_sheet', tile=4)
    if fine == 2:
        near.office_roof(m, w, d, storeys * h)


def hall(m, r, rng, fine):
    w, d, style, cell, y = r['width'] / 2, r['depth'] / 2, r['wall'], r['roof'], r['eaves']
    spans = r.get('spans', 1)
    storey = y / max(1, round(y / 3))
    levels = max(1, round(y / 3))
    # Halls without eaves have no room for anything in front of their walls.
    proud = 0 if r.get('saw') or r.get('broken') or spans > 1 else .12
    m.part = 'walls'

    def side(a, b, gate):
        a, b = np.asarray(a, float), np.asarray(b, float)
        bays = max(1, round(np.linalg.norm(b - a) / 4))
        face = details.Facade(m, a, b)
        width = face.length / bays
        for bay in range(bays):
            p, q = a + (b - a) * bay / bays, a + (b - a) * (bay + 1) / bays
            for level in range(levels):
                name = f'{style}.plain'
                if level == levels - 1 and bay % 2 == 0:
                    name = f'{style}.window' if rng.random() > r.get('dark', .3) else f'{style}.window_dark'
                if gate and bay in gate and level < max(1, levels - 1):
                    name = 'roller_door'
                if m.wear.random() < m.wear_share and name.endswith('.plain'):
                    name = f'{style}.worn'
                if fine == 2 and near.hall_bay(m, face, bay * width, width, level * storey, storey, name, style, proud):
                    continue
                m.quad((p[0], level * storey, p[1]), (q[0], level * storey, q[1]), (q[0], (level + 1) * storey, q[1]),
                       (p[0], (level + 1) * storey, p[1]), name)
        if fine == 2 and proud:
            near.hall_wall(face, bays, width, y, style)
    side((-w, d), (w, d), r.get('gates', ()))
    side((w, -d), (-w, -d), ())
    side((w, d), (w, -d), r.get('end_gates', ()))
    side((-w, -d), (-w, d), ())
    broken = r.get('broken', 0)
    if r.get('saw'):
        n = r['saw']
        m.part = 'roof'
        for i in range(n):
            x0, x1 = -w + i * 2 * w / n, -w + (i + 1) * 2 * w / n
            top = y + r['rise']
            m.sheet((x1, y, d), (x1, y, -d), (x0, top, -d), (x0, top, d), cell, 5)
            m.sheet((x0, y, -d), (x0, y, d), (x0, top, d), (x0, top, -d), 'glass_wall', 3 if fine else 6)
            if fine == 2:
                near.saw_tooth(m, x0, x1, y, top, d, cell)
            m.polygon(((x0, y, d), (x1, y, d), (x0, top, d)), corner_uv(f'{style}.plain'))
            m.polygon(((x1, y, -d), (x0, y, -d), (x0, top, -d)), corner_uv(f'{style}.plain'))
        return
    for s in range(spans):
        z0, z1 = -d + s * 2 * d / spans, -d + (s + 1) * 2 * d / spans
        if not broken:
            gable_roof(m, -w, z0, w, z1, y, r['rise'], cell, f'{style}.plain', fine if spans == 1 else 0, over=.4 if spans == 1 else .02)
            continue
        mid, top = (z0 + z1) / 2, y + r['rise']
        panels = round(2 * w / 4)
        m.part = 'roof'
        for i in range(panels):
            a, b = -w + i * 2 * w / panels, -w + (i + 1) * 2 * w / panels
            for eaves, ridge in ((z1, mid), (z0, mid)):
                for half in range(2):
                    if rng.random() < broken:
                        continue
                    p, q = eaves + (ridge - eaves) * half / 2, eaves + (ridge - eaves) * (half + 1) / 2
                    h0, h1 = y + r['rise'] * half / 2, y + r['rise'] * (half + 1) / 2
                    corners = ((a, h0, p), (b, h0, p), (b, h1, q), (a, h1, q))
                    if eaves < ridge:
                        corners = tuple(corners[k] for k in (1, 0, 3, 2))
                    m.quad(*corners, cell)
                    m.quad(corners[1], corners[0], corners[3], corners[2], 'metal_rust')
                    if fine == 2:
                        details.ribs(m, *corners, cell, height=.02)
            if fine:
                for z in (z0, z1):
                    m.beam((a, y, z), (a, top, mid), .12, 'metal_rust')
            if fine == 2 and i:
                near.truss(m, a, z0, z1, y, top)
        m.part = 'walls'
        m.triangle((w, y, z1), (w, y, z0), (w, top, mid), f'{style}.plain', 1)
        m.triangle((-w, y, z0), (-w, y, z1), (-w, top, mid), f'{style}.plain', 1)
        m.sheet((-w, .05, d), (w, .05, d), (w, .05, -d), (-w, .05, -d), 'rubble', 6)
        # Inner faces, because the roof is open.
        for a, b in (((w, d), (-w, d)), ((-w, -d), (w, -d)), ((w, -d), (w, d)), ((-w, d), (-w, -d))):
            m.sheet((a[0], 0, a[1]), (b[0], 0, b[1]), (b[0], y, b[1]), (a[0], y, a[1]), 'interior', 6)
        debris(m, rng, 14 if fine else 5, w * .8, d * .8, 1.2, ('rubble', 'metal_rust', 'concrete'))
    if fine and spans == 1 and not broken:
        for x in np.arange(-w + 4, w - 2, 8):
            m.box((x - .6, y + r['rise'] - .3, -.6), (x + .6, y + r['rise'] + .7, .6), 'metal')
        if fine == 2:
            near.hall(m, r, w, d, y)
        m.part = 'floors'
        if r.get('gates'):
            m.box((-w * .6, 0, d), (w * .6, .9, d + 1.8), 'concrete', tile=5)


def corner_uv(cell):
    u0, v0, u1, v1 = uv_rect(cell)
    return (u0, v1), (u1, v1), (u0, v0)


def barn(m, r, rng, fine):
    w, d, style, y, rise = r['width'] / 2, r['depth'] / 2, r['wall'], r['eaves'], r['rise']
    bays = round(2 * w / 4)
    m.part = 'walls'
    if fine == 2:
        near.barn(m, r, w, d, bays)
        gable_roof(m, -w, -d, w, d, y, rise, r['roof'], f'{style}.plain', fine, over=.6)
        return
    for sign in (1, -1):
        for bay in range(bays):
            a, b = -w + bay * 2 * w / bays, -w + (bay + 1) * 2 * w / bays
            cell = 'timber' if sign == 1 and bay == bays // 2 else f'{style}.plain'
            if m.wear.random() < m.wear_share and cell != 'timber':
                cell = f'{style}.worn'
            if sign == 1:
                m.quad((a, 0, d), (b, 0, d), (b, y, d), (a, y, d), cell)
            else:
                m.quad((b, 0, -d), (a, 0, -d), (a, y, -d), (b, y, -d), cell)
    m.sheet((w, 0, d), (w, 0, -d), (w, y, -d), (w, y, d), f'{style}.plain')
    m.sheet((-w, 0, -d), (-w, 0, d), (-w, y, d), (-w, y, -d), f'{style}.plain')
    gable_roof(m, -w, -d, w, d, y, rise, r['roof'], f'{style}.plain', fine, over=.6)
    if fine:
        m.box((w + .02, y * .9, -.9), (w + .1, y * .9 + 1.8, .9), 'timber')


def shed(m, r, rng, fine):
    w, d, style = r['width'] / 2, r['depth'] / 2, r['wall']
    front, back = r['front'], r['back']
    count = r.get('doors', 1)
    for i in range(count):
        a, b = -w + i * 2 * w / count, -w + (i + 1) * 2 * w / count
        m.part = 'walls'
        if fine == 2:
            near.shed_front(m, a, b, d, front, r)
        else:
            m.quad((a, 0, d), (b, 0, d), (b, front, d), (a, front, d), r.get('door', f'{style}.door'))
        m.quad((b, 0, -d), (a, 0, -d), (a, back, -d), (b, back, -d), f'{style}.plain')
    u0, v0, u1, v1 = uv_rect(f'{style}.plain')
    m.polygon(((w, 0, d), (w, 0, -d), (w, back, -d), (w, front, d)), ((u0, v1), (u1, v1), (u1, v0), (u0, v0)))
    m.polygon(((-w, 0, -d), (-w, 0, d), (-w, front, d), (-w, back, -d)), ((u0, v1), (u1, v1), (u1, v0), (u0, v0)))
    if fine == 2:
        near.shed(m, r, w, d, front, back)
    o = .25
    m.part = 'roof'
    m.sheet((-w - o, front + .06, d + o), (w + o, front + .06, d + o), (w + o, back + .06, -d - o), (-w - o, back + .06, -d - o), r['roof'])
    m.sheet((w + o, front - .04, d + o), (-w - o, front - .04, d + o), (-w - o, back - .04, -d - o), (w + o, back - .04, -d - o), 'timber')
    m.quad((-w - o, front - .04, d + o), (w + o, front - .04, d + o), (w + o, front + .06, d + o), (-w - o, front + .06, d + o), 'timber')


def shell(m, r, rng, fine):
    """A burnt-out house: walls broken at different heights, no roof, rubble inside."""
    w, d, storeys, style = r['width'] / 2, r['depth'] / 2, r['storeys'], r['wall']
    t = .35
    tallest = storeys * STOREY
    m.part = 'floors'
    m.sheet((-w, .12, d), (w, .12, d), (w, .12, -d), (-w, .12, -d), 'floorboards', 4)
    m.part = 'walls'

    def side(a, b, corner_left, corner_right):
        a, b = np.asarray(a, float), np.asarray(b, float)
        along = (b - a) / np.linalg.norm(b - a)
        inward = np.array([along[1], -along[0]]) * t
        bays = max(2, round(np.linalg.norm(b - a) / BAY))
        face = details.Facade(m, a, b)
        heights = [corner_left] + [tallest * rng.uniform(.35, 1) for _ in range(bays - 1)] + [corner_right]
        for bay in range(bays):
            p, q = a + (b - a) * bay / bays, a + (b - a) * (bay + 1) / bays
            for level in range(storeys):
                low = level * STOREY
                left, right = min(heights[bay], low + STOREY), min(heights[bay + 1], low + STOREY)
                if left <= low + .05 and right <= low + .05:
                    continue
                left, right = max(left, low + .05), max(right, low + .05)
                cell = f"{style}.{('window_dark', 'window_dark', 'plain')[rng.integers(3)]}"
                if fine == 2:
                    near.ruined_bay(m, face, bay * face.length / bays, face.length / bays, low, left - low, right - low, cell, style, t)
                    continue
                u0, v0, u1, v1 = uv_rect(cell)
                va, vb = v1 + (v0 - v1) * (left - low) / STOREY, v1 + (v0 - v1) * (right - low) / STOREY
                m.polygon(((p[0], low, p[1]), (q[0], low, q[1]), (q[0], right, q[1]), (p[0], left, p[1])),
                          ((u0, v1), (u1, v1), (u1, vb), (u0, va)))
                pi, qi = p + inward, q + inward
                iu0, iv0, iu1, iv1 = uv_rect('interior')
                m.polygon(((qi[0], low, qi[1]), (pi[0], low, pi[1]), (pi[0], left, pi[1]), (qi[0], right, qi[1])),
                          ((iu0, iv1), (iu1, iv1), (iu1, iv0), (iu0, iv0)))
            if fine == 2:
                continue
            left, right = heights[bay], heights[bay + 1]
            pi, qi = p + inward, q + inward
            m.quad((p[0], left, p[1]), (q[0], right, q[1]), (qi[0], right, qi[1]), (pi[0], left, pi[1]), 'brick_bare')
    corners = [tallest, tallest * .55, tallest * .8, tallest * .95]
    side((-w, d), (w, d), corners[0], corners[1])
    side((w, d), (w, -d), corners[1], corners[2])
    side((w, -d), (-w, -d), corners[2], corners[3])
    side((-w, -d), (-w, d), corners[3], corners[0])
    # An inner wall and the fallen roof timber.
    m.part = 'floors'
    m.box((-.15, .1, -d + t), (.15, tallest * .5, d * .3), 'interior', tile=3)
    debris(m, rng, 12 if fine else 4, w * .7, d * .7, .8)
    if fine == 2:
        near.shell(m, w, d, tallest)
    if fine:
        for _ in range(6):
            x, z, a = rng.uniform(-w * .7, w * .7), rng.uniform(-d * .5, d * .5), rng.uniform(0, 3)
            m.beam((x, .3, z), (x + 2 * math.cos(a), rng.uniform(.8, 2.4), z + 2 * math.sin(a)), .09, 'timber')


def church(m, r, rng, fine):
    w, d, style = r['width'] / 2, r['depth'] / 2, r['wall']
    nave = w - 5
    block_walls(m, -w, -d, nave, d, 0, 2, style, rng, fine, windows=1, ends=0, dark=0, door=False, storey=3.2, proud=.12)
    gable_roof(m, -w, -d, nave, d, 6.4, 5, 'roof_slate', f'{style}.plain', fine)
    wall_options = dict(windows=.5, dark=0, storey=3.4, proud=.12)
    block_walls(m, nave, -2.5, w, 2.5, 0, 5, style, rng, fine, ends=.5, **wall_options)
    m.part = 'roof'
    peak, y = (nave + 2.5, 26, 0), 17
    ring = ((nave - .3, y, 2.8), (w + .3, y, 2.8), (w + .3, y, -2.8), (nave - .3, y, -2.8))
    for i in range(4):
        m.triangle(ring[i], ring[(i + 1) % 4], peak, 'roof_slate', 1)
    if fine == 2:
        near.church(m, w, d, nave, style)
    if fine:
        m.beam((nave + 2.5, 25.6, 0), (nave + 2.5, 28, 0), .06, 'metal')
        m.beam((nave + 2.5, 27.2, -.6), (nave + 2.5, 27.2, .6), .06, 'metal')
    else:
        m.beam((nave + 2.5, 25.6, 0), (nave + 2.5, 28, 0), .06, 'metal')


def silo(m, r, rng, fine):
    sides = (8, 16, 24)[fine]
    for x in (-3.4, 3.4):
        m.cylinder(x, 0, 0, 13, 3, 3, 'sheet_grey.plain', sides, storeys=4 if fine else 2)
        m.cylinder(x, 0, 13, 15, 3.1, .3, 'roof_sheet', sides, 'metal')
    m.beam((-3.4, 15.4, 0), (3.4, 15.4, 0), .35, 'metal')
    if fine:
        m.box((-.5, 0, 2), (.5, 15.8, 3), 'metal_rust', tile=4)
    if fine == 2:
        near.silo(m, sides)


def water_tower(m, r, rng, fine):
    sides = (8, 14, 24)[fine]
    m.cylinder(0, 0, 0, 20, 2.1, 1.7, 'brick_red.plain', sides, storeys=6 if fine else 3)
    m.cylinder(0, 0, 20, 22, 1.7, 4.2, 'concrete', sides)
    m.cylinder(0, 0, 22, 27, 4.2, 4.2, 'panel_grey.plain', sides, storeys=2 if fine else 1)
    m.cylinder(0, 0, 27, 29, 4.4, .2, 'roof_sheet_rust', sides, 'metal')
    if fine == 2:
        near.water_tower(m, sides)


def smokestack(m, r, rng, fine):
    sides = (7, 14, 20)[fine]
    m.box((-3, 0, -3), (3, 3.5, 3), 'brick_red.plain', top='concrete', tile=3)
    m.cylinder(0, 0, 3.5, 36, 2, 1.3, 'brick_bare', sides, 'rubber', storeys=9 if fine else 4)
    if fine:
        for y in (12, 24, 35):
            radius = 2 - .7 * (y - 3.5) / 32.5
            m.cylinder(0, 0, y, y + .5, radius + .1, radius + .1, 'metal_rust', sides)
    if fine == 2:
        near.smokestack(m, sides)


def tank(m, r, rng, fine):
    sides = (9, 18, 28)[fine]
    m.cylinder(0, 0, 0, 7, 6, 6, 'sheet_grey.plain', sides, storeys=2 if fine else 1)
    m.cylinder(0, 0, 7, 8, 6.05, .3, 'roof_sheet', sides, 'metal')
    if fine:
        m.box((5.6, 0, -.6), (6.5, 7.6, .6), 'metal_rust', tile=3)
        m.beam((-5.5, .6, 2), (-8, .6, 2), .25, 'metal')
    if fine == 2:
        near.tank(m, sides)


def vehicle(m, r, rng, fine):
    """A long body, an optional cabin with sloped glass and four or more wheels."""
    length, width, floor, waist, height = r['length'] / 2, r['width'] / 2, r['floor'], r['waist'], r['height']
    paint = r['paint']
    m.box((-width, floor, -length), (width, waist, length), paint, bottom=fine)
    for back, front, slope_back, slope_front in r['cabins']:
        inset = .12
        a, b = (-width, waist, back), (width, waist, back)
        c, e = (width, waist, front), (-width, waist, front)
        A, B = (-width + inset, height, back + slope_back), (width - inset, height, back + slope_back)
        C, E = (width - inset, height, front - slope_front), (-width + inset, height, front - slope_front)
        glass = r.get('glass', 'glass')
        m.quad(b, a, A, B, glass)
        m.quad(e, c, C, E, glass)
        m.quad(c, b, B, C, glass)
        m.quad(a, e, E, A, glass)
        m.quad(E, C, B, A, paint)
        if fine:
            for low, high in ((a, A), (b, B), (c, C), (e, E)):
                m.beam(low, high, .05, paint)
    for lo, hi, cell in r.get('boxes', ()):
        m.box(lo, hi, cell, tile=3 if fine else None)
    wheel = r.get('wheel', .33)
    for z in r['axles']:
        for side in (-1, 1):
            x0, x1 = sorted((side * (width - .18), side * (width + .04)))
            if fine:
                for k in range(8):
                    p, q = 2 * math.pi * k / 8, 2 * math.pi * (k + 1) / 8
                    y0, z0 = wheel + wheel * math.cos(p), z + wheel * math.sin(p)
                    y1, z1 = wheel + wheel * math.cos(q), z + wheel * math.sin(q)
                    m.quad((x1, y0, z0), (x1, y1, z1), (x0, y1, z1), (x0, y0, z0), 'rubber')
                hub = [(side * (width + .04), wheel + wheel * math.cos(2 * math.pi * k / 8), z + side * wheel * math.sin(2 * math.pi * k / 8)) for k in range(8)]
                u0, v0, u1, v1 = uv_rect('rubber')
                m.polygon(hub, [(u0 + (u1 - u0) * (.5 + .5 * math.cos(2 * math.pi * k / 8)), v0 + (v1 - v0) * (.5 + .5 * math.sin(2 * math.pi * k / 8))) for k in range(8)])
            else:
                m.box((x0, 0, z - wheel), (x1, wheel * 2, z + wheel), 'rubber')
    if fine and r.get('lamps', True):
        for x in (-width * .72, width * .72):
            m.box((x - .15, waist - .3, length), (x + .15, waist - .12, length + .03), 'lamp')
            m.box((x - .15, waist - .3, -length - .03), (x + .15, waist - .12, -length), 'paint_red')


def container(m, r, rng, fine):
    m.box((-1.22, .05, -3.03), (1.22, 2.6, 3.03), 'container_rib', tile=2.6, bottom=fine)


def power_pole(m, r, rng, fine):
    m.cylinder(0, 0, 0, 8.6, .16, .11, 'bark', 6 if fine else 4, 'timber', storeys=2)
    m.beam((-1.15, 8, 0), (1.15, 8, 0), .07, 'timber')
    if fine:
        m.beam((-.7, 7.3, 0), (.7, 7.3, 0), .06, 'timber')
        for x in (-1.05, 0, 1.05):
            m.box((x - .06, 8.07, -.06), (x + .06, 8.3, .06), 'lamp')


def street_lamp(m, r, rng, fine):
    m.cylinder(0, 0, 0, 7, .12, .07, 'metal', 6 if fine else 4)
    m.beam((0, 6.9, 0), (0, 7.2, 1.7), .05, 'metal')
    m.box((-.16, 7.1, 1.3), (.16, 7.25, 2.1), 'metal', bottom=True)


def fence(m, r, rng, fine):
    half = r['length'] / 2
    kind = r['kind']
    if kind == 'timber':
        for x in (-half + .1, 0, half - .1):
            m.box((x - .06, 0, -.06), (x + .06, 1.25, .06), 'timber')
        for y in (.45, .95):
            m.box((-half, y - .06, .03), (half, y + .06, .08), 'timber', bottom=True)
        if fine:
            for x in np.arange(-half + .2, half - .1, .3):
                m.box((x, .15, .08), (x + .14, 1.3 + rng.uniform(-.06, .06), .11), 'timber')
        else:
            m.box((-half, .15, .08), (half, 1.3, .1), 'timber')
    else:
        cell = 'panel_grey.plain' if kind == 'concrete' else 'stone'
        height = 2.3 if kind == 'concrete' else 1.2
        n = 2
        for i in range(n):
            a, b = -half + i * 2 * half / n, -half + (i + 1) * 2 * half / n
            m.box((a, 0, -.12), (b, height, .12), cell, top='concrete')
            if fine:
                m.box((a - .12, 0, -.2), (a + .12, height + .1, .2), 'concrete')
        m.box((half - .12, 0, -.2), (half + .12, height + .1, .2), 'concrete')
        m.box((-half - .12, 0, -.2), (-half + .12, height + .1, .2), 'concrete')


def strip(m, r, rng, detail):
    """Rows of one crop. Low and open at the bottom, because it lies on the ground."""
    length, rows, gap, height, cell = r['length'] / 2, r['rows'], r['gap'], r['height'], r['cell']
    # Small pictures of the atlas mix neighbouring cells. Only the middle of a cell keeps its own colour there. The far forms show
    # so little of a cell on every meter that these pictures are never needed.
    def part(top, bottom, height=0, width=8):
        left = rng.uniform(.25, .4)
        if detail < 1:
            share = min(.1, height * .12)
            top, bottom = .5 - share, .5 + share
        return left, top, left + (.35 if detail == 1 else min(.35, width * .12)), bottom

    if detail < 0:
        # From far away a row is as wide as a pixel. Without gaps and shadows between the rows they neither flicker nor form a grid.
        outer = (rows - 1) / 2 * gap + gap * r['fill'] / 2
        edge, top = outer - gap * r['fill'] / 2 * (1 - r.get('crown', .3)), height * .9
        for row in range(rows):
            x0, x2 = max(-edge, (row - rows / 2) * gap), min(edge, (row + 1 - rows / 2) * gap)
            x1 = (x0 + x2) / 2
            m.quad((x0, top * .8, length), (x1, top, length), (x1, top, -length), (x0, top * .8, -length), cell, span=part(.3, .5, 2 * length, gap / 2))
            m.quad((x1, top, length), (x2, top * .8, length), (x2, top * .8, -length), (x1, top, -length), cell, span=part(.3, .5, 2 * length, gap / 2))
        for sign in (1, -1):
            m.quad((outer * sign, 0, length * sign), (outer * sign, 0, -length * sign), (edge * sign, top * .8, -length * sign), (edge * sign, top * .8, length * sign),
                   cell, span=part(.3, .7, height))
            m.quad((-outer * sign, 0, length * sign), (outer * sign, 0, length * sign), (edge * sign, top * .8, length * sign), (-edge * sign, top * .8, length * sign),
                   cell, span=part(.3, .7, height))
        return
    pieces = r['pieces'] if detail else 1
    # Rows are never quite straight. They meet the next piece of the field where they should.
    sway = rng.uniform(-.06, .06, (rows, pieces + 1)) * gap
    sway[:, 0] = sway[:, -1] = 0
    for row in range(rows):
        x = (row - (rows - 1) / 2) * gap
        half = gap * r['fill'] / 2
        if row in (0, rows - 1):
            sway[row] = 0
        for i in range(pieces):
            z0, z1 = -length + i * 2 * length / pieces, -length + (i + 1) * 2 * length / pieces
            a, b = x + sway[row, i], x + sway[row, i + 1]
            h = height * (1 if not detail or (row, i) == (0, 0) else rng.uniform(.82, 1))
            crown = half * r.get('crown', .3)
            m.quad((b + half, 0, z1), (a + half, 0, z0), (a + crown, h, z0), (b + crown, h, z1), cell, span=part(.2, .8, half - crown))
            m.quad((a - half, 0, z0), (b - half, 0, z1), (b - crown, h, z1), (a - crown, h, z0), cell, span=part(.2, .8, half - crown))
            m.quad((b - crown, h, z1), (b + crown, h, z1), (a + crown, h, z0), (a - crown, h, z0), cell, span=part(.2, .6, 2 * length / pieces, 2 * crown))
        for z, sign in ((length, 1), (-length, -1)):
            corners = [(x - half, 0, z), (x + half, 0, z), (x + half * r.get('crown', .3), height * .82, z), (x - half * r.get('crown', .3), height * .82, z)]
            if sign < 0:
                corners = [corners[k] for k in (1, 0, 3, 2)]
            m.quad(*corners, cell, span=part(.2, .8, height / 4, half / 2))


def hedge(m, r, rng, fine):
    half = r['length'] / 2
    n = 4 if fine else 2
    for i in range(n):
        z = -half + (i + .5) * 2 * half / n
        m.blob((0, r['height'] * .46, z), (r['width'] / 2, r['height'] * .54, half / n * 1.5), 'leaf_olive' if i % 2 else 'leaf_green',
               8 if fine else 6, 5 if fine else 4, rng, .14)


def hay_bale(m, r, rng, fine):
    sides, radius, half = 12 if fine else 7, .75, .62
    u0, v0, u1, v1 = uv_rect('hay')
    for k in range(sides):
        p, q = 2 * math.pi * k / sides, 2 * math.pi * (k + 1) / sides
        a, b = (radius + radius * math.cos(p), radius * math.sin(p)), (radius + radius * math.cos(q), radius * math.sin(q))
        m.quad((-half, a[0], a[1]), (-half, b[0], b[1]), (half, b[0], b[1]), (half, a[0], a[1]), 'hay')
    for x, sign in ((half, 1), (-half, -1)):
        ring = [2 * math.pi * k / sides * sign for k in range(sides)]
        m.polygon([(x, radius + radius * math.cos(a), radius * math.sin(a)) for a in ring],
                  [(u0 + (u1 - u0) * (.5 + .5 * math.cos(a)), v0 + (v1 - v0) * (.5 + .5 * math.sin(a))) for a in ring])


def tree(m, r, rng, fine):
    height, spread, cells = r['height'], r['spread'], r['cells']
    if r.get('column'):
        m.cylinder(0, 0, 0, height * .4, .22, .14, 'bark', 6 if fine else 4)
        n = 4 if fine else 3
        for i in range(n):
            t = i / (n - 1)
            size = spread / 2 * (1 - .55 * t) * (1 if i else .8)
            m.blob((rng.uniform(-.1, .1), height * (.24 + .6 * t), rng.uniform(-.1, .1)), (size, height * .2, size),
                   cells[i % len(cells)], 8 if fine else 6, 5 if fine else 4, rng, .2)
        return
    m.cylinder(0, 0, 0, height * .5, .3, .16, 'bark', 7 if fine else 4)
    m.blob((0, height * .66, 0), (spread * .36, height * .3, spread * .36), cells[0], 10 if fine else 8, 6 if fine else 4, rng, .2)
    n = 6 if fine else 4
    for i in range(n):
        a = 2 * math.pi * i / n + rng.uniform(-.3, .3)
        size = spread * rng.uniform(.2, .28)
        x, z, y = spread * .27 * math.cos(a), spread * .27 * math.sin(a), height * rng.uniform(.48, .72)
        if fine:
            m.beam((0, height * .32, 0), (x, y, z), .07, 'bark')
        m.blob((x, y, z), (size, size * .85, size), cells[(i + 1) % len(cells)], 8 if fine else 6, 5 if fine else 4, rng, .22)


BUILDERS = {f.__name__: f for f in (house, apartment, shop, office, hall, barn, shed, shell, church, silo, water_tower,
                                   smokestack, tank, vehicle, container, power_pole, street_lamp, fence, strip, hedge,
                                   hay_bale, tree)} | props.BUILDERS | desert.BUILDERS | city.BUILDERS | landmarks.BUILDERS | industry.BUILDERS


# Buildings stand level on sloping ground. Their foundation continues this far below the entrance.
FOUNDATION = 1.5
FOUNDED = ('house', 'apartment', 'shop', 'office', 'hall', 'barn', 'shed', 'shell', 'church', 'silo', 'water_tower', 'smokestack', 'tank',
           'adobe', 'landmark', 'cistern', 'yard_wall',
           'town', 'corner_house', 'court_block', 'parish_church',
           'cathedral', 'station_hall', 'romanesque_church', 'fair_tower',
           'blast_furnace', 'gas_holder', 'container_crane', 'container_stack', 'weir')


def foundation(mesh):
    corners = np.asarray(mesh.positions)
    ground = corners[corners[:, 1] < .05]
    lo, hi = ground.min(0), ground.max(0)
    mesh.part = 'floors'
    mesh.box((lo[0] + .03, -FOUNDATION, lo[2] + .03), (hi[0] - .03, -.01, hi[2] - .03), 'concrete', tile=9)


def levels(recipe):
    """The forms of a model, from near to far."""
    return (2, 1, 0) if recipe['form'] in FOUNDED else (1, 0, -1) if recipe['form'] == 'strip' else (1, 0)


def build(recipe, detail):
    mesh = Mesh(recipe['seed'], recipe.get('wear', 0))
    BUILDERS[recipe['form']](mesh, recipe, np.random.default_rng(recipe['seed']), detail)
    if recipe['form'] in FOUNDED:
        foundation(mesh)
    return mesh
