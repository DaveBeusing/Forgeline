"""Grow trees, shrubs, dead wood and stumps from short recipes.

A plant is a function of its recipe, its seed and the detail level. Units are metres, +Y is up. Every level uses a part
of the same leaf clusters and makes them larger, so all levels have the same outline.
"""
import math
import numpy as np
from atlas import uv_rect

LEVELS = 3           # the card with pictures is a fourth level
# Share of the leaf clusters that stays at each level.
KEEP = (1, .32, .11)


class Mesh:
    def __init__(self):
        self.positions, self.normals, self.uvs, self.indices = [], [], [], []

    def polygon(self, points, uvs, normals=None):
        points = np.asarray(points, float)
        if normals is None:
            normal = np.cross(points[1] - points[0], points[2] - points[0])
            normals = [normal / max(np.linalg.norm(normal), 1e-9)] * len(points)
        first = len(self.positions)
        self.positions.extend(points)
        self.normals.extend(np.asarray(normals, float))
        self.uvs.extend(uvs)
        for i in range(1, len(points) - 1):
            self.indices.extend((first, first + i, first + i + 1))

    def card(self, points, cell, normals, flip=False):
        u0, v0, u1, v1 = uv_rect(cell)
        if flip:
            u0, u1 = u1, u0
        self.polygon(points, ((u0, v1), (u1, v1), (u1, v0), (u0, v0)), normals)

    def tube(self, points, radii, cell, sides, cap=None):
        """A bent, tapering branch. The bark repeats on every piece."""
        u0, v0, u1, v1 = uv_rect(cell)
        points = np.asarray(points, float)
        rings = []
        for i, (point, radius) in enumerate(zip(points, radii)):
            along = unit(points[min(i + 1, len(points) - 1)] - points[max(i - 1, 0)])
            side, other = frame(along)
            angles = np.arange(sides + 1) * math.tau / sides
            outwards = np.cos(angles)[:, None] * side + np.sin(angles)[:, None] * other
            rings.append((point + outwards * radius, outwards))
        for (lower, a), (upper, b) in zip(rings, rings[1:]):
            for k in range(sides):
                left, right = u0 + (u1 - u0) * k / sides, u0 + (u1 - u0) * (k + 1) / sides
                self.polygon((lower[k], lower[k + 1], upper[k + 1], upper[k]), ((left, v1), (right, v1), (right, v0), (left, v0)),
                             (a[k], a[k + 1], b[k + 1], b[k]))
        if cap:
            u0, v0, u1, v1 = uv_rect(cap)
            ring = rings[-1][0][:-1]
            angles = np.arange(sides) * math.tau / sides
            self.polygon(ring, [((u0 + u1) / 2 + (u1 - u0) / 2 * math.cos(a), (v0 + v1) / 2 + (v1 - v0) / 2 * math.sin(a)) for a in angles],
                         [unit(points[-1] - points[-2])] * sides)


def unit(v):
    return v / max(np.linalg.norm(v), 1e-9)


def frame(axis):
    """Two directions at a right angle to the axis. Together they turn counter-clockwise around it."""
    side = unit(np.cross((0, 0, 1) if abs(axis[2]) < .9 else (1, 0, 0), axis))
    return side, np.cross(axis, side)


def bent(start, end, sag, pieces, rng, wobble=.06):
    start, end = np.asarray(start, float), np.asarray(end, float)
    length = np.linalg.norm(end - start)
    t = np.linspace(0, 1, pieces + 1)[:, None]
    points = start + (end - start) * t
    points[:, 1] += (sag * length * np.sin(t * math.pi))[:, 0]
    points[1:-1] += rng.normal(0, wobble * length / pieces, (pieces - 1, 3))
    return points


def grow_crown(mesh, r, rng, level):
    """Trunk, main branches and lobes of leaf clusters around the ends of the branches."""
    height, spread, bark = r['height'], r['spread'] / 2, r['bark']
    bottom = r['crown'] * height
    middle, half = (bottom + height) / 2, (height - bottom) / 2
    stems = r.get('stems', 1)
    lobes = []
    count = r['lobes']
    for i in range(count):
        # A spiral spreads the lobes evenly over the crown. The first ones are at its foot.
        y = -1 + 2 * (i + .5) / count
        angle = i * 2.39996 + rng.uniform(-.35, .35)
        ring = math.sqrt(max(0, 1 - abs(y) ** r.get('dome', 2.2)))
        size = r['lobe'] * rng.uniform(.85, 1.15)
        reach = max(0, ring * spread - size * .55)
        lobes.append((np.array((reach * math.cos(angle), middle + y * max(.1, half - size * .62), reach * math.sin(angle))), size))
    lobes.append((np.array((0, middle + half * .25, 0)), min(spread * .7, r['lobe'] * 1.25)))

    sides = (8, 5, 3)[level]
    trunk = r['trunk']
    lean = rng.normal(0, .02 * height, 2)
    top = np.array((lean[0], bottom + (height - bottom) * .62, lean[1]))
    if stems == 1:
        path = bent((0, 0, 0), top, 0, (6, 3, 1)[level], rng, .05)
        path[0] = (0, -.25, 0)
        radii = [trunk * (1 - .78 * t) * (1.5 if t == 0 and level < 2 else 1) for t in np.linspace(0, 1, len(path))]
        mesh.tube(path, radii, bark, sides)
    for i, (centre, _) in enumerate(lobes[:-1] if level < 2 else ()):
        if level == 1 and i % 2:
            continue
        if stems == 1:
            share = np.clip((centre[1] - bottom * .8) / max(.1, top[1] - bottom * .8) * .75 - .1, .02, .9)
            base = np.array((lean[0], 0, lean[1])) * share + (0, bottom * .75 + (top[1] - bottom * .75) * share, 0)
            start, thick = base, trunk * .42 * (1 - .5 * share)
        else:
            angle = math.tau * i / count
            start, thick = np.array((.12 * math.cos(angle), -.1, .12 * math.sin(angle))), trunk
        mesh.tube(bent(start, centre, .06, 4 if level == 0 else 2, rng, .12), np.linspace(thick, thick * .3, 5 if level == 0 else 3), bark, (5, 3)[level])
        if level == 0:
            for _ in range(2):
                tip = centre + rng.normal(0, r['lobe'] * .5, 3)
                mesh.tube(bent(centre, tip, 0, 2, rng), (thick * .3, thick * .2, .01), bark, 3)

    # The clusters of all lobes are drawn first and used in the same order at every level.
    draw = np.random.default_rng(r['seed'] + 7919)
    clusters = []
    weights = np.array([size ** 2 for _, size in lobes])
    shares = np.maximum(1, np.round(r['clusters'] * weights / weights.sum())).astype(int)
    for (centre, size), amount in zip(lobes, shares):
        for _ in range(amount):
            direction = unit(draw.normal(0, 1, 3) + (0, .35, 0))
            point = centre + direction * size * draw.uniform(.62, 1) * (1, r.get('flat', .85), 1)
            clusters.append((point, centre, direction, draw.normal(0, 1, 3), draw.uniform(.8, 1.2), draw.uniform()))
    order = draw.permutation(len(clusters))
    keep = max(6, round(len(clusters) * KEEP[level]))
    scale = min(r['cluster'] * (len(clusters) / keep) ** r.get('growth', .46), r['lobe'] * 1.7)
    heart = np.array((0, middle - half * .35, 0))
    for index in order[:keep]:
        point, centre, direction, turn, size, flip = clusters[index]
        facing = unit(direction + turn * .42)
        side, up = frame(facing)
        spin = flip * math.tau
        side, up = side * math.cos(spin) + up * math.sin(spin), up * math.cos(spin) - side * math.sin(spin)
        droop = np.array((0, -r.get('droop', .1) * scale, 0))
        w = scale * size / 2
        # Larger clusters move inwards, so the crown does not grow.
        point = point - direction * (scale - r['cluster']) * .2 + droop
        corners = [point - side * w - up * w, point + side * w - up * w, point + side * w + up * w, point - side * w + up * w]
        # Leaves are lit like the round crown, not like the flat cluster.
        normals = [unit(unit(c - centre) * .55 + unit(c - heart) * .75) for c in corners]
        mesh.card(corners, r['leaf'], normals)


def grow_spruce(mesh, r, rng, level):
    """A straight trunk with flat, drooping branches in a spiral."""
    height, spread = r['height'], r['spread'] / 2
    foot = r['crown'] * height
    mesh.tube(((0, -.2, 0), (0, foot + .3, 0), (0, height * .97, 0)), (r['trunk'] * 1.25, r['trunk'] * .85, .02), r['bark'], (8, 5, 3)[level])
    draw = np.random.default_rng(r['seed'] + 7919)
    branches = r['clusters']
    sample = [draw.uniform(size=5) for _ in range(branches)]
    step = (1, 3, 9)[level]
    wide = (1, 1.75, 3.1)[level]
    for i in range(0, branches, step):
        a, b, c, d, e = sample[i]
        t = ((i + .5) / branches) ** .82
        y = foot + (height - foot) * t * .985
        reach = spread * ((1 - t) ** .85 * .97 + .05) * (.78 + .3 * a)
        angle = i * 2.39996 + (b - .5) * .5
        out = np.array((math.cos(angle), 0, math.sin(angle)))
        across = np.array((-out[2], 0, out[0]))
        slope = -.30 - .25 * (1 - t) + .8 * max(0, t - .72) * 2 + (c - .5) * .16
        start = np.array((0, y + .1, 0)) + out * .04
        width = max(.3, reach * .36 * wide ** .85)
        tip = start + (out * math.cos(slope) + np.array((0, math.sin(slope), 0))) * reach
        tilt = np.array((0, (d - .5) * .7 * width, 0))
        lift = np.array((0, .10 * reach, 0))
        middle = (start + tip) / 2 + lift
        corners = [start - across * width - tilt, start + across * width + tilt, tip + across * width + tilt, tip - across * width - tilt]
        up = np.array((0, 1.0, 0))
        normals = [unit(out * .25 + up * .5), unit(out * .25 + up * .5), unit(out * 1.0 + up * .55), unit(out * 1.0 + up * .55)]
        normals = [unit(n + sign * across * .35) for n, sign in zip(normals, (-1, 1, 1, -1))]
        mesh.card(corners, r['leaf'], normals, e > .5)
        if level == 0 and reach > .5:
            # Hanging twigs give the branch a body when it is seen from the side.
            hang = np.array((0, -width * 1.1, 0))
            mesh.card([start + lift * .5 + hang, tip + hang * .4, tip + lift * .2, start + lift], r['leaf'], [unit(out * .8 + across * .6 + up * .2)] * 4, e > .5)
    # The tip.
    for turn in (0, math.pi / 2):
        side = np.array((math.cos(turn), 0, math.sin(turn))) * spread * .16
        base, end = np.array((0, height * .88, 0)), np.array((0, height, 0))
        mesh.card([base - side, base + side, end + side, end - side], r['leaf'], [unit(np.array((0, 1.0, 0)) + side)] * 4)


def grow_dead(mesh, r, rng, level):
    height, bark = r['height'], r['bark']

    def branch(start, direction, length, radius, depth):
        end = start + direction * length
        pieces = (4, 2, 1)[level]
        path = bent(start, end, 0, pieces, rng, .16)
        mesh.tube(path, np.linspace(radius, radius * .45 if depth < 3 else .008, pieces + 1), bark, max(3, (7, 4, 3)[level] - depth))
        # Every level draws the same numbers, so the outline stays the same.
        plan = [(rng.uniform(.35, 1), rng.normal(0, .75, 3), rng.uniform(.45, .7)) for _ in range(4 if depth else 6)]
        if depth >= 2:
            return
        for share, turn, shorter in plan:
            index = min(int(share * pieces), pieces - 1)
            point = path[index] + (path[index + 1] - path[index]) * (share * pieces - index)
            branch(point, unit(direction * .6 + turn + (0, .22, 0)), length * shorter, radius * (1 - .5 * share) * .5, depth + 1)
    branch(np.array((0, -.2, 0.0)), unit(np.array((r.get('lean', .04), 1, .02))), height * .58, r['trunk'], 0)


def grow_palm(mesh, r, rng, level):
    """A slender trunk that leans a little, and a crown of long leaves that bend under their weight."""
    height, reach = r['height'], r['spread'] / 2
    lean = np.array((r['lean'], 0, r['lean'] * .4))
    count = (9, 4, 2)[level]
    t = np.linspace(0, 1, count + 1)
    path = np.stack([lean[0] * t ** 1.6, height * t, lean[2] * t ** 1.6], 1)
    path[0, 1] = -.25
    mesh.tube(path, r['trunk'] * (1.35 - .55 * np.minimum(1, t * 5)) * (1 - .1 * t), r['bark'], (9, 6, 4)[level])
    top = path[-1]
    draw = np.random.default_rng(r['seed'] + 7919)
    fronds = r['fronds']
    sample = [draw.uniform(size=5) for _ in range(fronds)]
    step, wide, pieces = ((1, 1, 4), (2, 1.5, 2), (5, 2.6, 2))[level]
    for i in range(0, fronds, step):
        a, b, c, d, e = sample[i]
        old = i / fronds
        angle = i * 2.39996 + (a - .5) * .4
        out = np.array((math.cos(angle), 0, math.sin(angle)))
        across = np.array((-out[2], 0, out[0]))
        rise = 1.15 - 1.75 * old + (b - .5) * .25
        length, width = reach * (.92 + .2 * c), reach * .19 * wide
        points, slope, at = [], rise, top + (0, .05, 0)
        for k in range(pieces + 1):
            points.append(at)
            at = at + (out * math.cos(slope) + np.array((0, math.sin(slope), 0))) * length / pieces
            slope -= (1.5 - .35 * old + .3 * d) / pieces
        u0, v0, u1, v1 = uv_rect(r['leaf'])
        twist = across + np.array((0, (e - .5) * .5, 0))
        for k in range(pieces):
            p, q = points[k], points[k + 1]
            low, high = v1 + (v0 - v1) * k / pieces, v1 + (v0 - v1) * (k + 1) / pieces
            # The two halves of a leaf hang like a roof.
            for sign in (-1, 1) if level == 0 else (0,):
                normal = unit(np.array((0, .8, 0)) + out * .45 + across * sign * .35)
                if sign == 0:
                    mesh.polygon((p - twist * width, p + twist * width, q + twist * width, q - twist * width),
                                 ((u0, low), (u1, low), (u1, high), (u0, high)), [normal] * 4)
                    continue
                drop = np.array((0, -.28 * width, 0))
                centre, edge = (u0 + u1) / 2, u1 if sign > 0 else u0
                corners = [p, p + twist * width * sign + drop, q + twist * width * sign + drop, q]
                texture = [(centre, low), (edge, low), (edge, high), (centre, high)]
                if sign < 0:
                    corners, texture = corners[::-1], texture[::-1]
                mesh.polygon(corners, texture, [normal] * 4)
    if level < 2:
        for i in range(r['dates']):
            angle = math.tau * i / r['dates'] + .4
            out = np.array((math.cos(angle), 0, math.sin(angle)))
            start = top + (0, -.1, 0)
            mesh.tube((start, start + out * .45 + (0, -.25, 0), start + out * .6 + (0, -1.0, 0)), (.05, .2, .08), 'dates', (6, 4)[level])


def grow_stump(mesh, r, rng, level):
    sides = (12, 8, 5)[level]
    radius, height = r['trunk'], r['height']
    mesh.tube(((0, -.15, 0), (0, height * .35, 0), (.01, height, 0)), (radius * 1.45, radius * 1.05, radius), r['bark'], sides, 'wood_cut')
    for i in range(r['roots']):
        angle = math.tau * i / r['roots'] + rng.uniform(-.3, .3)
        reach = radius * rng.uniform(1.9, 2.8)
        out = np.array((math.cos(angle), 0, math.sin(angle)))
        if level < 2:
            mesh.tube((out * radius * .6 + (0, height * .32, 0), out * reach * .7 + (0, .06, 0), out * reach + (0, -.06, 0)),
                      (radius * .34, radius * .2, .03), r['bark'], (5, 4)[level])


FORMS = {'crown': grow_crown, 'spruce': grow_spruce, 'dead': grow_dead, 'stump': grow_stump, 'palm': grow_palm}


def build(recipe, level):
    mesh = Mesh()
    FORMS[recipe['form']](mesh, recipe, np.random.default_rng(recipe['seed']), level)
    return mesh
