"""Landmarks of real cities: a cathedral, a station hall, a Romanesque church, a trade fair tower and the arches of a railway bridge.

All forms are built from published main dimensions and the open outlines. No photo, scan or other model is used.
The long side of a church runs along x, with the towers at -x and the choir at +x."""
import math
import numpy as np
import details

PLINTH = 4.5   # height of the wall below the cathedral
LEVEL = .6     # height of the stone terrace around a church


def bays(m, a, b, y0, y1, count, cell, rows=1):
    """A wall seen from outside with a on the left. Every bay shows one whole cell in each row."""
    a, b = np.asarray(a, float), np.asarray(b, float)
    for i in range(count):
        p, q = a + (b - a) * i / count, a + (b - a) * (i + 1) / count
        for row in range(rows):
            low, high = y0 + (y1 - y0) * row / rows, y0 + (y1 - y0) * (row + 1) / rows
            m.quad((p[0], low, p[1]), (q[0], low, q[1]), (q[0], high, q[1]), (p[0], high, p[1]), cell)


def corners(x, z, radius, sides, turn=0.):
    """The outline of a tower, counter-clockwise from above, so that every side reads from left to right."""
    return [(x + radius * math.sin(turn + 2 * math.pi * k / sides), z + radius * math.cos(turn + 2 * math.pi * k / sides)) for k in range(sides)]


def square(x, z, half):
    return [(x - half, z + half), (x + half, z + half), (x + half, z - half), (x - half, z - half)]


def storey(m, ring, y0, y1, cell, count=1, rows=1):
    m.part = 'walls'
    for a, b in zip(ring, ring[1:] + ring[:1]):
        bays(m, a, b, y0, y1, count, cell, rows)


def spire(m, ring, y0, y1, cell, rows=1, tip=0.):
    """A pointed roof over an outline. Rows keep the cell from stretching on a tall one."""
    m.part = 'roof'
    centre = np.mean(ring, 0)
    for a, b in zip(ring, ring[1:] + ring[:1]):
        a, b = np.asarray(a), np.asarray(b)
        for row in range(rows):
            low, high = row / rows * (1 - tip), (row + 1) / rows * (1 - tip)
            ya, yb = y0 + (y1 - y0) * row / rows, y0 + (y1 - y0) * (row + 1) / rows
            p, q, r, s = (a + (centre - a) * low, b + (centre - b) * low, b + (centre - b) * high, a + (centre - a) * high)
            if high < 1:
                m.quad((p[0], ya, p[1]), (q[0], ya, q[1]), (r[0], yb, r[1]), (s[0], yb, s[1]), cell)
            else:
                m.triangle((p[0], ya, p[1]), (q[0], ya, q[1]), (centre[0], yb, centre[1]), cell, 1)


def pinnacle(m, x, z, y0, y1, half, cell):
    """A slim pier with a pointed end."""
    ring = square(x, z, half)
    neck = y1 - half * 5
    storey(m, ring, y0, neck, cell)
    spire(m, ring, neck, y1, cell)


def slope(m, a, b, c, d, cell, tile=6.):
    m.part = 'roof'
    m.sheet(a, b, c, d, cell, tile)


def ridge_roof(m, x0, x1, half, y, rise, cell, gable=None, tile=8., along='x', middle=0.):
    """Two slopes along x or z. A gable names the cell of both ends."""
    def at(s, h, side):
        return (s, h, middle + side) if along == 'x' else (middle + side, h, -s)
    for sign in (1, -1):
        low = [at(x0, y, half * sign), at(x1, y, half * sign), at(x1, y + rise, 0), at(x0, y + rise, 0)]
        slope(m, *(low if sign > 0 else [low[1], low[0], low[3], low[2]]), cell, tile)
    if gable:
        m.part = 'walls'
        m.triangle(at(x1, y, half), at(x1, y, -half), at(x1, y + rise, 0), gable, 1)
        m.triangle(at(x0, y, -half), at(x0, y, half), at(x0, y + rise, 0), gable, 1)


def terrace(m, w, d, fine):
    m.part = 'floors'
    m.box((-w, 0, -d), (w, LEVEL, d), 'stone', top='concrete', tile=8 if fine else 24)


def cathedral(m, r, rng, fine):
    """Two spires in the west, five aisles, a transept and a choir with chapels, held by flying buttresses."""
    w, d = r['width'] / 2, r['depth'] / 2
    # The hill falls away towards the river. A wall of stone carries the floor there, and the hill hides it elsewhere.
    m.part = 'floors'
    m.box((-w, 0, -d), (w, PLINTH, d), 'stone', tile=8 if fine else 24)
    above = len(m.positions)
    terrace(m, w, d, fine)
    stone, window, small, trim, lead = 'gothic.plain', 'gothic.window', 'gothic.tracery', 'gothic.trim', 'roof_lead'
    high, aisle, inner, outer = 44., 20., 7.8, 22.6
    west, cross, apse = -w + 29, 12., 47.
    arm, reach = 15.6, d - 1.5
    # The nave and the choir: a high middle between low aisles.
    for x0, x1 in ((west, cross - arm), (cross + arm, apse)):
        count = max(1, round((x1 - x0) / 7.5))
        for sign in (1, -1):
            ends = [(x0, outer * sign), (x1, outer * sign)][::sign]
            m.part = 'walls'
            bays(m, *ends, LEVEL, aisle, count, window)
            # The high wall goes on to the transept, whose own aisles are low as well.
            from_x, to_x = min(x0, cross + inner) if x0 > cross else x0, max(x1, cross - inner) if x1 < cross else x1
            ends = [(from_x, inner * sign), (to_x, inner * sign)][::sign]
            bays(m, *ends, aisle + 3, high, count + 1, window)
            low = [(x0, aisle, outer * sign), (x1, aisle, outer * sign), (x1, aisle + 3, inner * sign), (x0, aisle + 3, inner * sign)]
            slope(m, *(low if sign > 0 else [low[1], low[0], low[3], low[2]]), lead, 8 if fine else 16)
            for i in range(count + 1):
                x = x0 + (x1 - x0) * i / count
                buttress(m, x, sign, outer, inner, aisle, high, fine)
    ridge_roof(m, west - 2, apse, inner + .6, high, 17, lead, tile=9 if fine else 20)
    # The transept has the same section, with a portal and a great window at both ends.
    for sign in (1, -1):
        z = reach * sign
        m.part = 'walls'
        front = [(cross - inner, z), (cross + inner, z)][::sign]
        bays(m, *front, LEVEL, 14, 1, 'gothic.plain')
        bays(m, *front, 14, high, 1, window)
        for side in (1, -1):
            a, b = cross + side * inner, cross + side * arm
            left, right = sorted((a, b))
            low = [(left, z), (right, z)][::sign]
            bays(m, *low, LEVEL, aisle, 1, window)
            flank = [(b, z), (b, outer * sign)] if side * sign > 0 else [(b, outer * sign), (b, z)]
            bays(m, *flank, LEVEL, aisle, 3, window)
            wall = [(a, z), (a, inner * sign)] if side * sign > 0 else [(a, inner * sign), (a, z)]
            bays(m, *wall, aisle + 3, high, 4, window)
            roof = [(b, aisle, z), (b, aisle, inner * sign), (a, aisle + 3, inner * sign), (a, aisle + 3, z)]
            slope(m, *(roof if side * sign > 0 else [roof[1], roof[0], roof[3], roof[2]]), lead, 8 if fine else 16)
            m.part = 'walls'
            points = [(b, aisle, z), (a, aisle, z), (a, aisle + 3, z)]
            m.triangle(*(points if side * sign < 0 else [points[1], points[0], points[2]]), stone, 1)
            pinnacle(m, a + side * .6, z - sign * .4, LEVEL, high + 14, 1.5, trim)
            pinnacle(m, b - side * 1.2, z - sign * .1, LEVEL, aisle + 12, 1.4, trim)
        if fine == 2:
            portal(m, (cross, z), (0, sign), inner - .1)
    ridge_roof(m, -reach, reach, inner + .6, high, 17, lead, stone, 9 if fine else 20, 'z', cross)
    # The choir ends in half a polygon, with a ring of chapels around it.
    sides = 7 if fine else 5
    for radius, y0, y1, cell in ((outer, LEVEL, aisle - 3, window), (inner, aisle + 3, high, window)):
        ring = [(apse + radius * math.sin(math.pi * k / sides), radius * math.cos(math.pi * k / sides)) for k in range(sides + 1)]
        m.part = 'walls'
        for a, b in zip(ring, ring[1:]):
            bays(m, a, b, y0, y1, 1, cell)
    for k in range(sides):
        a, b = math.pi * k / sides, math.pi * (k + 1) / sides
        p, q = ((apse + outer * math.sin(t), aisle - 3, outer * math.cos(t)) for t in (a, b))
        s, t = ((apse + inner * math.sin(t), aisle + 3, inner * math.cos(t)) for t in (b, a))
        slope(m, p, q, s, t, lead, 8 if fine else 16)
        g, h = ((apse + (inner + .6) * math.sin(t), high, (inner + .6) * math.cos(t)) for t in (a, b))
        m.part = 'roof'
        m.triangle(g, h, (apse, high + 17, 0), lead, 1)
        if k:
            east = np.array((math.sin(a), math.cos(a)))
            foot, head = np.array((apse, 0)) + east * (outer + .6), np.array((apse, 0)) + east * inner
            m.part = 'walls'
            pinnacle(m, *foot, LEVEL, aisle + 14, 1.2, trim)
            if fine:
                m.beam((foot[0], aisle + 5, foot[1]), (head[0], high - 8, head[1]), .55, trim)
    # The turret over the crossing.
    turret = corners(cross, 0, 4.2, 8, math.pi / 8)
    storey(m, turret, high + 11, high + 30, small)
    spire(m, turret, high + 30, 108, lead, 2 if fine else 1)
    west_front(m, w, west, fine)
    m.positions[above:] = [np.asarray(point) + (0, PLINTH, 0) for point in m.positions[above:]]


def buttress(m, x, sign, outer, inner, aisle, high, fine):
    """A pier outside the aisle and an arch over its roof to the high wall."""
    trim = 'gothic.trim'
    m.part = 'walls'
    pinnacle(m, x, (outer + .7) * sign, LEVEL, aisle + 14, 1.1, trim)
    if fine:
        m.part = 'walls'
        middle = (outer + inner) / 2
        pinnacle(m, x, middle * sign, aisle + 1, aisle + 18, .9, trim)
        for y0, y1 in ((aisle + 6, high - 9), (aisle + 11, high - 3)) if fine == 2 else ((aisle + 8, high - 6),):
            half = y0 + (y1 - y0) * .5
            m.part = 'walls'
            m.beam((x, y0, outer * sign), (x, half, middle * sign), .45, trim)
            m.beam((x, half, middle * sign), (x, y1, inner * sign), .45, trim)
    pinnacle(m, x, (inner + .1) * sign, high - 1, high + 7, .7, trim)


def portal(m, middle, out, width):
    """Stepped arches around a door."""
    out = np.asarray(out, float)
    side = np.array((out[1], -out[0]))
    middle = np.asarray(middle, float)
    face = details.Facade(m, middle - side * width, middle + side * width)
    m.part = 'fittings'
    for step in range(3):
        half, top, deep = width * (.72 - step * .14), 12.6 - step * 1.5, 1.05 - step * .3
        for a, b in ((width - half, width - half + 1.), (width + half - 1., width + half)):
            face.block(a, b, LEVEL, top - half * .8, 0, deep, 'gothic.trim', 'flr')
        for sign in (1, -1):
            low, tip = face.at(width + half * sign, top - half * .8, deep - .45), face.at(width, top + half * .5, deep - .45)
            m.beam(low, tip, .4, 'gothic.trim')
    face.block(width - 1.9, width + 1.9, LEVEL, 5.6, 0, .12, 'door_brown', 'flrt')


def west_front(m, w, west, fine):
    """Two towers that turn from squares into octagons and end in open spires, and the gable between them."""
    stone, window, small, trim = 'gothic.plain', 'gothic.window', 'gothic.tracery', 'gothic.trim'
    for sign in (1, -1):
        x, z = -w + 15.2, 17.4 * sign
        for y0, y1, half, count, cell in ((LEVEL, 21, 13.6, 2, window), (21, 46, 13., 2, window), (46, 70, 12., 2, small)):
            storey(m, square(x, z, half), y0, y1, cell, count)
            if fine:
                m.part = 'fittings'
                m.box((x - half - .4, y1 - .8, z - half - .4), (x + half + .4, y1 + .3, z + half + .4), trim, bottom=fine == 2)
            for u, v in ((-1, -1), (-1, 1), (1, -1), (1, 1)):
                # The buttresses at the corners grow thinner with every storey.
                thick = 2.3 - (y0 > 20) * .4 - (y0 > 45) * .4
                m.part = 'walls'
                m.box((x + u * half - thick, y0, z + v * half - thick), (x + u * half + thick, y1, z + v * half + thick), stone, tile=9 if fine else 26)
                if fine:
                    for a, b in ((u, 0), (0, v)):
                        pinnacle(m, x + a * (half + .2), z + b * (half + .2), y1 - 9, y1 + 7, .7, trim)
        m.quad(*((u, 70, v) for u, v in square(x, z, 13)), 'stone')
        eight = corners(x, z, 9.6, 8, math.pi / 8)
        storey(m, eight, 70, 98, window)
        for u, v in ((-1, -1), (-1, 1), (1, -1), (1, 1)):
            pinnacle(m, x + u * 10, z + v * 10, 70, 100, 2.1, small if fine else trim)
        for point in eight if fine else ():
            pinnacle(m, *(np.array((x, z)) + (np.asarray(point) - (x, z)) * 1.04), 92, 106, .7, trim)
        spire(m, eight, 98, 154, small, 7 if fine else 3, .03)
        if fine == 2:
            m.part = 'fittings'
            for a in eight:
                # Leaves of stone climb along every edge.
                for k in range(1, 12):
                    t = k / 12
                    p = np.asarray(a) + (np.array((x, z)) - a) * t * .97
                    out = (p - (x, z)) / max(.4, np.linalg.norm(p - (x, z)))
                    m.turned_box((p[0] + out[0] * .3, 98 + 56 * t, p[1] + out[1] * .3), (.34, .42, .34), math.atan2(out[0], out[1]), trim)
        m.part = 'roof'
        for y, half in ((153, 1.2), (155.2, .7)):
            m.box((x - half, y - .4, z - half), (x + half, y + .5, z + half), trim, bottom=True)
        m.beam((x, 153, z), (x, 157.4, z), .3, trim)
    # The gable of the nave stands between the towers.
    m.part = 'walls'
    x = -w + 3.4
    bays(m, (x, -4.6), (x, 4.6), LEVEL, 16, 1, stone)
    bays(m, (x, -4.6), (x, 4.6), 16, 44, 1, window)
    m.triangle((x, 44, -4.8), (x, 44, 4.8), (x, 64, 0), stone, 1)
    for sign in (1, -1):
        low = [(x, 44, 4.8 * sign), (west, 44, 4.8 * sign), (west, 61, 0), (x, 64, 0)]
        slope(m, *(low if sign > 0 else [low[1], low[0], low[3], low[2]]), 'roof_lead', 10)
    if fine == 2:
        portal(m, (x, 0), (-1, 0), 4.4)
        for sign in (1, -1):
            portal(m, (-w + 1.6, 17.4 * sign), (-1, 0), 5.5)


def station_hall(m, r, rng, fine):
    """A great vault of steel and glass between two lower ones, open to the tracks at both ends."""
    w, d, top = r['width'] / 2, r['depth'] / 2, r['height']
    green, glass = 'steel_green', 'glass_vault'
    m.part = 'floors'
    m.box((-w, 0, -d), (w, .3, d), 'stone', top='concrete', tile=9 if fine else 40)
    aisle, foot = 11., 6.
    main = d - aisle
    steps, count = (12, 28) if fine == 2 else (8, 14) if fine else (8, 5)

    def arch(half, low, high, middle, n):
        return [(middle + half * math.cos(math.pi * k / n), low + (high - low) * math.sin(math.pi * k / n)) for k in range(n + 1)]
    for half, low, high, middle, n in ((main, foot, top, 0, steps), (aisle / 2, foot, foot + 5, main + aisle / 2, steps // 2), (aisle / 2, foot, foot + 5, -main - aisle / 2, steps // 2)):
        ring = arch(half, low, high, middle, n)
        for (z0, y0), (z1, y1) in zip(ring, ring[1:]):
            m.part = 'roof'
            for i in range(count if fine else 8):
                a, b = -w + 2 * w * i / (count if fine else 8), -w + 2 * w * (i + 1) / (count if fine else 8)
                m.quad((a, y0, z0), (b, y0, z0), (b, y1, z1), (a, y1, z1), glass)
                if fine:
                    # The vault is thin, so the platforms below see it from inside.
                    m.quad((b, y0, z0), (a, y0, z0), (a, y1, z1), (b, y1, z1), glass)
        if fine:
            m.part = 'fittings'
            for i in range(0, count + 1, 2):
                x = min(max(-w + 2 * w * i / count, -w + .3), w - .3)
                for (z0, y0), (z1, y1) in zip(ring, ring[1:]):
                    m.beam((x, y0, z0), (x, y1, z1), .28 if fine == 2 else .4, green)
        # The upper part of both ends is closed with glass.
        shut = [point for point in ring if point[1] > low + (high - low) * .55]
        m.part = 'walls'
        for x, sign in ((w - .2, 1), (-w + .2, -1)):
            for (z0, y0), (z1, y1) in zip(shut, shut[1:]):
                bottom = low + (high - low) * .55
                points = [(x, bottom, z0), (x, bottom, z1), (x, y1, z1), (x, y0, z0)]
                m.quad(*(points if sign > 0 else [points[1], points[0], points[3], points[2]]), glass)
                m.quad(*(points if sign < 0 else [points[1], points[0], points[3], points[2]]), glass)
    # A skylight rides on the ridge.
    m.part = 'roof'
    m.box((-w + 4, top - .6, -4), (w - 4, top + 1.6, 4), glass, top='roof_sheet', tile=9 if fine else 40)
    # Walls of stone carry the outer arches.
    m.part = 'walls'
    for sign in (1, -1):
        ends = [(-w, d * sign), (w, d * sign)][::sign]
        bays(m, *ends, .3, foot, 24 if fine else 6, 'tuff.window')
        inside = ends[::-1]
        bays(m, *[(x, z - .3 * sign) for x, z in inside], .3, foot, 24 if fine else 6, 'tuff.plain')
        if fine:
            m.part = 'fittings'
            for i in range(0, count + 1, 2):
                x = min(max(-w + 2 * w * i / count, -w + .5), w - .5)
                m.box((x - .35, .3, main * sign - .35), (x + .35, foot, main * sign + .35), green)
            m.part = 'walls'
    if fine:
        # Platforms between the tracks.
        m.part = 'floors'
        for k in range(5):
            z = -main + (k + .5) * 2 * main / 5
            m.box((-w + 2, .3, z - 2.6), (w - 2, 1.1, z + 2.6), 'concrete', tile=9)
            if fine == 2:
                m.part = 'fittings'
                for i in range(12):
                    x = -w + (i + .5) * 2 * w / 12
                    m.box((x - .9, 1.1, z - .25), (x + .9, 1.6, z + .25), 'timber')
                    m.beam((x + 5, 1.1, z), (x + 5, 4.4, z), .1, green)
                    m.box((x + 4, 4.4, z - .12), (x + 6, 5, z + .12), 'sign_blue')
                m.part = 'floors'


def romanesque_church(m, r, rng, fine):
    """A short nave, three round choirs and a mighty tower over the crossing with four turrets."""
    w, d = r['width'] / 2, r['depth'] / 2
    stone, window, small, trim, slate = 'tuff.plain', 'tuff.window', 'tuff.tracery', 'tuff.trim', 'roof_slate'
    terrace(m, w, d, fine)
    half, conch = 7.4, 7.6
    cross = w - half - conch - .6
    nave, aisle, eaves, low = 5.6, 11.4, 21., 10.
    west = -w + .8
    sides = (8, 10, 16)[fine]
    # Nave and aisles.
    count = 6
    m.part = 'walls'
    for sign in (1, -1):
        bays(m, *[(west, aisle * sign), (cross - half, aisle * sign)][::sign], LEVEL, low, count, window)
        bays(m, *[(west, nave * sign), (cross - half, nave * sign)][::sign], low + 3, eaves, count, small)
        points = [(west, low, aisle * sign), (cross - half, low, aisle * sign), (cross - half, low + 3, nave * sign), (west, low + 3, nave * sign)]
        slope(m, *(points if sign > 0 else [points[1], points[0], points[3], points[2]]), slate, 4 if fine else 9)
        m.part = 'walls'
        front = [(west, -aisle), (west, -nave)] if sign < 0 else [(west, nave), (west, aisle)]
        bays(m, *front, LEVEL, low, 1, stone)
        a, b, c = (west, low, nave * sign), (west, low, aisle * sign), (west, low + 3, nave * sign)
        m.triangle(*((a, b, c) if sign > 0 else (b, a, c)), stone, 1)
    bays(m, (west, -nave), (west, nave), LEVEL, eaves, 1, window, 2)
    ridge_roof(m, west, cross - half, nave, eaves, 7, slate, stone, 4 if fine else 9)
    # The three choirs, each with a cone of slate.
    for x, z, turn in ((cross + half, 0, math.pi / 2), (cross, half, 0), (cross, -half, math.pi)):
        for y0, y1, cell in ((LEVEL, 10, small), (10, 20, window)):
            ring = [(x + conch * math.sin(turn + math.pi * (k / sides - .5)), z + conch * math.cos(turn + math.pi * (k / sides - .5))) for k in range(sides + 1)]
            m.part = 'walls'
            for a, b in zip(ring, ring[1:]):
                bays(m, a, b, y0, y1, 1, cell)
        for a, b in zip(ring, ring[1:]):
            m.part = 'roof'
            m.triangle((a[0], 20, a[1]), (b[0], 20, b[1]), (x, 27, z), slate, 1)
            if fine == 2:
                m.part = 'fittings'
                for y in (10, 19.6):
                    m.beam((a[0], y, a[1]), (b[0], y, b[1]), .25, trim)
    # The tower.
    tower = square(cross, 0, half)
    storey(m, tower, LEVEL, 27, stone, 2, 3)
    storey(m, tower, 27, 38, window, 3)
    storey(m, tower, 38, 49, small, 4)
    spire(m, square(cross, 0, half + .3), 49, 76, slate, 4 if fine else 2)
    for u in (-1, 1):
        for v in (-1, 1):
            x, z = cross + u * half, v * half
            ring = corners(x, z, 2.7, 8, math.pi / 8)
            storey(m, ring, LEVEL if fine else 18, 38, stone, 1, 4 if fine else 2)
            storey(m, ring, 38, 54, small, 1, 2)
            spire(m, ring, 54, 66, slate, 2 if fine else 1)
    m.beam((cross, 75.4, 0), (cross, 80, 0), .16, 'metal')
    m.beam((cross - 1, 78.4, 0), (cross + 1, 78.4, 0), .12, 'metal')
    if fine == 2:
        m.part = 'fittings'
        for a, b in zip(tower, tower[1:] + tower[:1]):
            face = details.Facade(m, a, b)
            for y in (27, 38, 48.6):
                face.block(0, face.length, y - .3, y + .3, 0, .35, trim)
        for sign in (1, -1):
            face = details.Facade(m, *[(west, aisle * sign), (cross - half, aisle * sign)][::sign])
            for i in range(count + 1):
                s = min(max(0, i * face.length / count - .4), face.length - .8)
                face.block(s, s + .8, LEVEL, low - .2, 0, .3, trim)
        door = details.Facade(m, (west, -nave), (west, nave))
        door.block(nave - 1.8, nave + 1.8, LEVEL, 5.4, 0, .25, trim)
        door.block(nave - 1.2, nave + 1.2, LEVEL, 4.6, .25, .35, 'door_brown', 'flrt')


def fair_tower(m, r, rng, fine):
    """A slim tower of brick from the 1920s with pilasters, an open lookout and a flat cap."""
    half, top = r['width'] / 2, r['height']
    base = 'brick_red.plain'
    ring = square(0, 0, half)
    m.part = 'floors'
    m.box((-half - .6, 0, -half - .6), (half + .6, .6, half + .6), 'stone', tile=4 if fine else 12)
    lower, cap = half - .3, top - 9
    storey(m, square(0, 0, lower), .6, cap, base, 3 if fine else 1, round(cap / 4) if fine else 6)
    m.part = 'walls'
    for a, b in zip(ring, ring[1:] + ring[:1]):
        face = details.Facade(m, a, b)
        for s in (0, face.length * .32, face.length * .68 - .9, face.length - .9) if fine else (0, face.length - .9):
            steps = round(cap / 4) if fine == 2 else 6
            for k in range(steps):
                low, high = .6 + (cap - .6) * k / steps, .6 + (cap - .6) * (k + 1) / steps
                face.block(s, s + .9, low, high, -.3, 0, base, 'flr')
        if fine:
            for k in range(1, round(cap / 4)):
                face.rect(face.length / 2 - .6, face.length / 2 + .6, k * 4, k * 4 + 2.2, -.27, 'glass')
    m.part = 'floors'
    m.box((-half - .5, cap, -half - .5), (half + .5, cap + .7, half + .5), 'concrete', bottom=True)
    storey(m, square(0, 0, half - 1.2), cap + .7, top - 3.4, 'glass_wall', 3)
    m.part = 'walls'
    for x in np.linspace(-half + .2, half - .2, 5 if fine else 2):
        for z in (-half + .2, half - .2):
            for a, b in ((x, z), (z, x)):
                m.box((a - .3, cap + .7, b - .3), (a + .3, top - 3.4, b + .3), base)
    m.part = 'roof'
    m.box((-half - .3, top - 3.4, -half - .3), (half + .3, top - 2.6, half + .3), 'concrete', top='roof_lead', bottom=True)
    m.box((-half + 2, top - 2.6, -half + 2), (half - 2, top - .8, half - 2), base, top='roof_lead')
    m.beam((0, top - .8, 0), (0, top, 0), .3, 'metal')
    if fine == 2:
        door = details.Facade(m, (-half, half), (half, half))
        door.block(half - 1.6, half + 1.6, .6, 4.4, 0, .2, 'stone')
        door.block(half - 1.1, half + 1.1, .6, 3.8, .2, .28, 'door_steel', 'flrt')


def rail_arch(m, r, rng, fine):
    """A pair of steel arches with their hangers over two sections of a bridge. The deck lies at the height zero."""
    w, side, top, thick = r['width'] / 2, r['depth'] / 2, r['height'], .55
    green = 'steel_green'
    panels = 16 if fine else 10
    points = [(-w + 2 * w * k / panels, (top - .7) * (1 - (2 * k / panels - 1) ** 2)) for k in range(panels + 1)]
    m.part = 'fittings'
    for z in (-side + thick, side - thick):
        for (xa, ya), (xb, yb) in zip(points, points[1:]):
            m.beam((xa, ya + .4, z), (xb, yb + .4, z), thick, green)
            if fine:
                # The second chord keeps the arch stiff.
                m.beam((xa, max(.3, ya - 3), z), (xb, max(.3, yb - 3), z), thick * .7, green)
                rising = yb > ya
                m.beam((xa, max(.3, ya - 3) if rising else ya + .4, z), (xb, yb + .4 if rising else max(.3, yb - 3), z), .2, green)
        for x, y in points[1:-1]:
            m.beam((x, 0, z), (x, y, z), .22, green)
        m.beam((-w, .3, z), (w, .3, z), .5, green)
    # Lorries pass below the lowest brace.
    for x, y in points:
        if y > 9:
            m.beam((x, y + .4, -side + thick), (x, y + .4, side - thick), .3, green)


BUILDERS = {f.__name__: f for f in (cathedral, station_hall, romanesque_church, fair_tower, rail_arch)}
