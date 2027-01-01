"""Works, harbours and reservoirs: a blast furnace, a gas holder, a gantry crane over its containers, a stack of containers and a weir.

All forms are built from common main dimensions of such plants. No photo, scan, drawing of a maker or other model is used.
The long side of every model runs along x."""
import math
import numpy as np

RUST, STEEL, DARK, SHEET = 'metal_rust', 'metal', 'steel_green', 'sheet_grey.plain'
BOXES = ('container_rib', 'paint_blue', 'container_rib', 'paint_green', 'sheet_grey.plain', 'sheet_blue.plain', 'paint_red', 'sheet_rust.plain')


def frame(m, x0, x1, z0, z1, y0, y1, thick, cell, rows, braces=True):
    """Four posts with a ring of beams on every level and a brace in every field."""
    posts = [(x0, z1), (x1, z1), (x1, z0), (x0, z0)]
    for x, z in posts:
        m.beam((x, y0, z), (x, y1, z), thick, cell)
    for row in range(1, rows + 1):
        low, high = y0 + (y1 - y0) * (row - 1) / rows, y0 + (y1 - y0) * row / rows
        for (ax, az), (bx, bz) in zip(posts, posts[1:] + posts[:1]):
            m.beam((ax, high, az), (bx, high, bz), thick * .8, cell)
            if braces:
                m.beam((ax, low, az), (bx, high, bz), thick * .5, cell)


def dome(m, x, z, y, radius, height, cell, sides, rings=3):
    for k in range(rings):
        a, b = math.pi / 2 * k / rings, math.pi / 2 * (k + 1) / rings
        m.cylinder(x, z, y + height * math.sin(a), y + height * math.sin(b), radius * math.cos(a), max(.02, radius * math.cos(b)), cell, sides)


def railing(m, points, y, cell='paint_yellow'):
    for a, b in zip(points, points[1:]):
        m.beam((a[0], y + 1.1, a[1]), (b[0], y + 1.1, b[1]), .06, cell)
        m.beam((a[0], y, a[1]), (a[0], y + 1.1, a[1]), .05, cell)


def blast_furnace(m, r, rng, fine):
    """The furnace in its frame, three hot stoves, the skip bridge, the pipe to the dust catcher and the casting house."""
    w, d = r['width'] / 2, r['depth'] / 2
    sides = (8, 14, 20)[fine]
    m.part = 'floors'
    m.box((-w, 0, -d), (w, .5, d), 'concrete', tile=8 if fine else 20)
    # The casting house stands around the foot of the furnace.
    cx, cz = 2., -2.
    m.part = 'walls'
    m.box((cx - 15, .5, cz - 13), (cx + 15, 14, cz + 13), 'sheet_rust.plain', top='roof_sheet_rust', tile=5 if fine else 13)
    m.part = 'roof'
    for sign in (1, -1):
        low = [(cx - 15.5, 14, cz + 13.5 * sign), (cx + 15.5, 14, cz + 13.5 * sign), (cx + 15.5, 18.5, cz), (cx - 15.5, 18.5, cz)]
        m.sheet(*(low if sign > 0 else [low[1], low[0], low[3], low[2]]), 'roof_sheet_rust', 5 if fine else 14)
    m.part = 'walls'
    for x, sign in ((cx + 15.5, 1), (cx - 15.5, -1)):
        m.triangle((x, 14, cz + 13.5 * sign), (x, 14, cz - 13.5 * sign), (x, 18.5, cz), 'sheet_rust.plain', 1)
    # Hearth, belly and shaft.
    for y0, y1, r0, r1, cell, rows in ((14, 24, 6.2, 7.6, RUST, 2), (24, 28, 7.6, 7.6, 'brick_bare', 1), (28, 52, 7.6, 4.8, RUST, 4), (52, 57, 4.8, 3.4, 'sheet_rust.plain', 1), (57, 62, 3.4, 3.4, RUST, 1)):
        m.cylinder(cx, cz, y0, y1, r0, r1, cell, sides, RUST, storeys=rows if fine else 1)
    # Platforms and the frame that carries the top.
    m.part = 'fittings'
    frame(m, cx - 9.5, cx + 9.5, cz - 9.5, cz + 9.5, 14, 66, .62 if fine else .8, RUST, 5 if fine else 3, fine > 0)
    if fine:
        m.part = 'floors'
        for y in (28.5, 39, 50, 61) if fine == 2 else (28.5, 50):
            for lo, hi in (((-10.5, -10.5), (10.5, -8)), ((-10.5, 8), (10.5, 10.5)), ((-10.5, -8), (-8, 8)), ((8, -8), (10.5, 8))):
                m.box((cx + lo[0], y, cz + lo[1]), (cx + hi[0], y + .3, cz + hi[1]), STEEL, bottom=True)
            if fine == 2:
                m.part = 'fittings'
                ring = [(cx + u, cz + v) for u, v in ((-10.4, 10.4), (0, 10.4), (10.4, 10.4), (10.4, 0), (10.4, -10.4), (0, -10.4), (-10.4, -10.4), (-10.4, 0), (-10.4, 10.4))]
                railing(m, ring, y + .3)
                m.part = 'floors'
    # The wheel house on top, with the bleeder pipes.
    m.part = 'roof'
    m.box((cx - 5, 66, cz - 4), (cx + 5, 71, cz + 4), 'sheet_grey.window' if fine else SHEET, top='roof_sheet_rust', bottom=True)
    m.part = 'fittings'
    for side in (-1, 1):
        m.cylinder(cx + side * 3.4, cz + 6.2, 57, r['height'] - 1.5, .8, .8, RUST, max(6, sides // 2), storeys=2)
        m.cylinder(cx + side * 3.4, cz + 6.2, r['height'] - 1.5, r['height'], 1.2, 1.2, STEEL, max(6, sides // 2), 'rubber')
    # The gas leaves over a thick pipe that falls into the dust catcher.
    path = [(cx, 60, cz + 2), (cx + 6, 66, cz + 8), (w - 11, 58, d - 8.5), (w - 11, 38, d - 8.5)]
    for a, b in zip(path, path[1:]):
        m.beam(a, b, 1.25, 'sheet_rust.plain')
    px, pz = w - 11, d - 8.5
    m.cylinder(px, pz, 14, 20, 1.2, 5.4, RUST, sides)
    m.cylinder(px, pz, 20, 34, 5.4, 5.4, 'sheet_rust.plain', sides, storeys=3 if fine else 1)
    m.cylinder(px, pz, 34, 39, 5.4, 1.4, RUST, sides)
    for u in (-1, 1):
        for v in (-1, 1):
            m.beam((px + u * 4.4, .5, pz + v * 4.4), (px + u * 4.4, 22, pz + v * 4.4), .45, RUST)
    # Three stoves heat the wind.
    m.part = 'walls'
    for k in range(3):
        x = -w + 7 + k * 11.5
        z = d - 7.5
        m.cylinder(x, z, .5, 36, 4.3, 4.3, 'sheet_rust.plain' if k % 2 else SHEET, sides, storeys=6 if fine else 2)
        m.part = 'roof'
        dome(m, x, z, 36, 4.7, 4.4, RUST, sides, 4 if fine == 2 else 2)
        m.part = 'walls'
        if fine:
            m.part = 'fittings'
            for y in (12, 24, 35.4):
                m.cylinder(x, z, y, y + .6, 4.5, 4.5, STEEL, sides)
            m.part = 'walls'
    m.part = 'fittings'
    m.beam((-w + 3, 9, d - 13), (cx - 4, 21, cz + 6), 1.1, RUST)
    m.beam((-w + 3, 9, d - 13), (-w + 31, 9, d - 13), 1.1, RUST)
    # Skips carry ore and coke up an inclined bridge.
    foot, head = (-w + 2.5, .5, -d + 6), (cx - 2, 68, cz)
    for z in (-1.9, 1.9):
        m.beam((foot[0], foot[1], foot[2] + z), (head[0], head[1], head[2] + z), .45, RUST)
        m.beam((foot[0], foot[1] + 3.4, foot[2] + z), (head[0], head[1] + 1.4, head[2] + z), .35, RUST)
    steps = (4, 12, 24)[fine]
    for k in range(steps + 1):
        t = k / steps
        x, y, z = (a + (b - a) * t for a, b in zip(foot, head))
        m.beam((x, y, z - 1.9), (x, y, z + 1.9), .28, RUST)
        if fine:
            for side in (-1.9, 1.9):
                m.beam((x, y, z + side), (x, y + 3.4 - 2 * t, z + side), .22, RUST)
    for t in (.36, .68):
        x, y, z = (a + (b - a) * t for a, b in zip(foot, head))
        for side in (-3, 3):
            m.beam((x, .5, z + side), (x, y, z + side * .5), .5, RUST)
    m.part = 'walls'
    m.box((-w + .3, .5, -d + .3), (-w + 9, 9, -d + 11.5), 'sheet_grey.window', top='roof_sheet', tile=4 if fine else 9)
    # A chimney for the stoves.
    m.cylinder(w - 5, -d + 6, .5, 62, 2.6, 1.7, 'brick_bare', sides, 'rubber', storeys=10 if fine else 3)


def gas_holder(m, r, rng, fine):
    """A disc holder: a drum of sheets between steel posts with two galleries and a flat dome."""
    radius, top = r['width'] / 2 - 1.1, r['height']
    sides = (16, 24, 32)[fine]
    eaves = top - 5.2
    m.part = 'walls'
    m.cylinder(0, 0, 0, eaves, radius, radius, 'sheet_rust.plain', sides, storeys=8 if fine else 3)
    m.part = 'roof'
    m.cylinder(0, 0, eaves, top - 2.4, radius, radius * .55, 'roof_sheet_rust', sides)
    m.cylinder(0, 0, top - 2.4, top - 1.6, radius * .55, 2.6, 'roof_sheet_rust', sides)
    m.cylinder(0, 0, top - 1.6, top, 2.6, 2.6, SHEET, max(8, sides // 3), 'roof_sheet')
    m.part = 'fittings'
    for k in range(sides if fine else 8):
        a = 2 * math.pi * k / (sides if fine else 8)
        x, z = (radius + .3) * math.sin(a), (radius + .3) * math.cos(a)
        m.beam((x, 0, z), (x, eaves, z), .3, RUST)
    for y in (eaves * .34, eaves * .67, eaves - .4) if fine else (eaves * .5,):
        m.part = 'floors'
        m.cylinder(0, 0, y, y + .3, radius + 1.1, radius + 1.1, STEEL, sides, STEEL)
        m.part = 'fittings'
        if fine == 2:
            ring = [((radius + 1) * math.sin(2 * math.pi * k / sides), (radius + 1) * math.cos(2 * math.pi * k / sides)) for k in range(sides + 1)]
            railing(m, ring, y + .3, STEEL)
    if fine:
        # The lift runs in a shaft on the outside.
        m.box((-1.5, 0, radius - .6), (1.5, eaves + 2, radius + 1.05), 'sheet_grey.plain', top='roof_sheet', tile=6)


def containers(m, x0, z0, bays, rows, heights, rng, fine):
    """Boxes of 12.2 m in rows. A far form joins the boxes of a pile."""
    for bay in range(bays):
        for row in range(rows):
            high = heights[(bay * 5 + row * 3) % len(heights)]
            x, z = x0 + bay * 12.8, z0 + row * 2.9
            colours = [BOXES[int(rng.integers(len(BOXES)))] for _ in range(high)]
            if not fine:
                m.box((x, 0, z), (x + 12.2, high * 2.6, z + 2.44), colours[0], tile=6.1)
                continue
            for level, cell in enumerate(colours):
                y = level * 2.6
                m.box((x, y + .04, z), (x + 12.2, y + 2.58, z + 2.44), cell, tile=3.05 if fine == 2 else 6.1)
                if fine == 2:
                    for u in (.02, 11.98):
                        for v in (.04, 2.26):
                            m.beam((x + u + .1, y, z + v + .07), (x + u + .1, y + 2.59, z + v + .07), .08, STEEL)


def container_stack(m, r, rng, fine):
    m.part = 'walls'
    containers(m, -r['width'] / 2, -r['depth'] / 2, 3, 5, (4, 3, 4, 2, 3, 4, 1), np.random.default_rng(r['seed']), fine)


def container_crane(m, r, rng, fine):
    """A gantry crane that rolls over its rows of containers, with the cabin below the trolley."""
    w, d, top = r['width'] / 2, r['depth'] / 2, r['height']
    m.part = 'walls'
    containers(m, -19, -d + .8, 3, 7, (3, 4, 2, 4, 3), np.random.default_rng(r['seed']), fine)
    m.part = 'fittings'
    yellow, thick = 'paint_yellow', .75
    beam = top - 3.2
    for side in (-1, 1):
        x = side * (w - 1.2)
        for z in (-d + 1.2, d - 1.2):
            m.beam((x, 1.4, z), (x - side * .8, beam, z * .62), thick, yellow)
        m.beam((x, 1.6, -d + 1), (x, 1.6, d - 1), .8, yellow)
        m.beam((x - side * .8, beam, -d * .62), (x - side * .8, beam, d * .62), .7, yellow)
        if fine:
            m.beam((x - side * .4, beam * .55, -d * .78), (x - side * .4, beam * .55, d * .78), .4, yellow)
        for z in (-d + 2, d - 2):
            m.box((x - .55, 0, z - 1.6), (x + .55, 1.1, z + 1.6), 'rubber')
    for z in (-3.4, 3.4):
        m.box((-w, beam, z - .7), (w, beam + 2, z + .7), yellow, bottom=True, tile=5 if fine else 20)
        if fine == 2:
            railing(m, [(-w + .2 + (2 * w - .4) * k / 12, z + math.copysign(.6, z)) for k in range(13)], beam + 2, STEEL)
    # Trolley, cabin and spreader.
    x = -w * .28
    m.box((x - 3, beam + 2, -4.2), (x + 3, top, 4.2), 'sheet_grey.plain', top='roof_sheet', bottom=True, tile=3 if fine else 8)
    m.box((x + 3.2, beam - 2.6, -1.3), (x + 5.6, beam, 1.3), 'glass_wall', top=yellow, bottom=True)
    m.box((x - 6, 14.2, -1.2), (x + 6, 14.7, 1.2), yellow, bottom=True)
    if fine:
        for u in (-2.2, 2.2):
            for v in (-.9, .9):
                m.beam((x + u, 14.7, v), (x + u, beam + 2, v), .07, 'rubber')


def weir(m, r, rng, fine):
    """A wall of concrete across a river with piers, three steel gates and a path on top."""
    w, d, top = r['width'] / 2, r['depth'] / 2, r['height']
    crest, sill = top - 1.2, top * .42
    m.part = 'walls'
    gates, pier = 3, 2.4
    span = (2 * w - 14 - (gates - 1) * pier) / gates
    for side in (-1, 1):
        x0, x1 = sorted((side * w, side * (w - 7)))
        m.box((x0, 0, -d), (x1, crest, d), 'concrete', tile=4 if fine else 12)
    m.part = 'floors'
    # The body below the gates falls away on the lower side.
    left, right = -w + 7, w - 7
    m.box((left, 0, -d + 1), (right, sill, 0), 'concrete', tile=4 if fine else 12)
    m.sheet((left, 0, d), (right, 0, d), (right, sill, 0), (left, sill, 0), 'concrete', 4 if fine else 12)
    for k in range(gates):
        x = left + k * (span + pier)
        m.part = 'walls'
        if k:
            m.box((x - pier, 0, -d), (x, crest, d), 'concrete', tile=4 if fine else 12)
        m.part = 'fittings'
        m.box((x, sill, -1.2), (x + span, crest - 1.6, -.7), DARK, tile=3 if fine else 8)
        if fine:
            for s in range(1, 5):
                m.box((x + span * s / 5 - .12, sill, -.7), (x + span * s / 5 + .12, crest - 1.6, -.35), DARK)
            for s in (.25, .75):
                m.beam((x + span * s, crest - 1.7, -.95), (x + span * s, crest + .2, -.95), .12, STEEL)
            m.box((x + span / 2 - 1, crest + .6, -2.1), (x + span / 2 + 1, top, -.4), SHEET, top='roof_sheet')
    m.part = 'floors'
    m.box((-w, crest, -2.6), (w, crest + .6, 1.6), 'concrete', bottom=True, tile=4.2 if fine else 14)
    m.part = 'fittings'
    for z in (-2.5, 1.5):
        if fine == 2:
            railing(m, [(-w + .1 + (2 * w - .2) * k / 20, z) for k in range(21)], crest + .1, STEEL)
    m.part = 'walls'
    # The house for the drives stands on one bank and sets the height.
    m.box((w - 6.5, crest, -d + .4), (w - .8, top + 2.4, -2.7), 'plaster_white.window', top='roof_sheet')


BUILDERS = {f.__name__: f for f in (blast_furnace, gas_holder, container_crane, container_stack, weir)}
