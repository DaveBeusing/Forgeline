"""Rows of town houses, corner houses, closed blocks and a parish church for real European cities.

The forms follow the rules of models.py. Houses of a row have blind walls at both ends and no roof beyond them, so that they
stand wall to wall."""
import numpy as np
import details
import near

STOREY = 3.1
EAVES = .3


def row_roof(m, x0, z0, x1, z1, y, rise, cell, fine, blind):
    """Ridge along x. The ends are flush with the fire walls."""
    mid, half = (z0 + z1) / 2, (z1 - z0) / 2
    low = y - EAVES * rise / half
    slopes = (((x0, low, z1 + EAVES), (x1, low, z1 + EAVES), (x1, y + rise, mid), (x0, y + rise, mid)),
              ((x1, low, z0 - EAVES), (x0, low, z0 - EAVES), (x0, y + rise, mid), (x1, y + rise, mid)))
    m.part = 'roof'
    for corners in slopes:
        m.sheet(*corners, cell)
    m.part = 'walls'
    m.triangle((x1, y, z1), (x1, y, z0), (x1, y + rise, mid), blind, 1)
    m.triangle((x0, y, z0), (x0, y, z1), (x0, y + rise, mid), blind, 1)
    if not fine:
        return slopes
    m.part = 'roof'
    for sign, wall in ((1, z1), (-1, z0)):
        edge = wall + EAVES * sign
        corners = (x0, low, edge), (x1, low, edge), (x1, y, wall), (x0, y, wall)
        m.quad(*(corners if sign < 0 else corners[::-1]), 'timber')
    m.beam((x0, y + rise + .03, mid), (x1, y + rise + .03, mid), .1, cell)
    if fine == 2:
        m.part = 'fittings'
        for sign, edge in ((1, z1 + EAVES), (-1, z0 - EAVES)):
            m.beam((x0, low - .02, edge - .08 * sign), (x1, low - .02, edge - .08 * sign), .07, 'gutter')
    return slopes


def cornices(m, a, b, levels, style, fine, out=.12):
    if fine == 2:
        m.part = 'fittings'
        face = details.Facade(m, a, b)
        for y in levels:
            face.block(0, face.length, y - .1, y + .08, 0, out, f'{style}.trim')


def town(m, r, rng, fine):
    """A house of a row: shops or flats below, tall storeys and a steep or flat roof."""
    import models
    w, d, storeys, style = r['width'] / 2, r['depth'] / 2, r['storeys'], r['wall']
    base, front = .3, r.get('front')
    m.part = 'floors'
    m.box((-w, 0, -d - .15), (w, base, d + .15), 'stone', tile=4 if fine else 9)
    models.block_walls(m, -w, -d, w, d, base, storeys, style, rng, fine, ends=0, windows=1, front=front, storey=STOREY,
                       rich=False, leaf=r.get('leaf'), canopy=False, proud=.1, sign=r.get('sign', 'sign_blue'))
    top = base + storeys * STOREY
    cornices(m, (-w, d), (w, d), (base + STOREY, top - .1), style, fine)
    houses = r.get('houses', 1)
    if r.get('rise'):
        slopes = row_roof(m, -w, -d, w, d, top, r['rise'], r['roof'], fine, f'{style}.plain')
        for i in range(houses):
            x = -w + (i + .5) * 2 * w / houses
            if fine:
                models.chimney(m, x + w / houses - .5, -d * .3, top + r['rise'] * .5, top + r['rise'] + .7, fine)
                for side in r.get('dormers', ()):
                    y, z = top + r['rise'] * .25, d * .7
                    if fine == 2:
                        near.dormer(m, x + side, y, z, style, r['roof'])
                    else:
                        m.part = 'roof'
                        m.box((x + side - .8, y, z - 1.8), (x + side + .8, y + 1.3, z), f'{style}.window', top=r['roof'])
                        m.box((x + side - 1, y + 1.3, z - 2), (x + side + 1, y + 1.45, z + .2), r['roof'])
            else:
                models.chimney(m, x + w / houses - .5, -d * .3, top + r['rise'] * .5, top + r['rise'] + .7, 0)
        if fine == 2:
            for i in range(houses):
                details.roof_window(m, slopes[1], (i + .5) / houses, .45)
    else:
        models.flat_roof(m, -w, -d, w, d, top, r['roof'], f'{style}.plain', fine)
        for i in range(houses):
            x = -w + (i + .5) * 2 * w / houses
            m.box((x - 1.4, top, -1.6), (x + 1.4, top + 2.1, 1.6), f'{style}.plain', top='roof_bitumen')
        if fine == 2:
            near.flat_roof(m, -w, -d, w, d, top, 1.9, 0)
    if fine == 2:
        near.corner_pipes(m, w - .1, d, .1, top - .2)


def corner_house(m, r, rng, fine):
    """The end of two rows: shops on two streets, a hipped roof and a turret above the corner."""
    import models
    w, storeys, style, base = r['width'] / 2, r['storeys'], r['wall'], .3
    m.part = 'floors'
    m.box((-w - .15, 0, -w - .15), (w + .15, base, w + .15), 'stone', tile=4 if fine else 9)
    options = dict(storey=STOREY, rich=False, canopy=False, proud=.1, sign=r.get('sign', 'sign_red'))
    models.wall(m, (-w, w), (w, w), base, storeys, style, rng, fine, door=True, windows=1, front='shopfront', **options)
    models.wall(m, (w, w), (w, -w), base, storeys, style, rng, fine, windows=1, front='shopfront', **options)
    models.wall(m, (w, -w), (-w, -w), base, storeys, style, rng, fine, windows=.6, **options)
    models.wall(m, (-w, -w), (-w, w), base, storeys, style, rng, fine, windows=0, **options)
    top, rise = base + storeys * STOREY, r['rise']
    cornices(m, (-w, w), (w, w), (base + STOREY, top - .1), style, fine)
    cornices(m, (w, w), (w, -w), (base + STOREY, top - .1), style, fine)
    m.part = 'roof'
    ring, cut = [(-w, w), (w, w), (w, -w), (-w, -w)], w * .35
    for i in range(4):
        a, b = ring[i], ring[(i + 1) % 4]
        inner = [(p[0] / w * cut, p[1] / w * cut) for p in (b, a)]
        m.sheet((a[0], top, a[1]), (b[0], top, b[1]), (inner[0][0], top + rise, inner[0][1]), (inner[1][0], top + rise, inner[1][1]), r['roof'])
    m.quad((-cut, top + rise, cut), (cut, top + rise, cut), (cut, top + rise, -cut), (-cut, top + rise, -cut), 'roof_bitumen')
    # The turret stands inside the outline, on the corner of the two streets.
    t = w - 2.2
    m.box((t - 2, top, t - 2), (t + 2.2, top + 2.6, t + 2.2), f'{style}.window', tile=4.2)
    tip = (t + .1, top + 6.2, t + .1)
    for a, b in (((-2, 2.2), (2.2, 2.2)), ((2.2, 2.2), (2.2, -2)), ((2.2, -2), (-2, -2)), ((-2, -2), (-2, 2.2))):
        m.triangle((t + a[0], top + 2.6, t + a[1]), (t + b[0], top + 2.6, t + b[1]), tip, r['roof'], 1)
    models.chimney(m, -w * .5, -w * .4, top + .5, top + rise + 1.2, fine)
    if fine == 2:
        near.corner_pipes(m, w - .1, w, .1, top - .2)


def court_block(m, r, rng, fine):
    """Four wings around a yard. The upper floors are painted in every form, so that the block stays affordable."""
    import models
    w, d, deep, storeys, style, base = r['width'] / 2, r['depth'] / 2, r['wing'], r['storeys'], r['wall'], .3
    outer = [(-w, d), (w, d), (w, -d), (-w, -d)]
    inner = [(-w + deep, d - deep), (w - deep, d - deep), (w - deep, -d + deep), (-w + deep, -d + deep)]
    m.part = 'floors'
    m.box((-w - .15, 0, -d - .15), (w + .15, base, d + .15), 'stone', top='concrete', tile=6 if fine else 14)
    options = dict(windows=1, storey=STOREY, rich=False, canopy=False, proud=.1)
    for i in range(4):
        a, b, c, e = outer[i], outer[(i + 1) % 4], inner[(i + 1) % 4], inner[i]
        models.wall(m, a, b, base, 1, style, rng, fine, door=True, front='shopfront' if i == 0 else None, **options)
        models.wall(m, a, b, base + STOREY, storeys - 1, style, rng, min(fine, 1), **options)
        models.wall(m, c, e, base, storeys, style, rng, min(fine, 1), **options)
        if fine == 2:
            face = details.Facade(m, a, b)
            bays = max(1, round(face.length / models.BAY))
            for level in range(1, storeys):
                for bay in range(bays):
                    middle = (bay + .5) * face.length / bays
                    details.note(face, middle - .6, middle + .6, base + level * STOREY + .9)
            cornices(m, a, b, (base + STOREY, base + storeys * STOREY - .1), style, fine)
    top, rise, half = base + storeys * STOREY, r['rise'], deep / 2
    ridge = [(-w + half, d - half), (w - half, d - half), (w - half, -d + half), (-w + half, -d + half)]
    m.part = 'roof'
    for i in range(4):
        j = (i + 1) % 4
        for low_a, low_b, high_b, high_a in ((outer[i], outer[j], ridge[j], ridge[i]), (inner[j], inner[i], ridge[i], ridge[j])):
            m.sheet((low_a[0], top, low_a[1]), (low_b[0], top, low_b[1]), (high_b[0], top + rise, high_b[1]), (high_a[0], top + rise, high_a[1]), r['roof'])
    for x in (-w + half, w - half):
        for z in (-d * .4, d * .4):
            models.chimney(m, x, z, top + rise * .6, top + rise + .8, fine)


def parish_church(m, r, rng, fine):
    """A long nave between two aisles, a round choir and one tall tower above the entrance."""
    import models
    w, d, style = r['width'] / 2, r['depth'] / 2, r['wall']
    tower, aisle, choir = 8., 4.2, 5.
    left, right, nave = -w + choir, w - tower + 1, d - aisle
    m.part = 'floors'
    m.box((-w, 0, -d - .15), (w + .15, .25, d + .15), 'stone', tile=5 if fine else 12)
    options = dict(windows=1, dark=0, ends=0, door=False, storey=3.4, proud=.1, rich=False)
    models.block_walls(m, left, -d, right, d, 0, 2, style, rng, fine, **options)
    m.part = 'roof'
    for sign in (1, -1):
        a, b = (left, 6.8, d * sign), (right, 6.8, d * sign)
        c, e = (right, 9.4, nave * sign), (left, 9.4, nave * sign)
        m.sheet(*((a, b, c, e) if sign > 0 else (b, a, e, c)), 'roof_slate')
        m.part = 'walls'
        for x, side in ((left, -1), (right, 1)):
            points = [(x, 6.8, d * sign), (x, 6.8, nave * sign), (x, 9.4, nave * sign)]
            m.triangle(*(points if side * sign > 0 else (points[1], points[0], points[2])), f'{style}.plain', 1)
        m.part = 'roof'
    models.block_walls(m, left, -nave, right, nave, 9.4, 1, style, rng, fine, **{**options, 'storey': 3.6})
    models.gable_roof(m, left, -nave, right, nave, 13, 6, 'roof_slate', f'{style}.plain', min(fine, 1), over=.1)
    sides = (8, 12, 16)[fine]
    m.part = 'walls'
    m.cylinder(left, 0, 0, 10.5, choir, choir, f'{style}.plain', sides, storeys=3 if fine else 1)
    m.part = 'roof'
    m.cylinder(left, 0, 10.5, 14, choir, .1, 'roof_slate', sides)
    x0, half = w - tower, tower / 2
    models.block_walls(m, x0, -half, w, half, 0, r['storeys'], style, rng, fine, windows=.6, dark=0, ends=.6, door=False, storey=3.4, proud=.1, rich=False)
    top = r['storeys'] * 3.4
    ring = [(x0, half), (w, half), (w, -half), (x0, -half)]
    m.part = 'roof'
    for i in range(4):
        a, b = ring[i], ring[(i + 1) % 4]
        m.triangle((a[0], top, a[1]), (b[0], top, b[1]), (w - half, top + r['spire'], 0), 'roof_slate', 1)
    m.beam((w - half, top + r['spire'] - .3, 0), (w - half, top + r['spire'] + 2, 0), .08, 'metal')
    if fine == 2:
        m.part = 'fittings'
        for a, b in zip(ring, ring[1:] + ring[:1]):
            face = details.Facade(m, a, b)
            for y in range(1, r['storeys']):
                face.block(0, tower, y * 3.4 - .1, y * 3.4 + .1, 0, .1, f'{style}.trim')
            face.block(2.6, 5.4, top - 6.2, top - 3.7, .02, .1, 'clock')
        door = details.Facade(m, (w, half), (w, -half))
        door.block(2.4, 5.6, 0, 4.2, 0, .05, f'{style}.trim')
        door.block(2.8, 5.2, 0, 3.7, .05, .1, 'door_brown', 'flrt')
        for sign in (1, -1):
            side = details.Facade(m, (left, d), (right, d)) if sign > 0 else details.Facade(m, (right, -d), (left, -d))
            count = round(side.length / 6)
            for i in range(count + 1):
                s = min(max(0, i * side.length / count - .3), side.length - .6)
                side.block(s, s + .6, 0, 5.4, 0, .1, f'{style}.trim')


BUILDERS = {f.__name__: f for f in (town, corner_house, court_block, parish_church)}
