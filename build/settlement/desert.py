"""Flat-roofed houses, courtyards, walls and gardens of a dry country. The forms follow the rules of models.py."""
import math
import numpy as np
import details
import near

STOREY = near.STOREY


def storeys_of(m, r, rng, fine, corners, y0, count, door=False, windows=.45, **options):
    """A closed block with a flat roof and a low parapet."""
    import models
    x0, z0, x1, z1 = corners
    models.block_walls(m, x0, z0, x1, z1, y0, count, r['wall'], rng, fine, ends=windows * .7, windows=windows, door=door,
                       shutter=r.get('shutter'), leaf=r.get('leaf'), canopy=False, proud=.09, **options)
    top = y0 + count * STOREY
    models.flat_roof(m, x0, z0, x1, z1, top, r.get('roof', 'roof_clay'), f"{r['wall']}.plain", fine, parapet=r.get('parapet', .55))
    if fine == 2:
        # The ends of the roof beams look out of the wall.
        m.part = 'fittings'
        for i in range(int((x1 - x0) / 1.1)):
            x = x0 + .55 + i * 1.1
            m.box((x - .06, top - .32, z1), (x + .06, top - .2, z1 + .09), 'timber', bottom=True)
    return top


def roof_things(m, corners, top, fine):
    """A water tank and an aerial."""
    x0, z0, x1, z1 = corners
    m.part = 'fittings'
    x, z = x0 + (x1 - x0) * .32, z0 + (z1 - z0) * .3
    if fine < 2:
        m.box((x - .5, top, z - .5), (x + .5, top + 1.35, z + .5), 'metal_rust', top='metal')
        return
    for dx in (-.45, .45):
        m.box((x + dx - .06, top, z - .5), (x + dx + .06, top + .35, z + .5), 'timber')
    m.cylinder(x, z, top + .35, top + 1.35, .55, .55, 'metal_rust', 9, 'metal')
    details.aerial(m, x1 - 1, z0 + 1, top, top + 1.35)


def awning(m, x0, x1, y, z, reach, cell, fine):
    m.part = 'fittings'
    corners = ((x0, y - .35, z + reach), (x1, y - .35, z + reach), (x1, y, z), (x0, y, z))
    m.quad(*corners, cell)
    m.quad(*corners[::-1], cell)
    if fine:
        for x in (x0 + .08, x1 - .08):
            m.beam((x, 0, z + reach - .06), (x, y - .36, z + reach - .06), .05, 'timber')


def adobe(m, r, rng, fine):
    """Blocks of [x0, z0, x1, z1, first storey, storeys]. The first one has the door."""
    base = .3
    tops = {}
    for index, (x0, z0, x1, z1, first, count) in enumerate(r['blocks']):
        if first == 0:
            m.part = 'floors'
            m.box((x0 - .1, 0, z0 - .1), (x1 + .1, base, z1 + .15), 'stone', tile=4 if fine else 9)
        tops[index] = storeys_of(m, r, rng, fine, (x0, z0, x1, z1), base + first * STOREY, count, door=first == 0 and index == 0,
                                 windows=r.get('windows', .45), front=r.get('front') if first == 0 else None, sign=r.get('sign', 'sign_yellow'))
        if r.get('things', True):
            roof_things(m, (x0, z0, x1, z1), tops[index], fine)
    if r.get('awning'):
        x0, _, x1, z1 = r['blocks'][0][:4]
        count = max(1, round((x1 - x0) / 5))
        for i in range(count):
            a = x0 + (i + .12) * (x1 - x0) / count
            awning(m, a, a + .76 * (x1 - x0) / count, 2.75, z1, 1.6, r['awning'] if i % 2 == 0 else 'canvas', fine)
    if r.get('stairs') and fine:
        # Steps along the wall lead to the roof, where people sleep in summer.
        x0, z0, x1, z1 = r['blocks'][0][:4]
        m.part = 'fittings'
        steps, top = 12 if fine == 2 else 4, base + STOREY + .5
        for i in range(steps):
            z = z0 + .4 + i * (z1 - z0 - .8) / steps
            m.box((x1, 0, z), (x1 + .95, top * (steps - i) / steps, z + (z1 - z0 - .8) / steps), f"{r['wall']}.plain", top='stone')
    elif r.get('stairs'):
        x0, z0, x1, z1 = r['blocks'][0][:4]
        m.part = 'fittings'
        m.box((x1, 0, z0 + .4), (x1 + .95, 1.7, z1 - .4), f"{r['wall']}.plain")
    if r.get('arcade'):
        arcade(m, r, fine, base)


def arcade(m, r, fine, base):
    """A covered walk in front of the house, on pillars."""
    x0, _, x1, z1 = r['blocks'][0][:4]
    depth, count = 2.2, max(2, round((x1 - x0) / 3))
    m.part = 'roof'
    m.box((x0, base + 2.75, z1), (x1, base + 3.15, z1 + depth), f"{r['wall']}.plain", top='roof_clay', bottom=fine == 2, tile=4)
    m.part = 'walls'
    for i in range(count + 1):
        x = x0 + .25 + i * (x1 - x0 - .5) / count
        m.box((x - .25, 0, z1 + depth - .5), (x + .25, base + 2.75, z1 + depth), f"{r['wall']}.trim" if fine else f"{r['wall']}.plain")
        if fine == 2 and i < count:
            # Two slanted pieces close the corners to a pointed arch.
            step = (x1 - x0 - .5) / count
            for a, b in ((x + .25, x + step / 2), (x + step - .25, x + step / 2)):
                p, q = (a, base + 1.95, z1 + depth), (b, base + 2.75, z1 + depth)
                corner = (a, base + 2.75, z1 + depth)
                points = (p, q, corner) if a < b else (corner, q, p)
                m.triangle(*points, f"{r['wall']}.plain", 1)
                m.triangle(*[(px, py, pz - .5) for px, py, pz in points[::-1]], f"{r['wall']}.plain", 1)


def dome(m, x, z, y, radius, cell, fine, rise=1.):
    sides, rings = (20, 7) if fine == 2 else (12, 4) if fine else (8, 3)
    m.part = 'roof'
    for k in range(rings):
        a, b = math.pi / 2 * k / rings, math.pi / 2 * (k + 1) / rings
        m.cylinder(x, z, y + radius * rise * math.sin(a), y + radius * rise * math.sin(b), radius * math.cos(a), max(.004, radius * math.cos(b)), cell, sides)


def landmark(m, r, rng, fine):
    """A hall under a dome with a slender tower beside it."""
    w, d, style = r['width'] / 2, r['depth'] / 2, r['wall']
    top = storeys_of(m, dict(r, parapet=.8), rng, fine, (-w, -d, w, d), .4, 2, door=True, windows=.6)
    m.part = 'floors'
    m.box((-w - .4, 0, -d - .4), (w + .4, .4, d + .4), 'stone', tile=4 if fine else 9)
    m.part = 'walls'
    sides = 12 if fine == 2 else 8
    m.cylinder(0, 0, top, top + 1.8, 4.9, 4.9, f'{style}.plain', sides)
    dome(m, 0, 0, top + 1.8, 5, 'dome', fine, 1.05)
    m.part = 'fittings'
    m.cylinder(0, 0, top + 6.9, top + 8.6, .12, .02, 'metal', 4)
    x, z = w - 1.4, -d + 1.4
    m.part = 'walls'
    height = r['tower']
    m.box((x - 1.35, 0, z - 1.35), (x + 1.35, height * .62, z + 1.35), f'{style}.plain', tile=3)
    m.cylinder(x, z, height * .62, height * .84, 1.15, 1.05, f'{style}.plain', 8 if fine else 6, storeys=2)
    m.part = 'floors'
    m.cylinder(x, z, height * .84, height * .87, 1.75, 1.75, 'stone', 8 if fine else 6, 'stone')
    m.part = 'walls'
    m.cylinder(x, z, height * .87, height * .95, .8, .8, f'{style}.trim', 8 if fine else 6)
    dome(m, x, z, height * .95, .95, 'dome', min(fine, 1), 1.25)
    for sx in (-1, 1):
        for sz in (-1, 1):
            if (sx, sz) != (1, -1):
                dome(m, sx * (w - 1.6), sz * (d - 1.6), top + .1, 1.2, 'dome', min(fine, 1))


def cistern(m, r, rng, fine):
    """A water tower of masonry."""
    half, height, style = r['width'] / 2, r['height'], r['wall']
    m.part = 'walls'
    for x in (-half + .5, half - .5):
        for z in (-half + .5, half - .5):
            m.box((x - .5, 0, z - .5), (x + .5, height * .62, z + .5), f'{style}.plain', tile=3)
    m.part = 'floors'
    for y in (height * .3, height * .6):
        m.box((-half, y, -half), (half, y + .4, half), 'stone', bottom=True, tile=5)
    m.part = 'walls'
    m.box((-half + .3, height * .6 + .4, -half + .3), (half - .3, height * .94, half - .3), f'{style}.plain', tile=3)
    m.part = 'roof'
    m.box((-half, height * .94, -half), (half, height, half), 'stone', top='roof_clay', bottom=True, tile=5)
    m.part = 'fittings'
    if fine < 2:
        m.box((half, 0, -.25), (half + .15, height * .94, .25), 'metal_rust')
    else:
        details.ladder(m, half + .1, 0, 0, height * .94, (1, 0), .5, .4, 'metal_rust')
        m.beam((0, 0, 0), (0, height * .6, 0), .12, 'metal_rust')


def stalls(m, r, rng, fine):
    """Three market stalls under cloths."""
    for i, cell in enumerate(('awning_red', 'canvas', 'awning_green')):
        x = (i - 1) * 4.4
        for sx in (-1.8, 1.8):
            for z, y in ((-1.4, 2.7), (1.4, 2.25)):
                m.beam((x + sx, 0, z), (x + sx, y, z), .05, 'timber')
        cloth = ((x - 2, 2.2, 1.7), (x + 2, 2.2, 1.7), (x + 2, 2.8, -1.7), (x - 2, 2.8, -1.7))
        m.quad(*cloth, cell)
        m.quad(*cloth[::-1], cell)
        m.box((x - 1.6, 0, -.2), (x + 1.6, .85, .8), 'timber', top='floorboards')
        if fine:
            for k in range(4):
                a = x - 1.2 + k * .8
                m.box((a - .33, .85, .05), (a + .33, 1.05, .65), 'timber', top=('pumpkin', 'leaf_green', 'sand', 'cloth_red')[(k + i) % 4])
            m.box((x - 1.5, 0, -1.3), (x - .7, .6, -.6), 'firewood')
            m.cylinder(x + 1, -1, 0, .7, .3, .24, 'brick_bare', 7, 'soil')


def yard_wall(m, r, rng, fine):
    """One piece of the wall around a yard, one navigation cell long. Neighbouring pieces meet at a pillar."""
    half, height, thick, style = 7.8, r['height'], .28, r['wall']
    m.part = 'walls'
    pieces = 7 if fine else 3
    low = [height * (1 + .5 * k) for k in m.wear.uniform(-.07, .03, pieces + 1)]
    low[0] = low[-1] = height
    for i in range(pieces):
        a, b = -half + 2 * half * i / pieces, -half + 2 * half * (i + 1) / pieces
        cell = f"{style}.{'worn' if m.wear.random() < .3 else 'plain'}"
        for z, sign in ((thick, 1), (-thick, -1)):
            p, q = ((a, low[i]), (b, low[i + 1])) if sign > 0 else ((b, low[i + 1]), (a, low[i]))
            m.quad((p[0], 0, z), (q[0], 0, z), (q[0], q[1], z), (p[0], p[1], z), cell)
        m.quad((a, low[i], thick), (b, low[i + 1], thick), (b, low[i + 1], -thick), (a, low[i], -thick), 'stone')
    for x in (-half, half):
        m.box((x - .3 if x > 0 else x, 0, -.38), (x if x > 0 else x + .3, height + .22, .38), f'{style}.trim')


def gate(m, r, rng, fine):
    """Two pillars and a half open leaf. The way between them is wide enough for every vehicle."""
    half, height, style = r['width'] / 2, r['height'], r['wall']
    m.part = 'walls'
    for x in (-half + .5, half - .5):
        m.box((x - .5, 0, -.5), (x + .5, height, .5), f'{style}.plain')
        m.box((x - .62, height, -.62), (x + .62, height + .25, .62), 'stone', bottom=True)
    m.part = 'fittings'
    for sign in (-1, 1):
        x = sign * (half - 1)
        corners = ((x, .1, .3), (x - sign * .5, .1, 2.6), (x - sign * .5, height - .4, 2.6), (x, height - .4, .3))
        m.quad(*corners, 'door_brown')
        m.quad(*corners[::-1], 'door_brown')
        if fine:
            for y in (.5, height - .8):
                m.beam((x, y, .3), (x - sign * .5, y, 2.6), .05, 'metal_rust')


def garden(m, r, rng, fine):
    """Beds between small ditches with water."""
    m.box((-3.5, 0, -2.6), (3.5, .1, 2.6), 'soil')
    for row in range(4):
        z = -1.95 + row * 1.3
        m.box((-3.4, .1, z - .42), (3.4, .24, z + .42), 'soil')
        if row < 3:
            m.quad((-3.4, .13, z + .8), (3.4, .13, z + .8), (3.4, .13, z + .5), (-3.4, .13, z + .5), 'glass')
        for i in range(11 if fine else 4):
            x = -3.1 + i * (.62 if fine else 2.05)
            size, h = (.24, rng.uniform(.3, .55)) if fine else (.9, .42)
            for a in ((.4, 2.) if fine else (.1,)):
                dx, dz = size * math.cos(a), size * math.sin(a)
                corners = ((x - dx, .22, z - dz), (x + dx, .22, z + dz), (x + dx, .22 + h, z + dz), (x - dx, .22 + h, z - dz))
                cell = ('leaf_green', 'crop')[(row + i) % 2]
                m.quad(*corners, cell)
                m.quad(*corners[::-1], cell)


def boulders(m, r, rng, fine):
    for x, z, size in ((-.6, -.3, 1.15), (1.2, .5, .8), (-1.5, 1.1, .5), (.5, -1.4, .45)):
        m.blob((x, size * .42, z), (size, size * .72, size * rng.uniform(.75, .95)), 'sandstone.plain', 9 if fine else 6, 6 if fine else 4, rng, .22)


def _bank(m, points, width, height, cell, rng, fine):
    """A low bank of thrown earth along a line, with a ragged ridge and gentle slopes."""
    left, ridge, right = [], [], []
    for i, (x, z) in enumerate(points):
        ax, az = points[max(0, i - 1)]
        bx, bz = points[min(len(points) - 1, i + 1)]
        dx, dz = bx - ax, bz - az
        length = math.hypot(dx, dz) or 1
        nx, nz = -dz / length, dx / length
        w, h = (width * rng.uniform(.85, 1.), height * rng.uniform(.7, .98)) if fine else (width, height)
        left.append((x + nx * w, -.12, z + nz * w))
        ridge.append((x + nx * w * rng.uniform(-.15, .15), h, z + nz * w * rng.uniform(-.15, .15)))
        right.append((x - nx * w, -.12, z - nz * w))
    for i in range(len(points) - 1):
        m.quad(left[i], left[i + 1], ridge[i + 1], ridge[i], cell)
        m.quad(right[i + 1], right[i], ridge[i], ridge[i + 1], cell)


def old_trench(m, r, rng, fine):
    """An abandoned fighting position: two banks of earth with boards between them. The ground itself stays level."""
    steps = 9 if fine else 4
    for side in (-1, 1):
        line = [(-5.6 + 11.2 * i / steps, side * (1.3 + (rng.uniform(-.12, .1) if fine and 0 < i < steps else 0 if 0 < i < steps else -.1))) for i in range(steps + 1)]
        _bank(m, line, .68, .68, 'soil', rng, fine)
    m.box((-5.4, -.1, -.62), (5.4, .03, .62), 'soil')
    if fine:
        for i in range(12):
            x = -5. + i * .9
            if rng.uniform(0, 1) < .8:
                m.turned_box((x, .05, 0), (.07, .02, .5), rng.uniform(-.12, .12), 'timber')
        for side in (-1, 1):
            for i in range(6):
                x = -4.7 + i * 1.85 + rng.uniform(-.2, .2)
                m.beam((x, -.1, side * .72), (x + rng.uniform(-.06, .06), rng.uniform(.4, .62), side * .78), .05, 'timber')
            m.box((-4.6, .16, side * .7 - .02), (rng.uniform(1., 4.4), .3, side * .7 + .02), 'timber')
        m.blob((3.9, .08, .3), (.32, .16, .24), 'soil', 7, 4, rng, .2)


def old_crater(m, r, rng, fine):
    """The rim of a crater around burnt ground."""
    sides = 14 if fine else 7
    wobble = [rng.uniform(.9, .98) if fine else 1. for _ in range(sides)]
    ring = [(math.cos(i * math.tau / sides) * 2.35 * wobble[i % sides], math.sin(i * math.tau / sides) * 2.35 * wobble[i % sides]) for i in range(sides + 1)]
    _bank(m, ring, .8, .68, 'soil', rng, fine)
    for i in range(sides):
        a, b = ring[i], ring[i + 1]
        m.triangle((0, -.02, 0), (b[0] * .72, .04, b[1] * .72), (a[0] * .72, .04, a[1] * .72), 'soil', 1.)
    if fine:
        for _ in range(7):
            angle, far = rng.uniform(0, math.tau), rng.uniform(1.9, 2.9)
            m.blob((math.cos(angle) * far, .2, math.sin(angle) * far), (.2, .13, .17), 'soil', 6, 4, rng, .25)


BUILDERS = {f.__name__: f for f in (adobe, landmark, cistern, stalls, yard_wall, gate, garden, boulders, old_trench, old_crater)}
