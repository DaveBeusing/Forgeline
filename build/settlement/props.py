"""Things that stand in yards and on streets. Every one has a full and a reduced form."""
import math
import numpy as np
import details
from surfaces import uv_rect


def woodpile(m, r, rng, fine):
    m.box((-1.3, .12, -.4), (1.3, 1.15, .4), 'firewood', top='bark')
    if fine:
        for x in (-1.36, 1.36):
            for z in (-.32, .32):
                m.beam((x, 0, z), (x, 1.45, z), .05, 'timber')
        m.quad((-1.5, 1.32, .55), (1.5, 1.32, .55), (1.5, 1.52, -.55), (-1.5, 1.52, -.55), 'roof_sheet_rust')
        m.quad((1.5, 1.3, .55), (-1.5, 1.3, .55), (-1.5, 1.5, -.55), (1.5, 1.5, -.55), 'timber')
        for z in (-.25, .25):
            m.box((-1.35, 0, z - .06), (1.35, .12, z + .06), 'timber')
        for i in range(4):
            m.cylinder(-.6 + i * .5 + rng.uniform(-.1, .1), .75, 0, .35, .13, .13, 'bark', 6, 'timber')


def swing(m, r, rng, fine):
    for x in (-1.9, 1.9):
        for z in (-.95, .95):
            m.beam((x, 0, z), (x, 2.4, 0), .05, 'paint_blue')
    m.beam((-1.9, 2.4, 0), (1.9, 2.4, 0), .06, 'paint_red')
    if fine:
        for x, lean in ((-.8, .25), (.8, -.1)):
            for s in (-.22, .22):
                m.beam((x + s, 2.35, 0), (x + s, .5, lean), .014, 'metal')
            m.box((x - .26, .46, lean - .12), (x + .26, .51, lean + .12), 'timber', bottom=True)
        m.box((-1.4, 0, -.8), (1.4, .02, .8), 'sand')


def slide(m, r, rng, fine):
    m.quad((-.3, .35, 1.9), (.3, .35, 1.9), (.3, 1.75, -.5), (-.3, 1.75, -.5), 'metal')
    m.quad((.3, .31, 1.9), (-.3, .31, 1.9), (-.3, 1.71, -.5), (.3, 1.71, -.5), 'metal')
    m.box((-.4, 1.65, -1.2), (.4, 1.75, -.5), 'timber', bottom=True)
    for x in (-.36, .36):
        m.beam((x, .4, 1.9), (x, 1.95, -.5), .04, 'paint_yellow')
        for z in (-1.16, -.54):
            m.beam((x, 0, z), (x, 2.6 if fine else 1.7, z), .04, 'paint_red')
    if fine:
        m.beam((-.3, 0, 1.7), (-.3, .4, 1.7), .035, 'paint_red')
        m.beam((.3, 0, 1.7), (.3, .4, 1.7), .035, 'paint_red')
        details.ladder(m, 0, -1.3, 0, 1.75, (0, -1), .5, .35, 'paint_blue')
        m.quad((-.55, 2.5, -.4), (.55, 2.5, -.4), (.55, 2.9, -.85), (-.55, 2.9, -.85), 'awning_red')
        m.quad((-.55, 2.9, -.85), (.55, 2.9, -.85), (.55, 2.5, -1.3), (-.55, 2.5, -1.3), 'awning_red')


def sandbox(m, r, rng, fine):
    m.box((-1.4, 0, -1.4), (1.4, .16, 1.4), 'sand')
    for lo, hi in (((-1.55, 0, 1.4), (1.55, .3, 1.55)), ((-1.55, 0, -1.55), (1.55, .3, -1.4)),
                   ((-1.55, 0, -1.4), (-1.4, .3, 1.4)), ((1.4, 0, -1.4), (1.55, .3, 1.4))):
        m.box(lo, hi, 'timber')
    if fine:
        m.cylinder(.5, .3, .16, .45, .5, .02, 'sand', 9)
        m.cylinder(-.6, -.5, .16, .36, .1, .13, 'paint_red', 7, 'sand')
        for x, z in ((-1.48, -1.48), (1.48, 1.48), (-1.48, 1.48), (1.48, -1.48)):
            m.box((x - .22, .3, z - .22), (x + .22, .35, z + .22), 'paint_green')


def bench(m, r, rng, fine):
    for i in range(3 if fine else 1):
        z = -.12 + i * .15 if fine else 0
        half = .065 if fine else .22
        m.box((-.9, .42, z - half), (.9, .47, z + half), 'timber', bottom=True)
    for i in range(2 if fine else 1):
        y = .6 + i * .17
        m.box((-.9, y, -.3), (.9, y + (.12 if fine else .3), -.26), 'timber', bottom=True)
    for x in (-.7, .7):
        m.box((x - .06, 0, -.28), (x + .06, .42, .2), 'concrete')
        m.beam((x, .4, -.24), (x, .9, -.33), .03, 'metal')


def dumpster(m, r, rng, fine):
    cell = 'paint_green'
    m.box((-.85, .2, -.5), (.85, 1.15, .5), cell, top='rubble')
    if fine:
        for x in (-.55, 0, .55):
            m.box((x - .04, .2, .5), (x + .04, 1.15, .54), cell)
        m.quad((-.88, 1.17, .54), (0, 1.17, .54), (0, 1.32, -.54), (-.88, 1.32, -.54), cell)
        m.quad((.02, 1.2, -.5), (.88, 1.2, -.5), (.88, 1.95, -.85), (.02, 1.95, -.85), cell)
        m.quad((.88, 1.2, -.5), (.02, 1.2, -.5), (.02, 1.95, -.85), (.88, 1.95, -.85), cell)
        for x in (-.75, .75):
            for z in (-.4, .4):
                m.box((x - .06, 0, z - .1), (x + .06, .2, z + .1), 'rubber')
        for z in (-.62, .62):
            m.beam((-.9, 1, z), (.9, 1, z), .03, 'metal')


def bins(m, r, rng, fine):
    for i, cell in enumerate(('metal', 'paint_green', 'metal')):
        x, z = (i - 1) * .75, rng.uniform(-.1, .1)
        m.cylinder(x, z, 0, .85, .24, .29, cell, 10 if fine else 6, 'rubble')
        if fine and i != 1:
            m.cylinder(x, z, .85, .97, .32, .1, cell, 10, 'metal')
            m.beam((x - .32, .6, z), (x - .24, .6, z), .03, 'metal')
    if fine:
        m.blob((.35, .2, .55), (.28, .24, .25), 'paint_burnt', 6, 4, rng, .2)


def well(m, r, rng, fine):
    sides = 12 if fine else 7
    m.cylinder(0, 0, 0, .85, .75, .75, 'stone', sides, 'rubber')
    for x in (-.85, .85):
        m.beam((x, 0, 0), (x, 1.95, 0), .06, 'timber')
    for sign in (1, -1):
        a, b = (-1.15, 1.75, .8 * sign), (1.15, 1.75, .8 * sign)
        c, e = (1.15, 2.35, 0), (-1.15, 2.35, 0)
        m.quad(*((a, b, c, e) if sign > 0 else (b, a, e, c)), 'roof_tile_brown')
        m.quad(*((b, a, e, c) if sign > 0 else (a, b, c, e)), 'timber')
    if fine:
        details.ring(m, 0, 0, .8, .92, .84, 'concrete', sides)
        m.beam((-.85, 1.4, 0), (1.05, 1.4, 0), .08, 'bark')
        m.beam((1.05, 1.4, 0), (1.05, 1.1, 0), .025, 'metal')
        m.beam((.1, 1.4, 0), (.1, 1.05, 0), .012, 'bark')
        m.cylinder(.1, 0, .8, 1.05, .12, .16, 'metal', 8, 'rubber')


def greenhouse(m, r, rng, fine):
    w, d, y, top = 1.6, 2.4, 1.6, 2.4
    m.box((-w - .06, 0, -d - .06), (w + .06, .3, d + .06), 'brick_bare', top='soil')
    m.sheet((-w, .3, d), (w, .3, d), (w, y, d), (-w, y, d), 'greenhouse', 2)
    m.sheet((w, .3, -d), (-w, .3, -d), (-w, y, -d), (w, y, -d), 'greenhouse', 2)
    for s in (1, -1):
        a, b = (w * s, d * s), (w * s, -d * s)
        m.sheet((a[0], .3, a[1]), (b[0], .3, b[1]), (b[0], y, b[1]), (a[0], y, a[1]), 'greenhouse', 1.6)
        m.sheet((a[0], y, a[1]), (b[0], y, b[1]), (0, top, b[1]), (0, top, a[1]), 'greenhouse', 1.6)
        m.triangle((-w * s, y, d * s), (w * s, y, d * s), (0, top, d * s), 'greenhouse', 1)
    if fine:
        m.beam((0, top, -d - .03), (0, top, d + .03), .045, 'timber')
        for x in (-w, w):
            m.beam((x, y, -d), (x, y, d), .04, 'timber')
            for z in np.arange(-d, d + .1, 1.2):
                m.beam((x, .3, z), (x, y, z), .035, 'timber')
                m.beam((x, y, z), (0, top, z), .03, 'timber')
        details.Facade(m, (-w, d), (w, d)).block(1.15, 2.05, .05, 2, 0, .06, 'greenhouse')


def antenna(m, r, rng, fine):
    m.box((-.4, 0, -.4), (.4, .3, .4), 'concrete')
    if not fine:
        m.beam((0, .3, 0), (0, 9.4, 0), .1, 'metal')
        return
    legs = [(.22 * math.sin(k * 2.094), .22 * math.cos(k * 2.094)) for k in range(3)]
    for x, z in legs:
        m.beam((x, .3, z), (x * .5, 8.4, z * .5), .025, 'metal')
    for i in range(12):
        y, share = .5 + i * .66, 1 - .5 * i / 12
        for k in range(3):
            a, b = legs[k], legs[(k + 1) % 3]
            m.beam((a[0] * share, y, a[1] * share), (b[0] * share, y + .55, b[1] * share), .014, 'metal')
    m.beam((0, 8.3, 0), (0, 9.4, 0), .02, 'metal')
    for y, half in ((9.2, .5), (8.8, .7), (8.4, .9)):
        m.beam((-half, y, 0), (half, y, 0), .016, 'metal')
    for x, z in ((1.8, 0), (-.9, 1.56), (-.9, -1.56)):
        m.beam((0, 7, 0), (x, 0, z), .01, 'metal')


def laundry(m, r, rng, fine):
    for x in (-2.2, 2.2):
        m.beam((x, 0, 0), (x, 1.95, 0), .045, 'timber')
        m.beam((x, 1.9, -.45), (x, 1.9, .45), .035, 'timber')
    lines = (-.38, .38) if fine else (0,)
    for z in lines:
        x = -1.95
        if fine:
            m.beam((-2.2, 1.9, z), (2.2, 1.9, z), .01, 'rubber')
        while x < 1.6:
            width, drop = rng.uniform(.45, 1.1), rng.uniform(.6, 1.2)
            width = min(width, 2.1 - x)
            cell = ('cloth_white', 'cloth_blue', 'cloth_red', 'cloth_white')[rng.integers(4)]
            lean = rng.uniform(-.08, .08)
            m.quad((x, 1.88 - drop, z + lean), (x + width, 1.88 - drop, z + lean), (x + width, 1.89, z), (x, 1.89, z), cell)
            m.quad((x + width, 1.88 - drop, z + lean), (x, 1.88 - drop, z + lean), (x, 1.89, z), (x + width, 1.89, z), cell)
            x += width + rng.uniform(.08, .35)


def lean_to(m, r, rng, fine):
    """A small garden shed."""
    w, d = 1.1, .8
    m.box((-w, 0, -d), (w, 1.75, d), 'wood_dark.plain')
    for sign, h in ((1, 2.0), (-1, 1.8)):
        m.quad((w * sign, 1.75, d * sign), (w * sign, 1.75, -d * sign), (w * sign, 1.8 if sign > 0 else 2., -d * sign),
               (w * sign, 2. if sign > 0 else 1.8, d * sign), 'wood_dark.plain')
    m.quad((-w, 1.75, d), (w, 1.75, d), (w, 2, d), (-w, 2, d), 'wood_dark.plain')
    m.quad((-w - .15, 2.03, d + .2), (w + .15, 2.03, d + .2), (w + .15, 1.78, -d - .15), (-w - .15, 1.78, -d - .15), 'roof_bitumen')
    m.quad((w + .15, 1.98, d + .2), (-w - .15, 1.98, d + .2), (-w - .15, 1.73, -d - .15), (w + .15, 1.73, -d - .15), 'timber')
    if fine:
        face = details.Facade(m, (-w, d), (w, d))
        face.block(.3, 1.1, .08, 1.8, 0, .05, 'timber')
        face.block(1.35, 1.95, 1, 1.5, 0, .04, 'paint_white')
        face.rect(1.4, 1.9, 1.05, 1.45, .045, 'glass')
        m.beam((w + .06, 0, .4), (w + .06, 1.6, .2), .02, 'timber')
        m.beam((w + .08, 0, -.1), (w + .06, 1.5, -.2), .02, 'timber')
        m.cylinder(-w - .35, .3, 0, .9, .26, .28, 'metal_rust', 9, 'glass')


def vegetable_bed(m, r, rng, fine):
    m.box((-1.5, 0, -.9), (1.5, .14, .9), 'soil')
    for row in range(4 if fine else 2):
        z = -.68 + row * (.45 if fine else 1.35)
        cell = ('leaf_green', 'crop', 'leaf_olive', 'crop')[row]
        if not fine:
            m.box((-1.4, .14, z - .12), (1.4, .34, z + .12), cell)
            continue
        for i in range(7):
            x, h = -1.3 + i * .43 + rng.uniform(-.05, .05), rng.uniform(.16, .34)
            for a in (.4, 2.):
                dx, dz = .17 * math.cos(a), .17 * math.sin(a)
                m.quad((x - dx, .12, z - dz), (x + dx, .12, z + dz), (x + dx, .14 + h, z + dz), (x - dx, .14 + h, z - dz), cell)
                m.quad((x + dx, .12, z + dz), (x - dx, .12, z - dz), (x - dx, .14 + h, z - dz), (x + dx, .14 + h, z + dz), cell)


def dog_house(m, r, rng, fine):
    m.box((-.45, 0, -.6), (.45, .65, .6), 'wood_red.plain')
    for sign in (1, -1):
        m.quad((.6 * sign, .55, .72 * sign), (.6 * sign, .55, -.72 * sign), (0, 1, -.72 * sign), (0, 1, .72 * sign), 'roof_bitumen')
        m.triangle((-.45 * sign, .65, .6 * sign), (.45 * sign, .65, .6 * sign), (0, .97, .6 * sign), 'wood_red.plain', 1)
    if fine:
        face = details.Facade(m, (-.45, .6), (.45, .6))
        face.block(.18, .72, .02, .6, 0, .03, 'wood_red.trim')
        face.rect(.24, .66, .05, .55, .035, 'rubber')
        m.cylinder(.75, .8, 0, .1, .14, .16, 'metal', 8, 'glass')
        m.beam((0, .75, .6), (-.7, .03, 1.1), .012, 'metal')


def coop(m, r, rng, fine):
    """A hen house with a run."""
    m.box((-1.6, .4, -.6), (-.4, 1.3, .6), 'wood_dark.plain', bottom=True)
    m.quad((-1.75, 1.35, .75), (-.25, 1.35, .75), (-.25, 1.6, -.75), (-1.75, 1.6, -.75), 'roof_sheet_rust')
    m.quad((-.25, 1.32, .75), (-1.75, 1.32, .75), (-1.75, 1.57, -.75), (-.25, 1.57, -.75), 'timber')
    for x in (-1.5, -.5):
        for z in (-.5, .5):
            m.beam((x, 0, z), (x, .42, z), .05, 'timber')
    for a, b in (((-.4, .6), (1.7, .6)), ((1.7, .6), (1.7, -.6)), ((1.7, -.6), (-.4, -.6))):
        for p, q in ((a, b), (b, a)):
            m.quad((p[0], 0, p[1]), (q[0], 0, q[1]), (q[0], 1, q[1]), (p[0], 1, p[1]), 'mesh_wire')
        if fine:
            m.beam((*a[:1], 0, a[1]), (a[0], 1.05, a[1]), .035, 'timber')
            m.beam((a[0], 1.02, a[1]), (b[0], 1.02, b[1]), .03, 'timber')
    if fine:
        m.beam((1.7, 0, -.6), (1.7, 1.05, -.6), .035, 'timber')
        m.quad((-.4, .42, .12), (.5, .02, .12), (.5, .02, -.12), (-.4, .42, -.12), 'timber')
        face = details.Facade(m, (-1.6, .6), (-.4, .6))
        face.block(.35, .85, .55, 1.15, 0, .04, 'timber')
        m.box((.9, .02, -.2), (1.3, .12, .2), 'metal', top='wheat')


def barrels(m, r, rng, fine):
    for x, z, cell in ((-.62, -.2, 'paint_blue'), (.02, .22, 'metal_rust'), (.6, -.28, 'paint_red'), (-.05, -.5, 'paint_blue')):
        m.cylinder(x, z, 0, .88, .29, .29, cell, 12 if fine else 6, cell)
        if fine:
            for y in (.28, .58):
                details.ring(m, x, z, y, y + .04, .305, cell, 12)
    if fine:
        m.cylinder(.02, .22, .88, .92, .05, .05, 'metal', 6, 'rubber')


def pallets(m, r, rng, fine):
    count = 6
    if not fine:
        m.box((-.6, 0, -.42), (.6, count * .15, .42), 'timber')
        return
    for i in range(count):
        y, shift = i * .15, rng.uniform(-.05, .05)
        for z in (-.36, 0, .36):
            m.box((-.6 + shift, y, z - .05), (.6 + shift, y + .11, z + .05), 'timber')
        if i in (0, count - 1):
            for x in (-.5, -.25, 0, .25, .5):
                m.box((x - .06 + shift, y + .11, -.42), (x + .06 + shift, y + .14, .42), 'timber')
        else:
            m.box((-.6 + shift, y + .11, -.42), (.6 + shift, y + .14, .42), 'timber', bottom=True)


def pipes(m, r, rng, fine):
    """A stack of concrete pipes, on its side."""
    sides, radius = 12 if fine else 7, .42
    for x, y in ((-.86, radius), (0, radius), (.86, radius), (-.43, radius * 2.75), (.43, radius * 2.75)):
        for k in range(sides):
            a, b = 2 * math.pi * k / sides, 2 * math.pi * (k + 1) / sides
            p, q = (math.cos(a), math.sin(a)), (math.cos(b), math.sin(b))
            m.quad((x + radius * p[0], y + radius * p[1], 1.5), (x + radius * p[0], y + radius * p[1], -1.5),
                   (x + radius * q[0], y + radius * q[1], -1.5), (x + radius * q[0], y + radius * q[1], 1.5), 'concrete')
            if fine:
                i = radius * .78
                for z, turn in ((1.5, 1), (-1.5, -1)):
                    ring = [(x + radius * p[0], y + radius * p[1], z), (x + radius * q[0], y + radius * q[1], z),
                            (x + i * q[0], y + i * q[1], z), (x + i * p[0], y + i * p[1], z)]
                    m.quad(*ring[::turn], 'concrete')
                m.quad((x + i * q[0], y + i * q[1], 1.5), (x + i * q[0], y + i * q[1], -1.5),
                       (x + i * p[0], y + i * p[1], -1.5), (x + i * p[0], y + i * p[1], 1.5), 'rubber')
        if not fine:
            for z, turn in ((1.5, 1), (-1.5, -1)):
                m.polygon([(x + radius * math.cos(2 * math.pi * k / sides * turn), y + radius * math.sin(2 * math.pi * k / sides * turn), z)
                           for k in range(sides)], m.inner_uvs('rubber', sides))
    if fine:
        for x in (-1.36, 1.36):
            m.box((x - .06, 0, -.9), (x + .06, .22, .9), 'timber')


def cable_drum(m, r, rng, fine):
    """A wooden drum that lies on its flange."""
    sides = 14 if fine else 8
    m.cylinder(0, 0, 0, .1, .8, .8, 'timber', sides, 'timber')
    m.cylinder(0, 0, .1, .9, .55 if fine else .6, .55 if fine else .6, 'rubber', sides)
    m.cylinder(0, 0, .9, 1, .8, .8, 'timber', sides, 'timber')
    if fine:
        for y in (.25, .45, .65):
            details.ring(m, 0, 0, y, y + .12, .6, 'rubber', sides)
        m.cylinder(0, 0, 1, 1.02, .12, .12, 'metal', 8, 'rubber')


def scrap(m, r, rng, fine):
    m.blob((0, .2, 0), (1.5, .55, 1.2), 'rubble', 10 if fine else 7, 5 if fine else 4, rng, .3)
    for _ in range(12 if fine else 3):
        half = rng.uniform(.08, .5, 3)
        a, far = rng.uniform(0, 2 * math.pi), rng.uniform(0, 1)
        m.turned_box((far * 1.3 * math.cos(a), .35 + .35 * (1 - far), far * math.sin(a)), half, rng.uniform(0, 3),
                     ('metal_rust', 'metal', 'paint_blue', 'roof_sheet_rust', 'timber')[rng.integers(5)], rng.uniform(-.5, .5))
    if fine:
        for _ in range(5):
            a = rng.uniform(0, 2 * math.pi)
            m.beam((0, .5, 0), (1.5 * math.cos(a), rng.uniform(.3, 1.3), 1.3 * math.sin(a)), .03, 'metal_rust')
        m.cylinder(.9, .8, 0, .2, .33, .33, 'rubber', 10, 'rubber')


def bus_stop(m, r, rng, fine):
    m.box((-2, 0, -.8), (2, .12, .8), 'concrete')
    m.quad((-1.9, .3, -.7), (1.9, .3, -.7), (1.9, 2.2, -.7), (-1.9, 2.2, -.7), 'greenhouse' if not fine else 'glass')
    m.quad((1.9, .3, -.72), (-1.9, .3, -.72), (-1.9, 2.2, -.72), (1.9, 2.2, -.72), 'greenhouse' if not fine else 'glass')
    m.box((-2.1, 2.3, -.9), (2.1, 2.4, .9), 'sheet_blue.plain', bottom=True)
    for x in (-1.9, 1.9):
        for z in (-.7, .65):
            m.beam((x, .1, z), (x, 2.3, z), .045, 'metal')
        if fine:
            for turn in (1, -1):
                a, b = ((x, .3, -.65), (x, .3, .1))[::turn]
                m.quad(a, b, (b[0], 2.1, b[2]), (a[0], 2.1, a[2]), 'glass' if x < 0 else 'sign_yellow')
    if fine:
        for x in (-.64, .64):
            m.beam((x, .1, -.71), (x, 2.3, -.71), .035, 'metal')
        m.box((-1.4, .5, -.6), (1.4, .56, -.2), 'timber', bottom=True)
        for x in (-1.2, 1.2):
            m.box((x - .05, .12, -.55), (x + .05, .5, -.25), 'metal')
        m.box((-1.2, 2.4, .84), (1.2, 2.68, .88), 'sign_blue')
        m.beam((2.3, 0, .7), (2.3, 2.6, .7), .035, 'metal')
        m.box((2.08, 2.15, .68), (2.52, 2.6, .72), 'sign_yellow')


def kiosk(m, r, rng, fine):
    w, d = 1.4, 1.1
    m.box((-w, 0, -d), (w, 2.4, d), 'sheet_blue.plain')
    m.box((-w - .3, 2.4, -d - .25), (w + .3, 2.62, d + .55), 'metal', bottom=True, top='roof_bitumen')
    face = details.Facade(m, (-w, d), (w, d))
    face.rect(.3, 2.5, 1, 2.1, .02, 'shopfront', (0, .16, 1, .88))
    if fine:
        face.block(.2, 2.6, .9, .98, 0, .35, 'timber')
        face.block(.25, 2.55, 2.12, 2.36, 0, .06, 'sign_green')
        for s in (.3, 1.03, 1.77, 2.5):
            face.block(s - .03, s + .03, .98, 2.12, .02, .06, 'metal', 'flr')
        for i in range(5):
            face.block(.4 + i * .42, .72 + i * .42, .98, 1.14, .05, .25, ('paint_red', 'paint_yellow', 'cloth_white', 'paint_blue', 'cloth_red')[i], 'flrt')
        side = details.Facade(m, (w, d), (w, -d))
        side.block(.9, 1.75, .05, 2.05, 0, .04, 'door_steel')
        details.roof_vent(m, .7, -.5, 2.6, .3, .12)


def transformer(m, r, rng, fine):
    m.box((-1.1, 0, -.9), (1.1, 2.1, .9), 'brick_yellow.plain')
    m.box((-1.25, 2.1, -1.05), (1.25, 2.28, 1.05), 'concrete', bottom=True)
    face = details.Facade(m, (-1.1, .9), (1.1, .9))
    face.rect(.35, 1.85, .1, 1.9, .02, 'door_steel')
    if fine:
        face.block(.25, .35, .1, 2, 0, .06, 'concrete')
        face.block(1.85, 1.95, .1, 2, 0, .06, 'concrete')
        face.block(.35, 1.85, 1.9, 2, 0, .06, 'concrete')
        face.block(.95, 1.25, 1.3, 1.6, .02, .04, 'sign_yellow')
        for sign in (1, -1):
            side = details.Facade(m, (1.1 * sign, .9 * sign), (1.1 * sign, -.9 * sign))
            side.block(.5, 1.3, 1.2, 1.7, 0, .05, 'grille')
        for x in (-.6, 0, .6):
            m.cylinder(x, -.4, 2.28, 2.6, .07, .05, 'lamp', 7, 'metal')


def carpet_rack(m, r, rng, fine):
    for x in (-1.3, 1.3):
        m.beam((x, 0, 0), (x, 1.7, 0), .05, 'metal_rust')
        if fine:
            m.beam((x, .05, -.5), (x, .05, .5), .04, 'metal_rust')
            m.beam((x, .5, 0), (x, .05, .45), .025, 'metal_rust')
    m.beam((-1.3, 1.65, 0), (1.3, 1.65, 0), .045, 'metal_rust')
    if fine:
        m.beam((-1.3, 1.1, 0), (1.3, 1.1, 0), .035, 'metal_rust')
    for z, sign in ((.06, 1), (-.06, -1)):
        a, b = ((-.7, .55 if sign > 0 else .85), (.55, .55 if sign > 0 else .85))[::sign]
        m.quad((a[0], a[1], z), (b[0], b[1], z), (b[0], 1.71, z), (a[0], 1.71, z), 'cloth_red')
        m.quad((b[0], b[1], z - .015 * sign), (a[0], a[1], z - .015 * sign), (a[0], 1.7, z - .015 * sign), (b[0], 1.7, z - .015 * sign), 'cloth_red')


def trough(m, r, rng, fine):
    m.box((-1.1, .12, -.35), (1.1, .6, .35), 'concrete', top='glass')
    for x in (-.8, .8):
        m.box((x - .12, 0, -.3), (x + .12, .12, .3), 'stone')
    if fine:
        for lo, hi in (((-1.14, .54, .3), (1.14, .66, .39)), ((-1.14, .54, -.39), (1.14, .66, -.3)),
                       ((-1.14, .54, -.3), (-1.04, .66, .3)), ((1.04, .54, -.3), (1.14, .66, .3))):
            m.box(lo, hi, 'concrete')
        m.cylinder(-1.35, 0, 0, 1.15, .09, .07, 'metal', 8, 'metal')
        m.beam((-1.35, 1, 0), (-.95, .92, 0), .035, 'metal')
        m.beam((-1.35, 1.12, 0), (-1.35, 1.3, -.45), .025, 'metal')


def cart(m, r, rng, fine):
    """A farm trailer with side boards."""
    m.box((-.95, .75, -1.7), (.95, .87, 1.7), 'timber', bottom=True)
    for lo, hi in (((-.95, .87, -1.7), (-.88, 1.3, 1.7)), ((.88, .87, -1.7), (.95, 1.3, 1.7)), ((-.88, .87, -1.7), (.88, 1.3, -1.63))):
        m.box(lo, hi, 'wood_red.plain')
    m.box((-.86, .87, -1.6), (.86, 1.15, .9), 'hay')
    m.beam((0, .7, 1.7), (0, .35, 3.1), .05, 'metal_rust')
    for x in (-1.02, 1.02):
        for z in (-.9, .9):
            sides = 10 if fine else 6
            for k in range(sides):
                p, q = 2 * math.pi * k / sides, 2 * math.pi * (k + 1) / sides
                y0, z0, y1, z1 = .4 + .4 * math.cos(p), z + .4 * math.sin(p), .4 + .4 * math.cos(q), z + .4 * math.sin(q)
                m.quad((x + .09, y0, z0), (x + .09, y1, z1), (x - .09, y1, z1), (x - .09, y0, z0), 'rubber')
            for side in (1, -1):
                m.polygon([(x + .09 * side, .4 + .4 * math.cos(2 * math.pi * k / sides * side), z + .4 * math.sin(2 * math.pi * k / sides * side))
                           for k in range(sides)], m.inner_uvs('paint_red' if fine else 'rubber', sides))
    if fine:
        for z in (-.9, .9):
            m.beam((-.95, .4, z), (.95, .4, z), .05, 'metal')
            for x in (-.6, .6):
                m.beam((x, .4, z), (x, .76, z), .05, 'metal_rust')
        for x in (-.97, .97):
            for z in (-1.5, 0, 1.5):
                m.beam((x, .8, z), (x, 1.34, z), .035, 'metal_rust')


def fruit(m, x, z, radius, fine):
    """A pumpkin: a flattened ball with a dent around its stem."""
    sides = 10 if fine else 5
    rings = ((0, .55), (.30, .98), (.62, 1.0), (.94, .72), (1.0, .28), (.90, 0)) if fine else ((0, .6), (.55, 1.0), (1.0, 0))
    for (low, inner), (high, outer) in zip(rings, rings[1:]):
        for k in range(sides):
            a, b = 2 * math.pi * k / sides, 2 * math.pi * (k + 1) / sides
            at = [(x + radius * r * math.sin(t), radius * 1.45 * h, z + radius * r * math.cos(t)) for t, h, r in
                  ((a, low, inner), (b, low, inner), (b, high, outer), (a, high, outer))]
            m.quad(*at, 'pumpkin')
    if fine:
        m.beam((x, radius * 1.25, z), (x + radius * .18, radius * 1.75, z + radius * .1), radius * .11, 'leaf_olive')


def pumpkins(m, r, rng, fine):
    for x, z, radius in ((-.95, -.6, .30), (.15, -.85, .24), (.9, -.25, .34), (-.45, .35, .26), (.45, .85, .29), (-1.0, .95, .20)):
        fruit(m, x, z, radius, fine)
        if not fine:
            continue
        for k in range(3):
            turn = rng.uniform(0, 2 * math.pi)
            lx, lz, size = x + .42 * math.cos(turn), z + .42 * math.sin(turn), rng.uniform(.13, .2)
            m.quad((lx - size, .12, lz + size), (lx + size, .17, lz + size), (lx + size, .24, lz - size), (lx - size, .15, lz - size), 'leaf_olive')


def log_pile(m, r, rng, fine):
    if not fine:
        m.box((-2.1, 0, -.95), (2.1, .55, .95), 'bark')
        m.box((-2.1, .55, -.6), (2.1, 1.35, .6), 'bark')
        return
    radius = .23
    for row in range(4):
        for k in range(4 - row):
            z, y = (k - (3 - row) / 2) * radius * 2.02, radius + row * radius * 1.75
            half = 2.05 + rng.uniform(-.12, .05)
            for side in range(8):
                a, b = 2 * math.pi * side / 8, 2 * math.pi * (side + 1) / 8
                m.quad((-half, y + radius * math.sin(b), z + radius * math.cos(b)), (-half, y + radius * math.sin(a), z + radius * math.cos(a)),
                       (half, y + radius * math.sin(a), z + radius * math.cos(a)), (half, y + radius * math.sin(b), z + radius * math.cos(b)), 'bark')
            m.box((half - .01, y - radius * .66, z - radius * .66), (half + .02, y + radius * .66, z + radius * .66), 'timber')
            m.box((-half - .02, y - radius * .66, z - radius * .66), (-half + .01, y + radius * .66, z + radius * .66), 'timber')
    for x in (-1.5, 1.5):
        for z in (-1.02, 1.02):
            m.beam((x, 0, z), (x, 1.1, z), .05, 'timber')


def field_camp(m, r, rng, fine):
    # A ridge tent with a place for a fire in front of it.
    for side in (-1, 1):
        front, back = (side * 1.35, .02, 1.0), (side * 1.35, .02, -1.9)
        ridge_front, ridge_back = (0, 1.75, 1.0), (0, 1.75, -1.9)
        for turned in (False, True):
            corners = (front, back, ridge_back, ridge_front) if side > 0 else (back, front, ridge_front, ridge_back)
            m.quad(*(corners if not turned else corners[::-1]), 'canvas')
    m.polygon(((-1.35, .02, -1.9), (0, 1.75, -1.9), (1.35, .02, -1.9)), triangle('canvas'))
    m.box((1.75, 0, -1.2), (2.45, .5, -.3), 'timber')
    if not fine:
        return
    m.box((1.85, .5, -1.05), (2.35, .85, -.5), 'paint_green')
    m.box((-2.35, 0, -.9), (-1.75, .42, -.2), 'timber')
    m.box((-1.0, 0, -1.7), (1.0, .06, .8), 'cloth_blue')
    m.beam((0, 0, 1.02), (0, 1.8, 1.02), .035, 'timber')
    for k in range(9):
        turn = 2 * math.pi * k / 9
        x, z = .2 + .5 * math.cos(turn), 2.35 + .5 * math.sin(turn)
        m.box((x - .1, 0, z - .1), (x + .1, .16, z + .1), 'stone')
    m.box((-.12, .0, 2.03), (.52, .04, 2.67), 'paint_burnt')
    for turn in (.3, 1.4, 2.5):
        m.beam((.2 - .36 * math.cos(turn), .05, 2.35 - .36 * math.sin(turn)), (.2 + .3 * math.cos(turn), .22, 2.35 + .3 * math.sin(turn)), .05, 'firewood')
    m.box((-1.1, .22, 2.9), (.9, .42, 3.15), 'bark')


def rail_track(m, r, rng, fine):
    """12 m of one railway track. The bed reaches below the ground, so that pieces follow a slope without gaps."""
    half, low, top = 6, -.6, .3
    for x, y0, x1, y1 in ((-2.3, low, -1.6, top), (-1.6, top, 1.6, top), (1.6, top, 2.3, low)):
        for i in range(4):
            z0, z1 = -half + i * 3, -half + (i + 1) * 3
            m.quad((x, y0, z1), (x1, y1, z1), (x1, y1, z0), (x, y0, z0), 'roof_gravel')
    if fine:
        for i in range(18):
            z = -half + (i + .5) * 2 * half / 18
            m.box((-1.3, top, z - .13), (1.3, top + .05, z + .13), 'concrete')
    for x in (-.75, .75):
        m.box((x - .05, top, -half), (x + .05, top + .2, half), 'metal_rust', top='metal')


def triangle(cell):
    u0, v0, u1, v1 = uv_rect(cell)
    return ((u0, v1), ((u0 + u1) / 2, v0), (u1, v1))


BUILDERS = {f.__name__: f for f in (woodpile, swing, slide, sandbox, bench, dumpster, bins, well, greenhouse, antenna, laundry, lean_to,
                                   vegetable_bed, dog_house, coop, barrels, pallets, pipes, rail_track, cable_drum, scrap, bus_stop, kiosk,
                                   transformer, carpet_rack, trough, cart, pumpkins, log_pile, field_camp)}
