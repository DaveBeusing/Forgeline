"""Fittings that only the near form of a settlement building has. Nothing here may leave the outline of the reduced forms."""
import numpy as np
import details
from details import Facade
from surfaces import uv_rect

STOREY = 2.9


def ridge_and_gutters(m, x0, z0, x1, z1, y, rise, cell, over, hip, ground):
    """Ridge and verge tiles, gutters with downpipes and the ends of the rafters."""
    mid, drop = (z0 + z1) / 2, over * rise / ((z1 - z0) / 2)
    left, right, low, back, front = x0 - over, x1 + over, y - drop, z0 - over, z1 + over
    for i in range(int((right - left - 2 * hip) / .45)):
        x = left + hip + .22 + i * .45
        m.box((x - .19, y + rise + .06, mid - .13), (x + .19, y + rise + .13, mid + .13), cell)
    if not hip:
        for x in (left + .06, right - .06):
            for z, inward in ((front, -.05), (back, .05)):
                m.beam((x, low + .08, z + inward), (x, y + rise + .03, mid), .055, cell)
    m.part = 'fittings'
    for eaves, wall, sign in ((front, z1, 1), (back, z0, -1)):
        m.beam((left + .05, low - .04, eaves - .1 * sign), (right - .05, low - .04, eaves - .1 * sign), .07, 'gutter')
        for x in (x0 + .25, x1 - .25):
            details.downpipe(m, x, low - .06, eaves - .1 * sign, wall + .06 * sign, ground)
        details.rafters(m, left + .3, right - .3, eaves - .16 * sign, (wall, y - .1), low - .02)


def attic_windows(m, x0, z0, x1, z1, y, rise, style):
    """A small window in both gables. Returns the cell of the wall around it."""
    half = (z1 - z0) / 2
    for face in (Facade(m, (x1, z1), (x1, z0)), Facade(m, (x0, z0), (x0, z1))):
        a, b, low, high = half - .5, half + .5, y + .35, y + min(1.55, rise * .55)
        face.block(a - .09, b + .09, low - .09, high + .09, 0, .06, f'{style}.trim')
        face.rect(a, b, low, high, .065, f'{style}.window', details.WIDE if details.is_wide(style) else details.NARROW)
        face.block(half - .03, half + .03, low, high, .065, .1, f'{style}.trim', 'flr')
        details.note(face, a, b, low)
    return f'{style}.plain'


def dormer(m, x, y, z, style, cell):
    """A window with its own small roof."""
    m.part = 'roof'
    face = Facade(m, (x - .8, z), (x + .8, z))
    a, b, low, high = face.framed(0, 1.6, y, 1.3, f'{style}.window', (.2, .16, .8, .84))
    face.recess(a, b, low, high, .12, f'{style}.trim')
    details.note(face, a, b, low)
    face.rect(a, b, low, high, -.12, f'{style}.window', details.WIDE if details.is_wide(style) else details.NARROW)
    face.block(a - .08, b + .08, low - .07, low, 0, .1, f'{style}.trim', 'flrt')
    for (s, t), at in ((((z, z - 1.8)), x + .8), (((z - 1.8, z)), x - .8)):
        m.quad((at, y, s), (at, y, t), (at, y + 1.3, t), (at, y + 1.3, s), f'{style}.plain')
    m.box((x - 1, y + 1.3, z - 2), (x + 1, y + 1.45, z + .2), cell, bottom=True)
    m.beam((x - .95, y + 1.36, z + .15), (x + .95, y + 1.36, z + .15), .045, 'gutter')


def house(m, r, w, d, base, top, rise, style, bay):
    """Steps or a porch, cellar and roof windows, snow guards, an aerial and a dish."""
    bays = max(1, round(2 * w / bay))
    step = 0 if bays % 2 else w / bays
    if r.get('porch'):
        m.part = 'floors'
        m.box((step - 1.9, 0, d), (step + 1.9, base - .02, d + 1.15), 'concrete', top='floorboards')
        m.part = 'fittings'
        for side in (-1, 1):
            x = step + 1.7 * side
            details.railing(m, [(x, base, d + 1.1), (x, base, d + .1)], .85, 'timber', .35)
            details.railing(m, [(step + .76 * side, base, d + 1.1), (x, base, d + 1.1)], .85, 'timber', .3)
        for i in range(8):
            m.beam((step - 1.75 + i * .5, 2.44, d + .02), (step - 1.75 + i * .5, 2.44, d + 1.75), .04, 'timber')
    else:
        m.part = 'floors'
        details.stairs(m, -.9 + step, .9 + step, d + .08, d + 1.1, base - .02, 3)
        m.part = 'fittings'
        details.railing(m, [(.85 + step, .15, d + 1.), (.85 + step, base, d + .1)], .9, 'metal', 1.)
    for x in np.arange(-w + 1.4, w - 1, 3.):
        if abs(x + .35 - step) > 2.2:
            Facade(m, (x, d + .08), (x + .7, d + .08)).rect(0, .7, .08, base - .05, .015, 'grille')
        Facade(m, (x + .7, -d - .08), (x, -d - .08)).rect(0, .7, .08, base - .05, .015, 'grille')
    low, front, hip = top - .5 * rise / d, d + .5, r.get('hip', 0)
    slopes = [((-w - .5, low, front), (w + .5, low, front), (w + .5 - hip, top + rise, 0), (-w - .5 + hip, top + rise, 0)),
              ((w + .5, low, -front), (-w - .5, low, -front), (-w - .5 + hip, top + rise, 0), (w + .5 - hip, top + rise, 0))]
    m.part = 'roof'
    if 'wing' not in r and not r.get('dormers'):
        for u in (.3, .7):
            details.roof_window(m, slopes[0], u, .42)
    for u in (.25, .5):
        details.roof_window(m, slopes[1], u, .42)
    m.part = 'fittings'
    for corners in slopes:
        a, b = details.on_slope(*corners, .04, .16), details.on_slope(*corners, .96, .16)
        m.beam(a + (0, .16, 0), b + (0, .16, 0), .03, 'metal')
    side = 1 if r.get('chimney', .5) < 0 else -1
    details.aerial(m, side * w * .45, -.3, top + rise * .85, top + rise + .85)
    rear = Facade(m, (w, -d), (-w, -d))
    details.dish(rear, w * .35 if side > 0 else w * 1.6, top - .55)
    rear.block(1.1 * w - .3, 1.1 * w + .15, base + .7, base + 1.3, 0, .16, 'metal')


def torn_edge(m, x, y, d):
    """Steel bars and broken pieces at the open end of a storey."""
    m.part = 'floors'
    for z in np.arange(-d + .4, d, .8):
        reach = m.extra.uniform(.3, 1.3)
        m.beam((x - .1, y - .15, z), (x + reach, y - .15 - m.extra.uniform(.1, .8), min(d, max(-d, z + m.extra.uniform(-.3, .3)))), .025, 'metal_rust')
    for _ in range(7):
        half = (m.extra.uniform(.15, .5), .14, m.extra.uniform(.2, .8))
        m.turned_box((x + half[0] * .6, y - .16, m.extra.uniform(-d + 1, d - 1)), half, m.extra.uniform(-.4, .4), 'concrete', m.extra.uniform(-.2, .05))


def stairwell(m, x, d, top, style, first):
    """The entrance of an apartment block: canopy, side walls and a glazed door. A hatch and chimneys on the roof."""
    m.part = 'floors'
    m.box((x - 1.6, 0, d), (x + 1.6, .2, d + 1.8), 'concrete')
    m.part = 'fittings'
    m.box((x - 1.8, 2.7, d), (x + 1.8, 2.9, d + 1.6), 'concrete', bottom=True)
    for s in (x - 1.7, x + 1.52):
        m.box((s, .2, d), (s + .18, 2.7, d + 1.3), f'{style}.trim')
    face = Facade(m, (x - 1.2, d), (x + 1.2, d))
    face.block(0, 2.4, .2, 2.7, 0, .05, f'{style}.trim')
    face.block(.2, 1.15, .25, 2.1, .05, .09, 'door_steel', 'flrt')
    face.block(1.25, 2.2, .25, 2.1, .05, .08, 'glass', 'flrt')
    face.block(.2, 2.2, 2.2, 2.6, .05, .08, 'glass', 'flrt')
    face.block(1.5, 1.9, 2.32, 2.5, .08, .14, 'lamp')
    m.part = 'roof'
    if first:
        details.ladder(m, x + 1.65, 0, top, top + 2.2, (1, 0))
    Facade(m, (x - .5, 1.8), (x + .5, 1.8)).block(0, 1, top + .1, top + 2, 0, .05, 'door_steel', 'flrt')
    for z in (-3.6, 3.4):
        m.box((x + 3, top, z - .3), (x + 3.7, top + 1, z + .3), 'brick_bare')
        m.box((x + 2.92, top + 1, z - .38), (x + 3.78, top + 1.12, z + .38), 'concrete', bottom=True)


def corner_pipes(m, w, d, y0, y1):
    m.part = 'fittings'
    for x in (-w + .2, w - .2):
        for z in (d + .045, -d - .045):
            m.beam((x, y0, z), (x, y1, z), .045, 'gutter')


def flat_roof(m, x0, z0, x1, z1, top, height, units=1):
    """Vents, aerials, air units and a skylight."""
    m.part = 'roof'
    span, deep = x1 - x0, z1 - z0
    count = max(2, round(span / 12))
    for i in range(count):
        details.roof_vent(m, x0 + (i + .35) * span / count, z0 + deep * (.22 if i % 2 else .8), top, .38)
    details.aerial(m, x0 + span * .12, z0 + deep * .5, top, top + height)
    details.aerial(m, x1 - span * .1, z0 + deep * .3, top, top + height * .85)
    for i in range(units):
        details.roof_unit(m, x0 + span * (.28 + .2 * i), z0 + deep * .3, top, (.7, .4, .5))
    m.box((x1 - span * .3, top, z0 + 1.2), (x1 - span * .3 + 1.6, top + .3, z0 + 2.4), 'metal', top='glass')


def shop(m, r, w, d, top, style, bay):
    """Awnings on rails, a cornice, signs across the pavement and doors and grilles behind."""
    ground = .15 + 3.2
    flat_roof(m, -w, -d, w, d, top, 1.9)
    m.part = 'fittings'
    m.box((-w - .12, ground - .02, d - .1), (w + .12, ground + .12, d + .18), 'concrete', bottom=True)
    for x in np.arange(-w + bay, w - bay / 2, bay * 2):
        a, b, low, high, out = x + .1, x + bay - .1, 2.4, 2.95, d + 1.45
        for i in range(4):
            s, t, u, v = a + (b - a) * i / 4, a + (b - a) * (i + 1) / 4, i / 4, (i + 1) / 4
            m.quad((s, low, out), (t, low, out), (t, high, d + .14), (s, high, d + .14), r['awning'], span=(u, 0, v, 1))
            m.quad((t, low - .03, out), (s, low - .03, out), (s, high - .03, d + .14), (t, high - .03, d + .14), 'timber')
            m.quad((s, low - .22, out), (t, low - .22, out), (t, low, out), (s, low, out), r['awning'], span=(u, .6, v, 1))
        for s in (a, b):
            m.beam((s, low, d + 1.42), (s, high - .5, d + .1), .025, 'metal')
        m.beam((a, high, d + .16), (b, high, d + .16), .06, 'metal')
    front, rear = Facade(m, (-w, d), (w, d)), Facade(m, (w, -d), (-w, -d))
    for face, out in ((front, .1), (rear, .045)):
        face.block(0, 2 * w, top - .16, top + .02, 0, out, f'{style}.trim')
        for s in (.12, 2 * w - .12):
            m.beam(face.at(s, .15), face.at(s, top), .045, 'gutter')
    for s in (w * .5, w * 1.5):
        front.block(s - .05, s + .05, 3.6, 4.5, .1, .85, r.get('sign', 'sign_red'))
    rear.block(w * .6, w * .6 + 1.1, .15, 2.3, 0, .045, 'door_steel', 'flrt')
    for level in range(r['storeys']):
        rear.block(w * 1.5, w * 1.5 + .8, 1 + level * 3.2, 1.6 + level * 3.2, 0, .045, 'grille', 'flrt')


def glass_front(m, a, b, y, h, cell):
    """Panes set back between posts. Some stand behind blinds."""
    face = Facade(m, a, b)
    count = round(face.length / 3.4)
    width = face.length / count
    for i in range(count):
        s, t, top = i * width, (i + 1) * width, y + h - .25
        face.block(s, s + .14, y, top, 0, .1, 'metal', 'flr')
        face.recess(s + .14, t, y + .02, top, .22, 'metal')
        face.rect(s + .14, t, y + .02, top, -.22, cell)
        details.note(face, s + .14, t, y + .02)
        if cell == 'glass_wall':
            face.block(s + width / 2 + .03, s + width / 2 + .11, y, top, -.22, -.12, 'metal', 'flr')
            if m.extra.random() < .16:
                face.rect(s + .2, s + width / 2, y + 1.2, top - .1, -.2, 'pane_blind')


def painted_glass(m, a, b, y):
    """High storeys keep their painted panes. Soldiers can look out of every third one."""
    face = Facade(m, a, b)
    count = round(face.length / 3.4)
    for i in range(1, count, 3):
        details.note(face, (i - .3) * face.length / count, (i + .3) * face.length / count, y + .9)


def office_roof(m, w, d, top):
    m.part = 'roof'
    for x in (-w + 2.5, w - 3, w - 6):
        details.roof_unit(m, x, -d + 3, top, (1.1, .6, .8))
    flat_roof(m, -w, -d, w, d, top, 2.7, 0)
    details.ladder(m, 3.05, 1, top, top + 2.8, (1, 0))
    details.railing(m, [(-3.9, top + 1.9, 3.05), (2.9, top + 1.9, 3.05)], .85)


def hall_bay(m, face, s, width, y, height, name, style, proud):
    """A window or a gate of a hall. Returns false when the bay is a plain wall."""
    if name == 'roller_door':
        face.recess(s, s + width, y, y + height, .25, f'{style}.trim', floor=False)
        face.rect(s, s + width, y, y + height, -.25, name)
        return True
    if name.endswith(('.plain', '.worn')):
        return False
    details.window(face, s, width, y, height, style, name.endswith('dark'), m.extra, True, None, proud)
    return True


def hall_wall(face, bays, width, y, style):
    """Pilasters between the bays, a base and a cornice."""
    for bay in range(bays):
        face.block(bay * width, bay * width + .4, 0, y - .3, 0, .18, f'{style}.plain', 'flr')
    face.block(0, face.length, y - .3, y - .05, 0, .2, f'{style}.trim')
    face.block(0, face.length, 0, .5, 0, .06, 'concrete', 'ft')


def saw_tooth(m, x0, x1, y, top, d, cell):
    """Posts in front of the glass, seams on the slope, a gutter and vents."""
    details.ribs(m, (x1, y, d), (x1, y, -d), (x0, top - .04, -d), (x0, top - .04, d), cell, 1.6, .04)
    for i in range(9):
        z = (-d + .06) + (2 * d - .12) * i / 8
        m.beam((x0 + .04, y, z), (x0 + .04, top - .06, z), .04, 'metal')
    for height in (y + .1, (y + top) / 2, top - .06):
        m.beam((x0 + .05, height, -d + .05), (x0 + .05, height, d - .05), .04, 'metal')
    m.beam((x1 - .3, y + .12, -d + .1), (x1 - .3, y + .12, d - .1), .1, 'gutter')
    for z in (-d * .5, d * .45):
        details.roof_vent(m, x0 + (x1 - x0) * .6, z, y + (top - y) * .38, .7, .22)


def truss(m, x, z0, z1, y, top):
    """A steel girder below an open roof."""
    mid = (z0 + z1) / 2

    def height(z):
        return top - (top - y) * abs(z - mid) / (mid - z0) - .1
    m.beam((x, y - .1, z0 + .1), (x, y - .1, z1 - .1), .09, 'metal_rust')
    for i in range(1, 6):
        z = z0 + (z1 - z0) * i / 6
        m.beam((x, y - .1, z), (x, height(z), z), .05, 'metal_rust')
        if i != 3:
            side = z + (z1 - z0) / 6 * (1 if z < mid else -1)
            m.beam((x, y - .1, z), (x, height(side), side), .04, 'metal_rust')


def hall(m, r, w, d, y):
    """Skylights, ridge vents, a ladder, gate canopies with lamps and posts, an office door and pipes."""
    rise = r['rise']
    low, levels, bays = y - .4 * rise / d, max(1, round(y / 3)), round(2 * w / 4)
    width, lights = 2 * w / bays, round(2 * w / 6)
    m.part = 'roof'
    for corners in (((-w - .4, low, d + .4), (w + .4, low, d + .4), (w + .4, y + rise, 0), (-w - .4, y + rise, 0)),
                    ((w + .4, low, -d - .4), (-w - .4, low, -d - .4), (-w - .4, y + rise, 0), (w + .4, y + rise, 0))):
        for i in range(lights):
            details.roof_window(m, corners, (i + .5) / lights, .55, 1.3, 3.2)
    m.part = 'fittings'
    for x in np.arange(-w + 4, w - 2, 8):
        for side in (1, -1):
            Facade(m, (x - .5 * side, .6 * side), (x + .5 * side, .6 * side)).rect(0, 1, y + rise - .2, y + rise + .55, .02, 'grille')
    details.ladder(m, w + .3, -d * .4, .4, y, (1, 0))
    front, back = Facade(m, (-w, d), (w, d)), Facade(m, (w, -d), (-w, -d))
    gates = r.get('gates', ())
    for gate in gates:
        a, height = gate * width, max(1, levels - 1) * y / levels
        front.block(a - .3, a + width + .3, height + .1, height + .22, 0, 1.4, 'metal', top='roof_sheet')
        front.block(a + width / 2 - .2, a + width / 2 + .2, height + .35, height + .55, .18, .5, 'lamp')
        for s in (a - .25, a + width + .25):
            m.beam(front.at(s, 0, 1.5), front.at(s, 1.1, 1.5), .09, 'paint_yellow')
    s = next(b for b in range(1, bays) if b not in gates) * width + 1.4
    front.block(s, s + 1.1, .5, 2.7, .02, .22, 'door_steel', 'flrt')
    front.block(s - .2, s + 1.3, 2.85, 2.95, .1, 1, 'metal')
    for level in (.35, .55):
        m.beam(back.at(.5, y * level, .28), back.at(2 * w - .5, y * level, .28), .09, 'metal_rust')
    for s in np.arange(1, 2 * w, 4):
        back.block(s, s + .1, y * .33, y * .58, .18, .3, 'metal', 'flr')


def barn(m, r, w, d, bays):
    """Board walls with battens, two leaf doors, hatches and a hay loft."""
    style, y, rise, width = r['wall'], r['eaves'], r['rise'], 2 * w / bays
    trim = f'{style}.trim'
    for sign in (1, -1):
        face = Facade(m, (-w * sign, d * sign), (w * sign, d * sign))
        for bay in range(bays):
            s = bay * width
            worn = m.wear.random() < m.wear_share
            if sign == 1 and bay == bays // 2:
                face.recess(s, s + width, 0, y, .15, 'timber', floor=False)
                for leaf in (s, s + width / 2):
                    a, b = leaf + .03, leaf + width / 2 - .03
                    face.block(a, b, .08, y - .1, -.15, -.08, 'timber', 'flrt')
                    for h in (.35, y * .5, y - .35):
                        face.block(a, b, h - .08, h + .08, -.08, -.03, trim, 'ftb')
                    for h0, h1 in ((.4, y * .5), (y - .4, y * .5)):
                        m.beam(face.at(a + .1, h0, -.04), face.at(b - .1, h1, -.04), .05, trim)
                face.block(s - .3, s + width + .3, y - .1, y + .02, 0, .12, 'metal')
                continue
            face.rect(s, s + width, 0, y, 0, f"{style}.{'worn' if worn else 'plain'}")
            if bay % 2 == (0 if sign < 0 else 1):
                a = s + width / 2 - .45
                face.block(a - .08, a + .98, y * .5 - .08, y * .5 + .78, 0, .05, trim)
                face.rect(a, a + .9, y * .5, y * .5 + .7, .06, 'pane_broken' if m.extra.random() < .4 else 'glass')
                face.block(a + .42, a + .48, y * .5, y * .5 + .7, .06, .09, trim, 'flr')
        for i in range(bays * 3 + 1):
            s = min(i * width / 3, 2 * w - .1)
            if not (sign == 1 and bays // 2 * width - .05 < s < (bays // 2 + 1) * width - .05):
                face.block(s, s + .1, 0, y, 0, .05, f'{style}.plain', 'flr')
        face.block(0, 2 * w, 0, .3, 0, .08, 'stone', 'ft')
    for sign in (1, -1):
        face = Facade(m, (w * sign, d * sign), (w * sign, -d * sign))
        m.sheet(face.at(0, 0), face.at(2 * d, 0), face.at(2 * d, y), face.at(0, y), f'{style}.plain')
        count = round(2 * d / 1.2)
        for i in range(count + 1):
            s = min(i * 2 * d / count, 2 * d - .1)
            face.block(s, s + .1, 0, y + rise * max(0, 1 - abs(s + .05 - d) / d) - .1, 0, .05, f'{style}.plain', 'flr')
        face.block(0, 2 * d, y - .08, y + .08, 0, .08, trim)
        face.block(d - .9, d + .9, y * .9, y * .9 + 1.8, .05, .1, 'timber', 'flrt')
        for h in (y * .9 + .2, y * .9 + 1.5):
            face.block(d - .9, d + .9, h, h + .14, .1, .13, trim, 'ftb')
        m.beam(face.at(d, y * .9 + 2.1), face.at(d, y * .9 + 2.1, .5), .07, 'timber')
        face.block(1, 2, .1, 2.1, .05, .09, 'timber', 'flrt')


def shed_front(m, a, b, d, front, r):
    """A door or a gate between posts."""
    face, wide, style = Facade(m, (a, d), (b, d)), b - a, r['wall']
    if not r.get('door'):
        details.entrance(face, 0, wide, 0, front, style, m.extra, 'timber', canopy=False)
        face.block(wide * .74, wide * .9, 1.2, 1.8, .01, .05, f'{style}.trim')
        face.rect(wide * .75, wide * .89, 1.25, 1.75, .06, 'glass')
        return
    s, t, high = .22, wide - .22, front - .35
    face.rect(0, s, 0, front, 0, f'{style}.plain', (0, 0, .08, 1))
    face.rect(t, wide, 0, front, 0, f'{style}.plain', (.92, 0, 1, 1))
    face.rect(s, t, high, front, 0, f'{style}.plain', (.08, 0, .92, .13))
    face.recess(s, t, 0, high, .16, 'concrete')
    for i in range(5):
        y = high * i / 5
        face.rect(s, t, y, y + high / 5, -.16, r['door'], (0, .2 * (4 - i), 1, .2 * (5 - i)))
        face.block(s, t, y, y + .04, -.16, -.12, 'metal', 'ftb')
    face.block((s + t) / 2 - .12, (s + t) / 2 + .12, .85, .93, -.14, -.06, 'metal')
    face.block(s - .05, t + .05, high, high + .1, 0, .05, 'concrete')


def shed(m, r, w, d, front, back):
    """Seams, posts, battens, a gutter, vents and firewood against the wall."""
    style, o = r['wall'], .25
    post = 'timber' if style.startswith('wood') else 'concrete'
    m.part = 'roof'
    if 'sheet' in r['roof']:
        details.ribs(m, (-w - o, front + .01, d + o), (w + o, front + .01, d + o), (w + o, back + .01, -d - o), (-w - o, back + .01, -d - o), r['roof'], .55, .049)
    for x in np.arange(-w + 1.5, w, 6):
        details.roof_vent(m, x, -d * .4, back - .15, .3, .08)
    m.part = 'fittings'
    m.beam((-w - o + .05, back - .02, -d - o + .08), (w + o - .05, back - .02, -d - o + .08), .055, 'gutter')
    details.downpipe(m, w - .2, back - .04, -d - o + .08, -d - .05, .1)
    count = round(2 * d / .8)
    for side in (-1, 1):
        for i in range(count + 1):
            z = -d + i * 2 * d / count
            top = back + (front - back) * i / count
            m.box((side * (w + .03) - .03, 0, z - .05), (side * (w + .03) + .03, top - .06, z + .05), post)
    rear, count = Facade(m, (w, -d), (-w, -d)), round(2 * w / 1.2)
    for i in range(count + 1):
        s = i * (2 * w - .1) / count
        rear.block(s, s + .1, 0, back - .06, 0, .05, post, 'flr')
    if post == 'timber':
        rear.block(.4, 2.4, .1, 1.2, .05, .22, 'firewood')


def ruined_bay(m, face, s0, width, y0, left, right, cell, style, thick):
    """A thick broken wall. A window is open to both sides, and the upper edge is ragged."""
    hole = details.WIDE if details.is_wide(style) else details.NARROW
    pieces, whole = 5, min(left, right) > STOREY - .02
    edge = [left + (right - left) * i / pieces for i in range(pieces + 1)]
    if not whole:
        edge[1:-1] = [max(.05, min(STOREY, h + m.extra.uniform(-.28, .18))) for h in edge[1:-1]]
    line = [(s0 + width * i / pieces, h) for i, h in enumerate(edge)]
    a, b = s0 + hole[0] * width, s0 + hole[2] * width
    low, top = (1 - hole[3]) * STOREY, (1 - hole[1]) * STOREY
    window = cell.endswith('window_dark') and min(edge) > top - .5

    def crest(s):
        return float(np.interp(s, [p for p, _ in line], [h for _, h in line]))

    def both(s, t, bottom, ys, yt):
        for name, front in ((cell, True), ('interior', False)):
            u0, v0, u1, v1 = uv_rect(name)
            points = [(s, bottom), (t, bottom), (t, yt), (s, ys)]
            uvs = [(u0 + (u1 - u0) * (p - s0) / width, v1 + (v0 - v1) * y / STOREY) for p, y in points]
            corners = [face.at(p, y0 + y, 0 if front else -thick) for p, y in points]
            step = 1 if front else -1
            m.polygon(corners[::step], uvs[::step])

    def along(s, t, bottom):
        cuts = [s] + [p for p, _ in line if s + .02 < p < t - .02] + [t]
        for p, q in zip(cuts, cuts[1:]):
            both(p, q, bottom, crest(p), crest(q))
            if not whole or y0 > 0:
                m.quad(face.at(p, y0 + crest(p)), face.at(q, y0 + crest(q)), face.at(q, y0 + crest(q), -thick), face.at(p, y0 + crest(p), -thick), 'brick_bare')
    if not window:
        along(s0, s0 + width, 0)
        return
    high = min(top, min(edge) - .05)
    along(s0, a, 0)
    along(b, s0 + width, 0)
    along(a, b, high)
    both(a, b, 0, low, low)
    face.recess(a, b, y0 + low, y0 + high, thick, 'brick_bare')
    if m.extra.random() < .6:
        for s in (a, b - .07):
            face.block(s, s + .07, y0 + low, y0 + high, -.2, -.12, 'paint_burnt', 'flr')


def shell(m, w, d, tallest):
    """Charred joists, a fallen part of the roof, the chimney and more broken pieces."""
    m.part = 'floors'
    if tallest > 4:
        for i in range(9):
            x, end = -w + .5 + i * (2 * w - 1) / 8, m.extra.uniform(-.2, .9) * d
            if m.extra.random() < .7:
                m.beam((x, STOREY - .1, -d + .3), (x, STOREY - .1 - (.8 if end < d * .7 else 0), end), .09, 'paint_burnt')
    for i in range(7):
        x = -w * .1 + i * .55
        m.beam((x, .3, -d * .1), (x + .4, tallest * .38, d * .72), .06, 'paint_burnt')
    for i in range(5):
        t = (i + .5) / 5.5
        y, z = .4 + (tallest * .38 - .3) * t, -d * .1 + d * .82 * t
        m.beam((-w * .1 - .2, y, z), (-w * .1 + 3.9, y + .05, z), .045, 'timber')
    m.box((w * .45, .1, -d * .5), (w * .45 + .75, tallest * .82, -d * .5 + .75), 'brick_bare', tile=3)
    for _ in range(38):
        half = m.extra.uniform(.1, .42, 3)
        m.turned_box((m.extra.uniform(-w * .8, w * .8), .12 + half[1] * .6, m.extra.uniform(-d * .8, d * .8)), half, m.extra.uniform(0, 3),
                     ('rubble', 'brick_bare', 'roof_tile_red', 'paint_burnt')[m.extra.integers(4)], m.extra.uniform(-.4, .4))


def church(m, w, d, nave, style):
    """Buttresses, a cornice, a portal, clocks and louvres on the tower, and gutters."""
    trim = f'{style}.trim'
    m.part = 'fittings'
    for sign in (1, -1):
        face = Facade(m, (-w, d), (nave, d)) if sign > 0 else Facade(m, (nave, -d), (-w, -d))
        count = round(face.length / 3)
        for i in range(count + 1):
            s = min(max(0, i * face.length / count - .3), face.length - .6)
            face.block(s, s + .6, 0, 3, 0, .5, f'{style}.plain')
            face.block(s, s + .6, 3, 5, 0, .28, f'{style}.plain')
        face.block(0, face.length, 6.1, 6.35, 0, .2, trim)
        face.block(0, face.length, 0, .5, 0, .1, 'stone', 'ft')
    tower = [((nave, 2.5), (w, 2.5)), ((w, 2.5), (w, -2.5)), ((w, -2.5), (nave, -2.5)), ((nave, -2.5), (nave, 2.5))]
    for i, (a, b) in enumerate(tower):
        face = Facade(m, a, b)
        for y in (3.4, 10.2, 13.6, 16.75):
            low = 11.6 if i == 3 else 0
            if y > low:
                face.block(0, 5, y - .1, y + .12, 0, .2, trim)
        for s in (0, 4.5):
            face.block(s, s + .5, 11.6 if i == 3 else 0, 16.6, 0, .1, trim, 'flr')
        # The bells hang behind louvres, with a clock above.
        for s in (1.1, 2.7):
            face.block(s - .1, s + 1.3, 13.9, 14, 0, .2, trim)
            face.block(s, s + 1.2, 14, 16.2, .02, .06, 'louvre', 'flrt')
        face.block(1.6, 3.4, 11.3, 13.1, .02, .12, 'clock')
    portal = Facade(m, (w, 2.5), (w, -2.5))
    portal.block(1.4, 3.6, .3, 3.2, .02, .08, trim)
    portal.block(1.6, 2.48, .3, 2.95, .08, .14, 'door_brown', 'flrt')
    portal.block(2.52, 3.4, .3, 2.95, .08, .14, 'door_brown', 'flrt')
    side = Facade(m, (nave, 2.5), (w, 2.5))
    side.block(1.9, 3.1, .1, 2.6, .02, .1, 'door_brown', 'flrt')
    m.part = 'roof'
    for x in np.arange(-w + 3, nave - 1, 4):
        for sign in (1, -1):
            z = d * .55 * sign
            y = 6.4 + 5 * (1 - .55)
            m.box((x - .4, y - .2, z - .35), (x + .4, y + .55, z + .35), 'louvre', top='roof_slate')


def silo(m, sides):
    """Bands, a bridge with railings, a caged ladder and pipes for the grain."""
    m.part = 'fittings'
    for x in (-3.4, 3.4):
        for y in range(1, 13, 2):
            details.ring(m, x, 0, y, y + .12, 3.05, 'metal', sides)
        for k in range(3):
            m.beam((x + 3 * (.2 + .3 * k), 13.2, 0), (x + 3 * (.1 + .25 * k), 15, 0), .05, 'metal')
    for z in (-.5, .5):
        details.railing(m, [(-3.4, 14.85, z), (3.4, 14.85, z)], .9, 'metal', 1.1)
    details.ladder(m, -3.4, 3.04, 0, 13.4, (0, 1))
    m.beam((2.2, 2.6, 2.8), (2.2, .6, 2.9), .14, 'metal_rust')
    for y in range(1, 15, 2):
        m.box((-.56, y, 1.98), (.56, y + .1, 3.05), 'metal')
        m.beam((-.5, y, 2.5), (.5, y + 1.9, 2.5), .05, 'metal')


def water_tower(m, sides):
    """Bands, windows in the shaft, a gallery, a ladder and a door."""
    m.part = 'fittings'
    for y in (3, 8, 13, 18):
        radius = 2.1 - .4 * y / 20
        details.ring(m, 0, 0, y, y + .25, radius + .06, 'concrete', sides)
    for y in (22, 24.4, 26.7):
        details.ring(m, 0, 0, y, y + .2, 4.27, 'metal_rust', sides)
    details.round_railing(m, 0, 0, 27, 4.28, sides)
    for turn in range(4):
        out = np.array([(0, 1), (1, 0), (0, -1), (-1, 0)][turn], float)
        side = np.array([out[1], -out[0]]) * .5
        for y in (4.5, 9.5, 14.5):
            at = out * (2.1 - .4 * y / 20)
            face = Facade(m, at - side, at + side)
            face.block(.1, .9, y, y + 1.5, -.1, .06, 'brick_red.trim')
            face.rect(.2, .8, y + .12, y + 1.38, .07, 'pane_broken' if m.extra.random() < .4 else 'glass')
    details.ladder(m, 2.06, 0, 2.6, 20, (1, 0))
    door = Facade(m, (-.7, 2.06), (.7, 2.06))
    door.block(0, 1.4, 0, 2.5, -.2, .1, 'brick_red.trim')
    door.block(.2, 1.2, 0, 2.2, .1, .14, 'door_steel', 'flrt')


def smokestack(m, sides):
    """Iron bands, a ladder and warning lamps."""
    m.part = 'fittings'

    def radius(y):
        return 2 - .7 * (y - 3.5) / 32.5
    for y in np.arange(6, 35, 2.6):
        details.ring(m, 0, 0, y, y + .14, radius(y) + .05, 'metal_rust', sides)
    for i in range(8):
        y, high = 3.5 + i * 4, 3.5 + (i + 1) * 4
        for x in (-.22, .22):
            m.beam((x, y, radius(y) + .12), (x, high, radius(high) + .12), .035, 'metal')
    for y in np.arange(4, 35, .8):
        m.beam((-.22, y, radius(y) + .12), (.22, y, radius(y) + .12), .02, 'metal')
    for x, z in ((1, 0), (-1, 0), (0, 1), (0, -1)):
        r = radius(34)
        m.box((x * r - .12, 33.8, z * r - .12), (x * r + .12, 34.1, z * r + .12), 'paint_red', bottom=True)
    m.box((-2.98, 3.5, -2.98), (2.98, 3.62, 2.98), 'concrete')


def tank(m, sides):
    """Steel rings, a spiral stair, a railing, a hatch and pipes with valves."""
    m.part = 'fittings'
    for y in (.05, 2.3, 4.6, 6.85):
        details.ring(m, 0, 0, y, y + .12, 6.04, 'metal', sides)
    details.round_railing(m, 0, 0, 6.97, 5.9, sides)
    m.cylinder(2, 2, 7.3, 8, .5, .5, 'metal', 10, 'metal')
    m.cylinder(-2, -1, 7.3, 8, .2, .2, 'metal', 8, 'rubber')
    for y in np.arange(.5, 7.4, .7):
        m.box((5.62, y, -.66), (6.5, y + .08, .62), 'metal')
    for z in (2, 2.9):
        m.beam((-5.2, .6, z), (-7.9, .6, z), .16, 'metal')
        m.cylinder(-6.9, z, .5, 1.25, .07, .07, 'metal', 6)
        m.cylinder(-6.9, z, 1.25, 1.3, .24, .24, 'paint_red', 10, 'paint_red')
    m.box((-7.2, 0, 1.6), (-6.6, .35, 3.3), 'concrete')
