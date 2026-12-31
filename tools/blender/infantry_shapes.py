"""Geometry of the modular Directorate soldier: body, equipment and weapons.

Everything is built in metres in the frame of one figure: feet at y = 0, up +Y, looking along +Z, the left hand at +X.
The arms hang down; infantry_poses.py moves the figure into its bind pose. Only NumPy is needed.
"""
import math
import numpy as np

BONES = ('pelvis', 'spine', 'neck', 'head', 'upperarm_left', 'forearm_left', 'hand_left', 'upperarm_right', 'forearm_right', 'hand_right',
         'thigh_left', 'shin_left', 'foot_left', 'thigh_right', 'shin_right', 'foot_right', 'weapon', 'launcher')
PARENTS = dict(pelvis=None, spine='pelvis', neck='spine', head='neck', upperarm_left='spine', forearm_left='upperarm_left', hand_left='forearm_left',
               upperarm_right='spine', forearm_right='upperarm_right', hand_right='forearm_right', thigh_left='pelvis', shin_left='thigh_left',
               foot_left='shin_left', thigh_right='pelvis', shin_right='thigh_right', foot_right='shin_right', weapon='spine', launcher='spine')
# Joints of the modelled figure. The arms point down and a little outward.
UPPER_ARM, FOREARM, THIGH, SHIN = .29, .265, .44, .42
ARM = np.array((.26, -math.sqrt(1 - .26 ** 2), 0.))
JOINTS = dict(pelvis=(0, .96, 0), spine=(0, 1.08, 0), neck=(0, 1.475, -.012), head=(0, 1.55, .0), thigh_left=(.095, .94, 0), shin_left=(.095, .50, 0),
              foot_left=(.095, .08, 0), upperarm_left=(.19, 1.41, -.005), weapon=(0, 0, 0), launcher=(.03, 1.27, -.30))
JOINTS = {name: np.array(value, float) for name, value in JOINTS.items()}
JOINTS['forearm_left'] = JOINTS['upperarm_left'] + ARM * UPPER_ARM
JOINTS['hand_left'] = JOINTS['forearm_left'] + ARM * FOREARM
for _name in [name for name in JOINTS if name.endswith('_left')]: JOINTS[_name.replace('left', 'right')] = JOINTS[_name] * (-1, 1, 1)

# Pixel rectangles (x, y, width, height) of the 1024 pixel surface atlas. tools/blender/infantry_textures.py paints them.
ATLAS = 1024
CELLS = dict(torso=(0, 0, 384, 256), leg=(384, 0, 256, 384), arm=(640, 0, 192, 320), face=(832, 0, 192, 256), helmet=(0, 256, 384, 256),
             vest=(0, 512, 384, 256), pack=(384, 384, 256, 256), pouch=(640, 320, 128, 128), roll=(768, 320, 128, 128), team=(896, 256, 128, 192),
             glove=(640, 448, 128, 128), lens=(768, 448, 128, 64), strap=(768, 512, 128, 64), skin=(832, 256, 64, 64), light=(896, 448, 128, 128),
             boot=(384, 640, 256, 192), sole=(0, 768, 192, 64), metal=(640, 576, 192, 128), polymer=(832, 576, 192, 128), paint=(640, 704, 384, 128),
             steel=(192, 768, 192, 64), wood=(0, 832, 192, 64), brass=(192, 832, 192, 64))
CELL_INSET = 5


def rect(cell):
    x, y, width, height = CELLS[cell]
    return ((x + CELL_INSET) / ATLAS, (y + CELL_INSET) / ATLAS, (width - 2 * CELL_INSET) / ATLAS, (height - 2 * CELL_INSET) / ATLAS)


def unit(v):
    v = np.asarray(v, float)
    return v / np.linalg.norm(v)


def turn(axis, angle):
    """Rotation matrix for column vectors, right-handed."""
    x, y, z = unit(axis); c, s = math.cos(angle), math.sin(angle); d = 1 - c
    return np.array(((c + x * x * d, x * y * d - z * s, x * z * d + y * s), (y * x * d + z * s, c + y * y * d, y * z * d - x * s),
                     (z * x * d - y * s, z * y * d + x * s, c + z * z * d)))


def smooth(edge0, edge1, value):
    t = min(1., max(0., (value - edge0) / (edge1 - edge0)))
    return t * t * (3 - 2 * t)


class Mesh:
    """Triangle corners with position, atlas coordinate, bone weights and, for boxes, a normal. Other normals follow from the faces."""

    def __init__(self): self.triangles = []

    def add(self, corners, crease):
        a, b, c = (corner[0] for corner in corners)
        normal = np.cross(b - a, c - a)
        if np.linalg.norm(normal) > 1e-10: self.triangles.append((corners, crease))

    def mirrored(self):
        """The same shape for the other side of the body."""
        result = Mesh()
        swap = {bone: bone.replace('left', 'right') if 'left' in bone else bone.replace('right', 'left') for bone in BONES}
        for corners, crease in self.triangles:
            result.triangles.append(([(p * (-1, 1, 1), uv, {swap[b]: w for b, w in weights.items()}, *(n * (-1, 1, 1) for n in normal))
                                      for p, uv, weights, *normal in reversed(corners)], crease))
        return result

    def moved(self, rotation=None, offset=(0, 0, 0), scale=1.):
        rotation = np.eye(3) if rotation is None else rotation
        result = Mesh()
        result.triangles = [([(rotation @ (p * scale) + offset, uv, w, *(rotation @ n for n in normal)) for p, uv, w, *normal in corners], crease)
                            for corners, crease in self.triangles]
        return result

    def bound_to(self, weights):
        """The same shape fixed to other bones."""
        result = Mesh(); result.triangles = [([(p, uv, weights, *normal) for p, uv, _, *normal in corners], crease) for corners, crease in self.triangles]
        return result

    def join(self, *others):
        for other in others: self.triangles.extend(other.triangles)
        return self

    def finish(self):
        """Returns positions, normals, coordinates, weights and indices. Corners share a vertex if nothing separates them."""
        faces, shared = [], {}
        for index, (corners, crease) in enumerate(self.triangles):
            a, b, c = (corner[0] for corner in corners)
            normal = np.cross(b - a, c - a); faces.append((normal, normal / np.linalg.norm(normal), math.cos(math.radians(crease))))
            for corner in corners: shared.setdefault(key(corner[0]), []).append(index)
        vertices, order, indices = {}, [], []
        for index, (corners, _) in enumerate(self.triangles):
            _, own, limit = faces[index]
            for p, uv, weights, *given in corners:
                total = given[0] if given else sum(faces[other][0] for other in shared[key(p)] if faces[other][1] @ own >= limit)
                normal = total / np.linalg.norm(total)
                name = (key(p), key(normal, 3), key(uv), tuple(sorted(weights)))
                if name not in vertices: vertices[name] = len(order); order.append((p, normal, uv, weights))
                indices.append(vertices[name])
        weights = np.zeros((len(order), len(BONES)))
        for row, vertex in enumerate(order):
            for bone, weight in vertex[3].items(): weights[row, BONES.index(bone)] = weight
        weights /= weights.sum(1, keepdims=True)
        return (np.array([v[0] for v in order]), np.array([v[1] for v in order]), np.array([v[2] for v in order]), weights,
                np.array(indices).reshape(-1, 3))


def key(vector, digits=5): return tuple(int(round(float(v) * 10 ** digits)) for v in vector)


def loft(rings, sides, cell, weights, caps=(False, False), crease=60, turnover=0., v_range=(0, 1), u_range=(0, 1), closed=True, arc=(0, math.tau)):
    """A tube through rings of (centre, first axis, second axis, power). A power above 2 makes the ring more like a box.

    The atlas cell runs once around the tube, starting at the second axis reversed, and along it from the first ring to the last."""
    mesh = Mesh(); u0, v0, width, height = rect(cell)
    centres = [np.asarray(r[0], float) for r in rings]
    length = np.concatenate(([0], np.cumsum([max(1e-6, np.linalg.norm(b - a) + abs(np.linalg.norm(rb[1]) - np.linalg.norm(ra[1])))
                                           for a, b, ra, rb in zip(centres, centres[1:], rings, rings[1:])])))
    length /= length[-1]
    weigh = weights if callable(weights) else lambda p: weights
    grid = []
    for ring, along in zip(rings, length):
        centre, first, second = (np.asarray(r, float) for r in ring[:3]); power = ring[3] if len(ring) > 3 else 2.
        row = []
        for side in range(sides + 1):
            share = side / sides; angle = arc[0] + (arc[1] - arc[0]) * share + turnover
            c, s = -math.sin(angle), -math.cos(angle)
            c, s = (math.copysign(abs(v) ** (2 / power), v) for v in (c, s))
            if closed and side == sides: p = row[0][0]
            else: p = centre + first * c + second * s
            uv = (u0 + width * (u_range[0] + (u_range[1] - u_range[0]) * share), v0 + height * (v_range[0] + (v_range[1] - v_range[0]) * along))
            row.append((p, uv, weigh(p)))
        grid.append(row)
    for lower, upper in zip(grid, grid[1:]):
        for side in range(sides):
            a, b, c, d = lower[side], lower[side + 1], upper[side + 1], upper[side]
            mesh.add((a, b, c), crease); mesh.add((a, c, d), crease)
    for end, wanted in ((0, caps[0]), (-1, caps[1])):
        if not wanted: continue
        row, centre = grid[end], centres[end]; middle = (centre, np.mean([v[1] for v in row], 0), weigh(centre))
        for side in range(sides):
            mesh.add((middle, row[side + 1], row[side]) if end == 0 else (middle, row[side], row[side + 1]), crease)
    volume = sum(np.dot(c[0][0], np.cross(c[1][0], c[2][0])) for c, _ in mesh.triangles)
    # The winding depends on the direction of the tube. Judge it by the first band and not by the volume of an open shape.
    a, b, c = (corner[0] for corner in mesh.triangles[0][0]); middle = centres[0]
    if np.cross(b - a, c - a) @ ((a + b + c) / 3 - (middle + centres[1]) / 2) < 0:
        mesh.triangles = [(tuple(reversed(corners)), crease) for corners, crease in mesh.triangles]
    return mesh


def tube(start, end, radius, sides, cell, weights, end_radius=None, caps=(True, True), crease=50, **kwargs):
    start, end = np.asarray(start, float), np.asarray(end, float); along = unit(end - start)
    first = unit(np.cross((0, 1, 0) if abs(along[1]) < .9 else (0, 0, 1), along)); second = np.cross(along, first)
    r0, r1 = radius, radius if end_radius is None else end_radius
    return loft([(start, first * r0, second * r0), (end, first * r1, second * r1)], sides, cell, weights, caps, crease, **kwargs)


def block(centre, size, cell, weights, bevel=0., rotation=None, taper=(1, 1), region=(0, 0, 1, 1)):
    """A box whose edges are cut off. The cut shares the normals of the faces, so that it catches the light like a round edge."""
    if min(size) < .029: bevel = 0.   # Too thin for the cut to show.
    mesh = Mesh(); half = np.asarray(size, float) / 2; rotation = np.eye(3) if rotation is None else rotation
    u0, v0, width, height = rect(cell); u0 += width * region[0]; v0 += height * region[1]; width *= region[2]; height *= region[3]
    weigh = weights if callable(weights) else lambda p: weights
    inner = np.maximum(half - bevel, half * .3)

    def corner(signs, axis):
        p = np.where(np.arange(3) == axis, half, inner) * signs
        if p[1] > 0: p = p * (taper[0], 1, taper[1])
        flat = [k for k in range(3) if k != axis]
        first, second = (flat[0], flat[1]) if axis != 0 else (2, 1)
        if axis == 1: first, second = 0, 2
        uv = (u0 + width * (.5 + .5 * p[first] / half[first]), v0 + height * (.5 - .5 * p[second] / half[second]))
        world = rotation @ p + centre
        normal = rotation @ np.where(np.arange(3) == axis, signs, 0.)
        return world, uv, weigh(world), normal

    def face(points, outward):
        a, b, c = points[0][0], points[1][0], points[2][0]
        if np.cross(b - a, c - a) @ (rotation @ outward) < 0: points = points[::-1]
        for k in range(1, len(points) - 1): mesh.add((points[0], points[k], points[k + 1]), 0)

    for axis in range(3):
        o1, o2 = [k for k in range(3) if k != axis]
        for sign in (-1, 1):
            def at(s1, s2, on=axis):
                signs = np.zeros(3); signs[axis] = sign; signs[o1] = s1; signs[o2] = s2
                return corner(signs, on)
            outward = np.zeros(3); outward[axis] = sign
            face([at(-1, -1), at(1, -1), at(1, 1), at(-1, 1)], outward)
    if bevel:
        for o in range(3):
            a1, a2 = [k for k in range(3) if k != o]
            for s1 in (-1, 1):
                for s2 in (-1, 1):
                    def edge(s, on):
                        signs = np.zeros(3); signs[o] = s; signs[a1] = s1; signs[a2] = s2
                        return corner(signs, on)
                    outward = np.zeros(3); outward[a1] = s1; outward[a2] = s2
                    face([edge(-1, a1), edge(1, a1), edge(1, a2), edge(-1, a2)], outward)
        for signs in np.array(np.meshgrid((-1, 1), (-1, 1), (-1, 1))).T.reshape(-1, 3):
            face([corner(signs, 0), corner(signs, 1), corner(signs, 2)], signs.astype(float))
    return mesh


X, Y, Z = np.eye(3)


def ring(y, half_x, half_z, z=0., power=2., x=0.): return ((x, y, z), X * half_x, Z * half_z, power)


# Bone weights. Around a joint both bones share the surface, so that bent limbs keep their volume.
def torso_weights(p):
    waist = smooth(.98, 1.16, p[1]); neck = smooth(1.45, 1.52, p[1])
    return {'pelvis': 1 - waist, 'spine': waist * (1 - neck), 'neck': waist * neck} if neck > 0 else {'pelvis': 1 - waist, 'spine': waist}


def leg_weights(p):
    y = p[1]; hip = smooth(.97, .83, y); knee = smooth(.565, .435, y); ankle = smooth(.13, .06, y)
    return {'pelvis': 1 - hip, 'thigh_left': hip * (1 - knee), 'shin_left': knee * (1 - ankle), 'foot_left': ankle}


def arm_weights(p):
    along = float((p - JOINTS['upperarm_left']) @ ARM)
    shoulder = smooth(-.075, .055, along); elbow = smooth(UPPER_ARM - .05, UPPER_ARM + .05, along)
    wrist = smooth(UPPER_ARM + FOREARM - .03, UPPER_ARM + FOREARM + .02, along)
    return {'spine': 1 - shoulder, 'upperarm_left': shoulder * (1 - elbow), 'forearm_left': elbow * (1 - wrist), 'hand_left': wrist}


SPINE, PELVIS, HEAD, HAND, FOOT, WEAPON, LAUNCHER = ({bone: 1.} for bone in ('spine', 'pelvis', 'head', 'hand_left', 'foot_left', 'weapon', 'launcher'))
# How the launcher hangs on the back.
SLUNG = turn(Z, -.42) @ turn(X, -math.pi / 2 - .05)
# How the mortar stands upright on the back, and the point of it that lies at the joint.
MORTAR_CARRIED, MORTAR_MIDDLE = turn(Z, .10) @ turn(X, -.62), np.array((0, .52, .06))


def body(detail):
    """The person in uniform: torso, head, arms, hands, legs and boots."""
    mesh = Mesh(); sides = (14, 9, 5)[detail]
    torso = [ring(.875, .125, .092, -.005), ring(.93, .163, .118, -.006), ring(1.0, .163, .116, -.004), ring(1.08, .152, .107), ring(1.2, .165, .116, .004),
             ring(1.32, .172, .124, .004), ring(1.40, .158, .112, -.002), ring(1.45, .128, .09, -.008), ring(1.485, .07, .068, -.01)]
    if detail: torso = [torso[k] for k in ((0, 1, 3, 5, 6, 8) if detail == 1 else (0, 1, 5, 8))]
    mesh.join(loft(torso, sides, 'torso', torso_weights, caps=(True, False), v_range=(1, 0)))
    # Head: neck, face with chin and nose. The helmet hides the rest.
    if detail < 2:
        mesh.join(loft([ring(1.45, .062, .06, -.01), ring(1.56, .054, .056, -.002)], (10, 6)[detail], 'skin', torso_weights))
        face = [ring(1.522, .022, .026, .052), ring(1.535, .045, .056, .03), ring(1.565, .062, .078, .017), ring(1.60, .069, .088, .011),
                ring(1.64, .073, .094, .006), ring(1.69, .074, .094, .002)]
        if detail: face = [face[k] for k in (0, 2, 5)]
        mesh.join(loft(face, (12, 8)[detail], 'face', HEAD, caps=(True, False), v_range=(1, 0)))
        if not detail:
            nose = [((0, 1.598, .088), X * .016, Z * .02, 2.), ((0, 1.612, .1), X * .014, Z * .016, 2.), ((0, 1.645, .094), X * .007, Z * .01, 2.)]
            mesh.join(loft(nose, 6, 'skin', HEAD, caps=(True, True)))
    else: mesh.join(loft([ring(1.46, .05, .05), ring(1.56, .062, .078, .014), ring(1.66, .07, .09, .006)], 5, 'face', HEAD, v_range=(1, 0)))
    # Legs in loose trousers that end over the boots.
    leg = [(.955, .088, .098, .0, .096), (.88, .093, .1, .0, .098), (.78, .086, .092, .004, .097), (.66, .077, .083, .006, .096), (.57, .07, .077, .006, .095),
           (.50, .067, .076, .006, .095), (.43, .066, .073, .0, .095), (.34, .067, .076, -.01, .095), (.24, .06, .068, -.01, .095), (.175, .06, .066, -.006, .095),
           (.15, .05, .056, -.004, .095)]
    if detail: leg = [leg[k] for k in ((0, 2, 5, 7, 10) if detail == 1 else (0, 5, 10))]
    left = loft([ring(y, rx, rz, z, x=x) for y, rx, rz, z, x in leg], (10, 7, 4)[detail], 'leg', leg_weights)
    if not detail:
        left.join(loft([ring(.565, .045, .022, .073, 2.6, .095), ring(.50, .056, .034, .078, 2.6, .095), ring(.43, .04, .02, .068, 2.6, .095)], 6, 'polymer',
                       {'shin_left': .7, 'thigh_left': .3}, caps=(True, True)))
    # Boot: a shaft and a foot that runs forward to the toe cap, on a profiled sole.
    if detail < 2: left.join(loft([ring(.20, .046, .052, -.006, x=.095), ring(.07, .044, .056, -.004, x=.095)], (8, 6)[detail], 'boot', leg_weights, v_range=(0, .5)))
    foot = [(-.082, .055, .03, .028), (-.06, .062, .04, .04), (.02, .066, .044, .046), (.09, .05, .048, .032), (.15, .044, .045, .025), (.185, .036, .03, .016)]
    if detail: foot = [foot[k] for k in (0, 2, 5)] if detail == 1 else [(-.082, .05, .04, .05), (.185, .03, .04, .03)]
    left.join(loft([((.095, y, z), X * rx, Y * ry, 2.4) for z, y, rx, ry in foot], (8, 6, 4)[detail], 'boot', FOOT, caps=(True, True), v_range=(.5, 1)))
    outline = [(-.092, .034), (-.05, .042), (.05, .044), (.12, .05), (.175, .042), (.198, .024)]
    if detail: outline = [outline[k] for k in (0, 3, 5)]
    if detail < 2: left.join(loft([((.095, .013, z), X * rx, Y * .013, 5.) for z, rx in outline], 4, 'sole', FOOT, caps=(True, True), turnover=math.pi / 4))
    # Arms in a jacket with rolled cuffs, then a gloved hand that is closed around a grip.
    def arm(along, r, r2, forward=0.): return (JOINTS['upperarm_left'] + ARM * along + (0, 0, forward), np.cross(ARM, Z) * r, Z * r2)
    sleeve = [arm(-.075, .035, .05), arm(-.035, .062, .07), arm(.02, .069, .073), arm(.09, .062, .066), arm(.18, .055, .058), arm(.25, .051, .054), arm(.30, .052, .056),
              arm(.36, .051, .053), arm(.44, .044, .045), arm(.52, .038, .039), arm(.545, .04, .041)]
    if detail: sleeve = [sleeve[k] for k in ((0, 2, 4, 6, 9) if detail == 1 else (1, 6, 10))]
    left.join(loft(sleeve, (9, 6, 3)[detail], 'arm', arm_weights, caps=(True, not detail)))
    wrist, across = JOINTS['hand_left'], np.cross(ARM, Z); frame = np.column_stack((across, -ARM, Z))
    if detail == 0:
        left.join(tube(wrist - ARM * .02, wrist + ARM * .025, .031, 8, 'glove', arm_weights, .034),
                  block(wrist + ARM * .055, (.036, .075, .082), 'glove', HAND, .012, frame),
                  block(wrist + ARM * .088 - across * .024, (.03, .034, .084), 'glove', HAND, .01, frame),
                  block(wrist + ARM * .070 - across * .046, (.022, .045, .078), 'glove', HAND, .008, frame),
                  block(wrist + ARM * .045 - across * .018 + Z * .045, (.044, .024, .024), 'glove', HAND, .007, frame @ turn(Z, .5)))
    else: left.join(block(wrist + ARM * .055 - across * .012, (.055, .10, .082), 'glove', HAND, 0, frame))
    return mesh.join(left, left.mirrored())


def helmet(detail, team=True):
    """Helmet with cover, a raised brim, ear cups, chin strap, mounts and the coloured band."""
    mesh = Mesh(); sides = (16, 9, 5)[detail]

    def dome(rows, cell, grow=0., v_range=(1, 0), caps=(False, True)):
        rings = []
        for y, rx, rz, z, dip in rows: rings.append((y, rx + grow, rz + grow, z, dip))
        shape = loft([ring(y, rx, rz, z) for y, rx, rz, z, _ in rings], sides, cell, HEAD, caps, v_range=v_range)
        # The lower edge is higher over the face than at the ears and the neck.
        for index, (corners, crease) in enumerate(shape.triangles):
            moved = []
            for p, uv, w in corners:
                dip = np.interp(p[1], [r[0] for r in rings], [r[4] for r in rings])
                moved.append((p + (0, dip * (.75 * max(0, p[2]) / .13 - .4 * max(0, -p[2]) / .13 - .55 * (abs(p[0]) / .11) ** 2), 0), uv, w))
            shape.triangles[index] = (tuple(moved), crease)
        return shape
    rows = [(1.652, .108, .128, -.004, .034), (1.66, .116, .137, -.004, .032), (1.705, .115, .136, -.005, .012), (1.745, .105, .124, -.006, .0), (1.775, .082, .098, -.007, 0),
            (1.795, .045, .055, -.008, 0)]
    rows = [rows[k] for k in ((0, 1, 2, 3, 4, 5), (1, 2, 4, 5), (1, 3))[detail]]
    mesh.join(dome(rows, 'helmet'))
    if detail == 0: mesh.join(dome([(1.652, .096, .116, -.004, .034), (1.70, .10, .12, -.004, .01)], 'polymer').moved())
    if team:
        band = [(1.688, .1165, .1375, -.005, .02), (1.733, .1105, .1305, -.006, .004)]
        if detail == 2: band = [(1.668, .117, .138, -.005, .028), (1.735, .109, .129, -.006, 0)]
        mesh.join(dome(band, 'team', (.004, .005, .006)[detail], caps=(False, False)))
    if detail == 0:
        mesh.join(block((0, 1.735, .128), (.034, .042, .02), 'polymer', HEAD, .005, turn(X, -.25)))   # mount for a night vision device
        cup = loft([((.078, 1.612, -.004), Y * .03, Z * .026, 2.5), ((.1, 1.612, -.004), Y * .027, Z * .023, 2.5)], 8, 'polymer', HEAD, caps=(False, True))
        strap = Mesh()
        for a, b in (((.079, 1.63, .03), (.045, 1.54, .062)), ((.08, 1.62, -.03), (.047, 1.54, .056)), ((.045, 1.54, .062), (0, 1.526, .074))):
            a, b = np.array(a), np.array(b); along = unit(b - a); strap.join(block((a + b) / 2, (.006, np.linalg.norm(b - a) + .006, .016), 'strap', HEAD, 0,
                                                                                  np.column_stack((np.cross(along, Z) / np.linalg.norm(np.cross(along, Z)), along, unit(np.cross(np.cross(along, Z), along))))))
        mesh.join(cup, cup.mirrored(), strap, strap.mirrored())
    return mesh


def field_hat(detail):
    """Soft hat with a wide brim, which looks round from above. The band has the colour of the team."""
    sides = (16, 9, 6)[detail]
    brim = loft([ring(1.662, .188, .205, -.004), ring(1.676, .184, .201, -.004), ring(1.688, .112, .132, -.004)], sides, 'roll', HEAD, caps=(True, False), v_range=(1, .5))
    # The brim droops at the sides.
    for index, (corners, crease) in enumerate(brim.triangles):
        brim.triangles[index] = (tuple((p - (0, .030 * (abs(p[0]) / .188) ** 2, 0), uv, w) for p, uv, w in corners), crease)
    rows = [ring(1.682, .112, .132, -.004), ring(1.745, .107, .126, -.005), ring(1.785, .088, .106, -.006), ring(1.800, .050, .062, -.006)]
    mesh = brim.join(loft([rows[k] for k in ((0, 1, 2, 3), (0, 1, 3), (0, 3))[detail]], sides, 'helmet', HEAD, caps=(False, True), v_range=(1, 0)))
    grow = (.004, .005, .006)[detail]
    return mesh.join(loft([ring(1.686, .112 + grow, .132 + grow, -.004), ring(1.728, .108 + grow, .128 + grow, -.005)], sides, 'team', HEAD))


def camouflage_cape(detail):
    """Cloth with ragged strips over the back. It breaks the outline of a soldier who lies on the ground."""
    back = (math.pi * -.50, math.pi * .50); sides = (12, 7, 4)[detail]
    rows = [(1.452, .150, .115, -.018), (1.34, .235, .185, -.03), (1.10, .235, .205, -.035), (.86, .225, .200, -.035)]
    mesh = loft([ring(y, x, z, c) for y, x, z, c in (rows if detail < 2 else rows[::3])], sides, 'pack', SPINE, closed=False, arc=back)
    if detail == 2: return mesh
    for index in range((26, 9)[detail]):
        angle = -1.45 + 2.9 * ((index * .618) % 1); height = .90 + .52 * ((index * .381 + .2) % 1); share = min(1., (1.46 - height) / .13)
        x, z = math.sin(angle) * (.15 + .09 * share), -.03 - math.cos(angle) * (.115 + .085 * share)
        mesh.join(block((x, height, z), (.045 + .02 * (index % 3), .15 + .03 * (index % 4), .012), ('roll', 'pouch', 'pack')[index % 3], SPINE, 0, turn(Y, -angle) @ turn(X, .18) @ turn(Z, .5 * ((index * .73) % 1) - .25)))
    return mesh


def camouflage_hood(detail):
    """Hood of the same ragged cloth, open at the face. A patch on top has the colour of the team."""
    sides = (16, 9, 6)[detail]; rows = [(1.50, .150, .140, -.040), (1.58, .128, .140, -.034), (1.69, .130, .150, -.026), (1.775, .100, .118, -.022), (1.815, .045, .055, -.022)]
    back = (math.pi * -.78, math.pi * .78)
    mesh = loft([ring(y, x, z, c) for y, x, z, c in (rows if detail < 2 else (rows[0], rows[2], rows[4]))], sides, 'pack', HEAD, closed=False, arc=back)
    mesh.join(loft([ring(1.795, .078, .092, -.022), ring(1.824, .040, .050, -.022)], sides, 'team', HEAD, caps=(False, True)))
    for index in range((14, 5, 0)[detail]):
        angle = -2.1 + 4.2 * ((index * .618) % 1); height = 1.54 + .22 * ((index * .381 + .1) % 1)
        x, z = math.sin(angle) * .135, -.03 - math.cos(angle) * .148
        mesh.join(block((x, height, z), (.04 + .015 * (index % 3), .12 + .03 * (index % 3), .012), ('roll', 'pouch', 'pack')[index % 3], HEAD, 0, turn(Y, -angle) @ turn(X, .15) @ turn(Z, .5 * ((index * .73) % 1) - .25)))
    return mesh


def goggles(detail, raised):
    if detail == 2: return Mesh()
    y, z, tilt = (1.705, .135, -.35) if raised else (1.637, .096, 0)
    mesh = loft([((0, y - .024, z - .03), X * .076, Z * .034, 3.), ((0, y - .02, z - .026), X * .082, Z * .04, 3.), ((0, y + .02, z - .03), X * .082, Z * .04, 3.),
                 ((0, y + .024, z - .034), X * .076, Z * .034, 3.)][::1 if not detail else 3], (12, 6)[detail], 'polymer', HEAD, caps=(True, True))
    if not detail: mesh.join(loft([((0, y - .016, z - .026), X * .074, Z * .044, 3.), ((0, y + .016, z - .029), X * .074, Z * .044, 3.)], 10, 'lens', HEAD,
                                  arc=(math.pi * .62, math.pi * 1.38), closed=False))
    return mesh


def viewer(detail):
    """A box with two screens before the eyes. The pilot sees through the camera of the drone."""
    mesh = block((0, 1.638, .140), (.178, .098, .085), 'polymer', HEAD, .014 if not detail else 0)
    if detail < 2: mesh.join(block((0, 1.638, .184), (.140, .060, .004), 'lens', HEAD))
    if not detail: mesh.join(*(tube((x, 1.685, .135), (x * 1.35, 1.80, .125), .006, 5, 'polymer', HEAD) for x in (-.07, .07)))
    return mesh


def visor(detail):
    """Curved shield in front of the face, below the rim of the helmet."""
    rows = [(1.560, .098, .118, .020), (1.660, .112, .136, .010), (1.712, .118, .142, .004)]
    if detail: rows = rows[::2]
    front = (math.pi * -.36, math.pi * .36)
    mesh = loft([ring(y, x, z, c) for y, x, z, c in rows], (10, 6, 4)[detail], 'lens', HEAD, closed=False, arc=(math.pi - front[1], math.pi - front[0]))
    if not detail: mesh.join(*(block((side * .118, 1.70, .010), (.018, .040, .050), 'polymer', HEAD, .005) for side in (-1, 1)))
    return mesh


def assault_armour(detail):
    """Thick plates over chest, neck and thighs. They make the soldier broader than a rifleman."""
    mesh = block((0, 1.235, .165 if detail else .160), (.30, .34, .055), 'helmet', SPINE, .018 if not detail else 0, turn(X, -.03))
    if detail == 2: return mesh
    mesh.join(loft([ring(1.405, .150, .128, -.004), ring(1.505, .128, .118, -.018)], (12, 7)[detail], 'helmet', SPINE))
    for side in (-1, 1):
        thigh = 'thigh_left' if side > 0 else 'thigh_right'; x = JOINTS[thigh][0]
        mesh.join(block((x + side * .012, .735, .088), (.135, .25, .035), 'helmet', {thigh: 1.}, .012 if not detail else 0))
        shin = 'shin_left' if side > 0 else 'shin_right'
        if shin in JOINTS: mesh.join(block((JOINTS[shin][0], JOINTS[shin][1] - .03, .075), (.105, .13, .035), 'polymer', {shin: 1.}, .012 if not detail else 0))
    return mesh


def pole_charge(detail, joints):
    """A block of explosive at the end of a pole, along Y with its middle at the origin."""
    mesh = tube((0, -.52, 0), (0, .46, 0), .016, (7, 4, 3)[detail], 'wood', joints).join(block((0, .54, 0), (.24, .26, .11), 'pouch', joints, .014 if not detail else 0))
    if detail < 2: mesh.join(*(block((0, .54 + y, 0), (.248, .028, .118), 'light', joints) for y in (-.06, .06)))
    if not detail: mesh.join(tube((.05, .67, 0), (.05, .72, 0), .012, 6, 'brass', joints), tube((.05, .705, 0), (-.03, .40, .07), .006, 4, 'metal', joints))
    return mesh


def vest(detail):
    """Plate carrier with webbing, collar and belt."""
    mesh = Mesh(); sides = (14, 9, 5)[detail]
    rows = [ring(1.075, .172, .13, .002, 2.5), ring(1.10, .18, .138, .003, 2.6), ring(1.22, .185, .142, .005, 2.6), ring(1.33, .180, .145, .004, 2.6), ring(1.395, .148, .128, .0, 2.4),
            ring(1.425, .115, .10, -.004, 2.2)]
    rows = [rows[k] for k in ((0, 1, 2, 3, 4, 5), (0, 2, 3, 5), (0, 4))[detail]]
    mesh.join(loft(rows, sides, 'vest', SPINE, caps=(True, True), v_range=(1, 0)))
    mesh.join(loft([ring(.985, .172, .124, -.004, 2.3), ring(1.03, .172, .124, -.002, 2.3)][:: 1], sides, 'strap', {'pelvis': .8, 'spine': .2}, caps=(True, True)) if detail < 2 else Mesh())
    if detail == 0:
        mesh.join(block((0, 1.255, .142), (.255, .29, .034), 'vest', SPINE, .013, turn(X, -.03), region=(.28, .05, .44, .9)),
                  block((0, 1.255, -.14), (.255, .30, .03), 'vest', SPINE, .012, region=(.28, .05, .44, .9)),
                  loft([ring(1.425, .098, .092, -.008), ring(1.47, .087, .088, -.012), ring(1.47, .077, .078, -.012)], 12, 'vest', SPINE, v_range=(.1, 0)))
        pad = loft([((.118, 1.385, .118), X * .028, Y * .009, 3.), ((.125, 1.452, .062), X * .031, Y * .011, 3.), ((.126, 1.468, -.01), X * .032, Y * .012, 3.),
                    ((.122, 1.44, -.078), X * .03, Y * .011, 3.), ((.116, 1.37, -.122), X * .027, Y * .009, 3.)], 6, 'pouch', SPINE)
        mesh.join(pad, pad.mirrored())
    return mesh


def team_marks(detail):
    """Cloth in the team colour on both upper arms and shoulders. It is large enough to be seen from above."""
    if detail == 2:
        patch = block(JOINTS['upperarm_left'] + ARM * .04 + (.018, .012, 0), (.13, .13, .15), 'team', arm_weights, 0, np.column_stack((np.cross(ARM, Z), -ARM, Z)))
        return Mesh().join(patch, patch.mirrored())
    def arm(along, r, r2): return (JOINTS['upperarm_left'] + ARM * along, np.cross(ARM, Z) * r, Z * r2)
    grow = (.004, .006)[detail]
    band = loft([arm(a, r + grow, r2 + grow) for a, r, r2 in ((.075, .0635, .0675), (.155, .0575, .0605))], (9, 6)[detail], 'team', arm_weights)
    cap = loft([(JOINTS['upperarm_left'] + ARM * a + np.cross(ARM, Z) * o, np.cross(ARM, Z) * r, Z * r2, 2.4) for a, o, r, r2 in
                ((-.07, -.006, .042, .056), (-.036, -.006, .068, .078), (.03, -.002, .077, .081))][::1 if not detail else 2], (9, 6)[detail], 'team', arm_weights, caps=(True, False))
    return Mesh().join(band, cap, band.mirrored(), cap.mirrored())


def pouch(centre, size, weights, angle=0., detail=0, cell='pouch'):
    rotation = turn(Y, angle); mesh = block(centre, size, cell, weights, .3 * min(size) if not detail else 0, rotation)
    if not detail: mesh.join(block(np.asarray(centre) + rotation @ (0, size[1] * .36, size[2] * .1), (size[0] * 1.06, size[1] * .34, size[2] * 1.06), cell, weights,
                                   0, rotation, region=(0, 0, 1, .35)))
    return mesh


def pouches(detail, kind):
    mesh = Mesh()
    if detail == 2: return mesh.join(block((0, 1.15, .165), (.26, .10, .05), 'pouch', SPINE))
    if kind == 'gunner':
        mesh.join(pouch((.085, 1.15, .188), (.13, .14, .075), SPINE, 0, detail), pouch((-.085, 1.15, .188), (.13, .14, .075), SPINE, 0, detail))
    else:
        forward = .030 if kind in ASSAULT else 0
        for x in (-.092, 0, .092): mesh.join(pouch((x, 1.155, .18 + forward), (.078, .135, .042), SPINE, 0, detail))
        # Hand grenades in a row across the chest.
        if not detail and kind in ASSAULT: mesh.join(*(tube((x, 1.275, .212), (x, 1.335, .206), .026, 8, 'paint', SPINE) for x in (-.105, -.035, .035, .105)))
        if not detail and kind in ('leader', 'observer', 'signaller', 'spotter'): mesh.join(block((-.07, 1.315, .176), (.07, .08, .03), 'polymer', SPINE, .008), block((.07, 1.31, .172), (.10, .09, .02), 'lens', SPINE, .006))
    # The controls hang before the chest.
    if kind == 'drone_pilot': mesh.join(block((0, 1.265, .192), (.23, .035, .10), 'polymer', SPINE, .01 if not detail else 0, turn(X, .35)), *([] if detail else [tube((x, 1.28, .19), (x, 1.325, .18), .008, 6, 'metal', SPINE) for x in (-.075, .075)]), block((0, 1.287, .198), (.10, .004, .058), 'lens', SPINE, 0, turn(X, .35)))
    if detail: return mesh.join(pouch((.185, 1.0, .02), (.07, .12, .12), PELVIS, 0, detail), pouch((-.185, 1.0, .02), (.07, .12, .12), PELVIS, 0, detail))
    mesh.join(pouch((.178, 1.0, .045), (.085, .12, .055), PELVIS, 1.35, 0), pouch((.165, 1.0, -.06), (.08, .10, .06), PELVIS, 2.0, 0),
              pouch((-.165, 1.0, -.06), (.08, .10, .06), PELVIS, -2.0, 0))
    # Pistol holster at the right hip and a bottle behind the left one.
    mesh.join(block((-.192, .93, .03), (.036, .17, .075), 'polymer', {'pelvis': .5, 'thigh_right': .5}, .01), block((-.198, 1.01, .02), (.028, .07, .034), 'polymer', PELVIS, .008))
    return mesh.join(tube((.06, .985, -.15), (.06, 1.09, -.15), .036, 9, 'pack', PELVIS))


def ammunition_box(detail, joints):
    mesh = block((0, 0, 0), (.115, .19, .27), 'pouch', joints, .012 if not detail else 0)
    if detail < 2: mesh.join(block((0, .102, 0), (.121, .022, .276), 'steel', joints, .006 if not detail else 0))
    if not detail: mesh.join(tube((0, .13, -.06), (0, .13, .06), .008, 6, 'steel', joints), *(tube((0, .11, z), (0, .13, z), .006, 5, 'steel', joints) for z in (-.06, .06)))
    return mesh


def missile_tube(detail, joints):
    """A missile in its sealed tube, along Z."""
    rings = [(-.40, .072), (-.355, .072), (-.35, .06), (.35, .06), (.355, .072), (.40, .072)]
    if detail == 2: rings = [(-.40, .066), (.40, .066)]
    return loft([((0, 0, z), X * r, Y * r) for z, r in rings], (12, 7, 5)[detail], 'paint', joints, caps=(True, True), crease=40)


def seeker_tube(detail, joints):
    """A small missile for the air in its sealed tube, along Z. It is long and thin."""
    rings = [(-.56, .050), (-.52, .050), (-.515, .038), (.50, .038), (.505, .052), (.56, .052)]
    if detail == 2: rings = [(-.56, .044), (.56, .044)]
    return loft([((0, 0, z), X * r, Y * r) for z, r in rings], (10, 6, 4)[detail], 'paint', joints, caps=(True, True), crease=40)


def mortar_bomb(detail, joints):
    """A mortar bomb along Z, with a fin at its end."""
    rings = [(-.19, .036), (-.15, .036), (-.14, .012), (-.03, .034), (.06, .038), (.14, .022), (.17, .010)]
    if detail: rings = [(-.19, .036), (-.12, .014), (.02, .040), (.17, .010)] if detail == 1 else [(-.17, .034), (.15, .034)]
    return loft([((0, 0, z), X * r, Y * r) for z, r in rings], (6, 4, 3)[detail], 'paint', joints, caps=(True, True), crease=40)


def packed_drone(detail, joints):
    """An attack drone lying in the plane of X and Z: a slim body with its charge, four arms and the four motors."""
    # From far away only the cross of the arms is left.
    if detail == 2: return Mesh().join(*(block((0, .02, 0), (.075, .06, .52), 'polymer', joints, 0, turn(Y, side * .76)) for side in (-1, 1)))
    mesh = block((0, 0, 0), (.10, .07, .30), 'polymer', joints)
    for x in (-1, 1):
        for z in (-1, 1):
            mesh.join(tube((x * .04, .01, z * .06), (x * .165, .02, z * .175), .012, (4, 3)[detail], 'metal', joints))
            mesh.join(tube((x * .165, -.005, z * .175), (x * .165, .045, z * .175), (.030, .034)[detail], (6, 4)[detail], 'polymer', joints))
            if not detail: mesh.join(block((x * .165, .05, z * .175), (.20, .006, .022), 'steel', joints, 0, turn(Y, .9 * x * z)))
    if not detail: mesh.join(tube((0, -.05, -.10), (0, -.05, .20), .034, 8, 'paint', joints))
    return mesh


def cross(centre, arm, across, up, joints, detail):
    """A pale cross, two flat bars on a surface that `across` and `up` span."""
    axes = np.column_stack((across, up, np.cross(across, up)))
    return Mesh().join(*(block(centre, size, 'light', joints, 0, axes) for size in ((arm * 2, arm * .62, .012), (arm * .62, arm * 2, .012))))


def backpack(detail, kind):
    if kind in ('observer', 'marksman'):
        # Under the cape there is room for a flat pouch only.
        return camouflage_cape(detail)
    if kind == 'signaller':
        # A radio in a frame, with a long antenna and a folded one beside it.
        mesh = block((0, 1.21, -.225), (.30, .34, .15), 'polymer', SPINE, .02 if not detail else 0)
        mesh.join(tube((.11, 1.36, -.24), (.17, 2.38, -.42), .009, (5, 3, 3)[detail], 'polymer', SPINE, .004))
        if detail < 2: mesh.join(tube((-.17, 1.445, -.215), (.17, 1.445, -.215), .056, (12, 6)[detail], 'roll', SPINE))
        if not detail:
            mesh.join(block((0, 1.30, -.302), (.20, .08, .012), 'steel', SPINE), *(tube((x, 1.30, -.305), (x, 1.30, -.325), .014, 8, 'metal', SPINE) for x in (-.06, 0, .06)),
                      tube((-.13, 1.02, -.27), (-.13, 1.40, -.27), .010, 6, 'paint', SPINE), pouch((.175, 1.16, -.21), (.055, .2, .11), SPINE))
        return mesh
    if kind in ('assault', 'breacher'):
        # A flat pack with a charge. The breacher has it on a pole, so that it stands out above the helmet.
        mesh = block((0, 1.20, -.200), (.30, .34, .11), 'pack', SPINE, .03 if not detail else 0)
        if kind == 'breacher': mesh.join(pole_charge(detail, SPINE).moved(turn(Z, -.22), (.10, 1.21, -.268)))
        else: mesh.join(block((0, 1.25, -.290), (.25, .22, .08), 'pouch', SPINE, .014 if not detail else 0))
        if detail < 2 and kind == 'assault': mesh.join(*(block((0, 1.25 + y, -.290), (.258, .026, .088), 'light', SPINE) for y in (-.055, .055)))
        if not detail: mesh.join(pouch((.180, 1.12, -.19), (.055, .16, .10), SPINE), pouch((-.180, 1.12, -.19), (.055, .16, .10), SPINE), tube((-.13, 1.0, -.22), (.13, 1.0, -.22), .045, 10, 'strap', SPINE))
        return mesh
    if kind == 'spotter':
        # A telescope on three legs, folded across the back above a low pack.
        mesh = block((0, 1.14, -.205), (.28, .24, .12), 'pack', SPINE, .03 if not detail else 0)
        mesh.join(tube((-.20, 1.30, -.25), (.10, 1.44, -.25), .040, (10, 6, 4)[detail], 'polymer', SPINE), tube((.10, 1.44, -.25), (.20, 1.487, -.25), .054, (10, 6, 4)[detail], 'polymer', SPINE))
        if detail < 2: mesh.join(*(tube((-.12, 1.32 + d, -.31), (.26, 1.02 + d, -.29), .010, (5, 3)[detail], 'metal', SPINE) for d in (0, .035, .07)))
        if not detail: mesh.join(tube((.201, 1.4875, -.25), (.204, 1.489, -.25), .044, 10, 'lens', SPINE), pouch((.15, 1.10, -.20), (.05, .16, .10), SPINE))
        return mesh
    if kind == 'drone_pilot':
        # A flat radio with a square antenna on a short mast and two rods.
        mesh = block((0, 1.22, -.205), (.29, .36, .11), 'polymer', SPINE, .02 if not detail else 0)
        mesh.join(block((-.08, 1.63, -.245), (.19, .19, .022), 'light', SPINE, .008 if not detail else 0, turn(X, -.5)))
        if detail < 2: mesh.join(tube((-.08, 1.36, -.225), (-.08, 1.60, -.25), .011, (6, 4)[detail], 'metal', SPINE), *(tube((x, 1.38, -.22), (x + .04, 1.86, -.28), .007, (5, 3)[detail], 'polymer', SPINE, .004) for x in (.05, .12)))
        if not detail: mesh.join(pouch((.17, 1.18, -.19), (.055, .2, .10), SPINE), pouch((-.17, 1.18, -.19), (.055, .2, .10), SPINE))
        return mesh
    if kind == 'drone_carrier':
        # A carrying frame with two drones, one above the other, and the case with their batteries below.
        mesh = block((0, 1.24, -.175), (.33, .56, .03), 'strap', SPINE)
        mesh.join(*(packed_drone(detail, SPINE).moved(turn(X, -math.pi / 2) @ turn(Y, math.pi / 2), (0, y, -.25)) for y in (1.14, 1.50)))
        if detail < 2: mesh.join(block((0, .955, -.225), (.27, .10, .12), 'paint', SPINE, .012 if not detail else 0))
        return mesh
    if kind == 'medic':
        # A tall pack that opens at the back. The cross is on top too, because the squad is seen from above.
        mesh = block((0, 1.25, -.24), (.33, .43, .18), 'pack', SPINE, .035 if not detail else 0)
        mesh.join(cross((0, 1.27, -.332), .095, X, Y, SPINE, detail), cross((0, 1.467, -.24), .075, X, Z, SPINE, detail))
        if not detail: mesh.join(*(pouch((x, 1.18, -.235), (.06, .25, .13), SPINE) for x in (-.19, .19)), tube((-.15, 1.0, -.24), (.15, 1.0, -.24), .055, 12, 'roll', SPINE))
        return mesh
    if kind == 'gunner':
        mesh = block((0, 1.22, -.215), (.27, .31, .13), 'pack', SPINE, .03 if not detail else 0)
        if not detail: mesh.join(pouch((.075, 1.15, -.295), (.11, .13, .05), SPINE), pouch((-.075, 1.15, -.295), (.11, .13, .05), SPINE))
        return mesh
    if kind == 'loader':
        # A carrying frame with two boxes of belted ammunition across the back.
        mesh = block((0, 1.22, -.175), (.33, .46, .03), 'strap', SPINE, .008 if not detail else 0)
        for y in (1.10, 1.335):
            mesh.join(ammunition_box(detail, SPINE).moved(turn(Y, math.pi / 2), (0, y, -.25)) if detail < 2 else block((0, y, -.25), (.27, .19, .115), 'pouch', SPINE))
        return mesh
    if kind == 'missile_loader':
        # A carrying frame with two sealed missiles beside each other.
        mesh = block((0, 1.22, -.175), (.33, .46, .03), 'strap', SPINE, .008 if not detail else 0)
        return mesh.join(*(missile_tube(detail, SPINE).moved(turn(X, -math.pi / 2), (x, 1.27, -.262)) for x in (-.086, .086)))
    if kind == 'air_loader':
        # Three thin tubes in a frame, high above the helmet, and a flat case with the batteries.
        mesh = block((0, 1.20, -.175), (.31, .42, .03), 'strap', SPINE, .008 if not detail else 0)
        mesh.join(*(seeker_tube(detail, SPINE).moved(turn(X, -math.pi / 2), (x, 1.44 + high, -.235)) for x, high in ((-.105, 0), (0, .05), (.105, 0))))
        if detail < 2: mesh.join(block((0, 1.02, -.300), (.22, .15, .06), 'polymer', SPINE, .010 if not detail else 0))
        return mesh
    if kind == 'mortar_loader':
        # A carrying frame with six bombs beside and above each other.
        mesh = block((0, 1.22, -.175), (.33, .46, .03), 'strap', SPINE, .008 if not detail else 0)
        return mesh.join(*(mortar_bomb(detail, SPINE).moved(turn(X, -math.pi / 2), (x, y, -.235)) for x in (-.10, 0, .10) for y in (1.09, 1.40)))
    if kind == 'mortar_gunner':
        # The whole mortar with the base plate down. It has its own joint, because the crew puts it on the ground.
        return mortar(detail).moved(MORTAR_CARRIED, JOINTS['launcher'] - MORTAR_CARRIED @ MORTAR_MIDDLE).bound_to(LAUNCHER)
    if kind in ('launcher', 'missile_gunner', 'air_gunner'):
        mesh = block((0, 1.18, -.205), (.25, .24, .11), 'pack', SPINE, .025 if not detail else 0)
        return mesh.join(dict(launcher=launcher, missile_gunner=missile_launcher, air_gunner=seeker_launcher)[kind](detail).moved(SLUNG, JOINTS['launcher']).bound_to(LAUNCHER))
    engineer = kind == 'engineer'; depth, high = (.19, .43) if engineer else (.155, .37)
    mesh = block((0, 1.235, -.15 - depth / 2), (.30, high, depth), 'pack', SPINE, .04 if not detail else 0)
    if detail < 2: mesh.join(tube((-.17, 1.475 if not engineer else 1.50, -.215), (.17, 1.475 if not engineer else 1.50, -.215), .058, (12, 6)[detail], 'roll', SPINE))
    if not detail:
        mesh.join(pouch((0, 1.17, -.16 - depth), (.20, .17, .05), SPINE), pouch((.175, 1.19, -.22), (.055, .2, .11), SPINE), pouch((-.175, 1.19, -.22), (.055, .2, .11), SPINE))
        for x in (-.09, .09): mesh.join(block((x, 1.235, -.152 - depth), (.022, high + .01, .008), 'strap', SPINE))
    if kind in ('leader', 'assault_leader'):
        mesh.join(block((.10, 1.46, -.25), (.09, .1, .06), 'polymer', SPINE, .01 if not detail else 0))
        if detail < 2: mesh.join(tube((.12, 1.5, -.25), (.16, 2.02, -.33), .006, 4 if not detail else 3, 'polymer', SPINE, .003))
    if engineer:
        # Shovel and bolt cutter with long handles beside the pack, a tool roll below.
        mesh.join(tube((.205, .98, -.27), (.205, 1.58, -.27), .014, (7, 4, 3)[detail], 'wood', SPINE), block((.205, 1.66, -.27), (.13, .19, .016), 'steel', SPINE, .006 if not detail else 0, taper=(.75, 1)))
        if detail < 2:
            for side in (-1, 1): mesh.join(tube((-.205 + side * .02, 1.02, -.27), (-.205 + side * .012, 1.52, -.27), .010, (6, 3)[detail], 'paint', SPINE))
            mesh.join(block((-.205, 1.57, -.27), (.05, .12, .022), 'steel', SPINE, .006 if not detail else 0, taper=(.4, 1)),
                      tube((-.15, 1.0, -.25), (.15, 1.0, -.25), .05, (10, 6)[detail], 'pouch', SPINE))
    return mesh


# Weapons. The origin is the pistol grip where the right hand closes, the barrel points along +Z.
def rifle(detail, length=.52, stock=True):
    """Assault rifle with optic, foregrip and curved magazine. A short barrel makes it the carbine."""
    w = WEAPON; mesh = Mesh(); bevel = .006 if not detail else 0; muzzle = length
    if detail == 2:
        return mesh.join(block((0, .055, .06), (.045, .085, .36), 'polymer', w), block((0, .05, -.2), (.04, .10, .17), 'polymer', w),
                         block((0, .065, (.24 + muzzle) / 2), (.03, .03, muzzle - .24), 'metal', w), block((0, -.06, .10), (.03, .16, .06), 'metal', w))
    mesh.join(block((0, .045, .035), (.046, .062, .25), 'metal', w, bevel), block((0, .083, .06), (.036, .03, .30), 'metal', w, bevel),
              block((0, .065, .245), (.05, .058, .20 if length > .45 else .15), 'polymer', w, bevel * 1.5), block((0, -.045, -.012), (.034, .105, .046), 'polymer', w, bevel, turn(X, .3)),
              tube((0, .068, .3), (0, .068, muzzle - .05), .0105, (8, 4)[detail], 'metal', w), tube((0, .068, muzzle - .06), (0, .068, muzzle), .0165, (8, 4)[detail], 'metal', w))
    mesh.join(block((0, .055, -.13), (.026, .036, .13), 'metal', w, bevel), block((0, .035, -.225), (.04, .125, .11), 'polymer', w, bevel * 1.5))
    for k in range(2 if detail else 3):
        mesh.join(block((0, -.02 - .052 * k, .095 + .012 * k * k), (.028, .062, .062), 'metal', w, bevel * .6, turn(X, -.12 - .16 * k)))
    if not detail:
        mesh.join(block((0, .102, .06), (.024, .012, .30), 'metal', w), block((0, .125, .055), (.04, .046, .085), 'polymer', w, .008),
                  tube((0, .13, .095), (0, .13, .13), .021, 10, 'polymer', w), block((0, .13, .131), (.028, .028, .003), 'lens', w), block((0, .128, .011), (.026, .026, .004), 'lens', w),
                  block((0, .012, .275), (.028, .07, .032), 'polymer', w, .006), block((0, .10, .335), (.012, .034, .012), 'metal', w), block((.03, .066, .27), (.02, .026, .07), 'polymer', w, .005),
                  block((0, .006, .03), (.012, .008, .07), 'metal', w), block((-.027, .062, .02), (.01, .018, .06), 'steel', w))
    else: mesh.join(block((0, .125, .055), (.038, .046, .10), 'polymer', w))
    return mesh


def carbine(detail): return rifle(detail, .40)


def submachine_gun(detail):
    """Short gun with a round shroud around the barrel and a long straight magazine."""
    w = WEAPON; mesh = Mesh(); bevel = .006 if not detail else 0; sides = (9, 6, 4)[detail]
    mesh.join(block((0, .050, .03), (.048, .075, .27), 'metal', w, bevel), tube((0, .062, .16), (0, .062, .31), .026, sides, 'polymer', w), tube((0, .062, .30), (0, .062, .36), .014, sides, 'metal', w),
              block((0, -.085, .100), (.030, .235, .046), 'metal', w, bevel * .6, turn(X, -.10)))
    if detail == 2: return mesh.join(block((0, .045, -.19), (.035, .09, .16), 'polymer', w))
    mesh.join(block((0, -.045, -.012), (.034, .105, .046), 'polymer', w, bevel, turn(X, .3)), block((0, .020, .235), (.030, .080, .034), 'polymer', w, bevel),
              *(tube((0, y, -.10), (0, y, -.24), .009, (6, 3)[detail], 'metal', w) for y in (.030, .075)), block((0, .040, -.250), (.036, .125, .026), 'polymer', w, bevel))
    if not detail:
        mesh.join(block((0, .100, .05), (.024, .014, .22), 'metal', w), block((0, .125, .045), (.038, .042, .060), 'polymer', w, .007), block((0, .127, .0755), (.026, .026, .003), 'lens', w),
                  block((.030, .060, .06), (.014, .020, .07), 'steel', w, .004), block((0, .008, .03), (.012, .008, .07), 'metal', w))
    return mesh


def scoped_carbine(detail):
    """Carbine with a long telescope, a silencer and strips of cloth around the barrel."""
    w = WEAPON; mesh = rifle(detail, .42); sides = (9, 5, 4)[detail]
    mesh.join(tube((0, .068, .40), (0, .068, .60), .024, sides, 'polymer', w), tube((0, .165, -.09), (0, .165, .17), .021, sides, 'polymer', w), tube((0, .165, .16), (0, .165, .25), .031, sides, 'polymer', w))
    if detail < 2: mesh.join(*(block((0, .125, z), (.026, .05, .03), 'metal', w) for z in (-.02, .10)))
    if not detail: mesh.join(block((0, .165, .2505), (.042, .042, .002), 'lens', w), *(block((0, .068, z), (.056, .054, .035), cell, w, .006, turn(Z, z * 9)) for z, cell in ((.30, 'roll'), (.44, 'pouch'), (.53, 'roll'))))
    return mesh


def marksman_rifle(detail):
    """Long rifle with a heavy barrel, a muzzle brake, a large telescope and a folded bipod."""
    w = WEAPON; mesh = Mesh(); bevel = .006 if not detail else 0; sides = (9, 5, 4)[detail]
    mesh.join(block((0, .045, .06), (.048, .066, .34), 'metal', w, bevel), block((0, .040, .30), (.050, .050, .22), 'polymer', w, bevel), block((0, .035, -.235), (.042, .125, .15), 'polymer', w, bevel * 1.5),
              block((0, .050, -.13), (.032, .045, .12), 'polymer', w, bevel), tube((0, .066, .38), (0, .066, .86), .0145, sides, 'metal', w), tube((0, .066, .85), (0, .066, .94), .024, sides, 'metal', w),
              tube((0, .165, -.10), (0, .165, .20 if detail < 2 else .30), .023 if detail < 2 else .030, sides, 'polymer', w), block((0, -.045, -.012), (.034, .105, .046), 'polymer', w, bevel, turn(X, .3)))
    if detail < 2:
        mesh.join(tube((0, .165, .19), (0, .165, .30), .034, sides, 'polymer', w))
        mesh.join(block((0, -.03, .11), (.030, .10, .085), 'metal', w, bevel), *(block((0, .115, z), (.028, .06, .03), 'metal', w) for z in (-.01, .13)),
                  *(tube((.022 * s, .035, .42), (.036 * s, .018, .20), .008, (6, 3)[detail], 'metal', w) for s in (-1, 1)))
    if not detail:
        mesh.join(block((0, .165, .3005), (.046, .046, .002), 'lens', w), block((0, .100, -.235), (.034, .022, .11), 'pouch', w, .006), block((.036, .062, -.03), (.05, .014, .014), 'steel', w), block((0, .20, .05), (.022, .03, .022), 'metal', w),
                  *(block((0, .066, z), (.044, .046, .04), cell, w, .006, turn(Z, z * 9)) for z, cell in ((.46, 'roll'), (.58, 'pouch'), (.71, 'roll'))))
    return mesh


def machine_gun(detail):
    """Belt-fed machine gun with a heavy barrel, an ammunition box and a folded bipod."""
    w = WEAPON; mesh = Mesh(); bevel = .007 if not detail else 0
    if detail == 2:
        return mesh.join(block((0, .055, .10), (.075, .10, .46), 'metal', w), block((0, .04, -.22), (.05, .12, .2), 'polymer', w), block((0, .07, .53), (.036, .04, .44), 'metal', w),
                         block((.02, -.06, .12), (.12, .13, .15), 'pouch', w))
    mesh.join(block((0, .05, .06), (.062, .085, .36), 'metal', w, bevel), block((0, .105, .07), (.07, .034, .24), 'metal', w, bevel), block((0, .05, .30), (.06, .06, .16), 'polymer', w, bevel),
              block((0, -.045, -.012), (.036, .105, .05), 'polymer', w, bevel, turn(X, .3)), block((0, .045, -.20), (.045, .10, .2), 'polymer', w, bevel * 1.6, taper=(1, 1)),
              block((0, .005, -.29), (.047, .06, .05), 'polymer', w, bevel), tube((0, .072, .36), (0, .072, .68), .0155, (9, 5)[detail], 'metal', w),
              tube((0, .072, .67), (0, .072, .76), .022, (9, 5)[detail], 'metal', w), tube((0, .036, .36), (0, .036, .60), .011, (7, 4)[detail], 'metal', w),
              block((.022, -.055, .115), (.115, .125, .15), 'pouch', w, bevel * 1.5))
    legs = [tube((.02 * s, .04, .60), (.034 * s, .012, .39), .008, (6, 3)[detail], 'metal', w) for s in (-1, 1)]
    mesh.join(*legs)
    if not detail:
        mesh.join(block((0, .15, .05), (.02, .022, .13), 'metal', w, .005), block((0, .155, .2), (.018, .06, .02), 'metal', w), block((0, .105, .645), (.01, .045, .012), 'metal', w),
                  block((.05, .083, .115), (.05, .016, .07), 'brass', w, .004, turn(Z, -.5)), block((0, .148, -.005), (.036, .04, .055), 'polymer', w, .008), tube((0, .072, .44), (0, .072, .52), .021, 9, 'metal', w))
    return mesh


def launcher(detail):
    """Shoulder launcher with a flared rear, a sight and two grips."""
    w = WEAPON; mesh = Mesh(); sides = (14, 7, 5)[detail]
    rings = [(-.50, .068), (-.44, .05), (.0, .05), (.42, .05), (.45, .06), (.53, .06)]
    if detail: rings = [rings[k] for k in (0, 1, 3, 5)] if detail == 1 else [rings[0], rings[1], rings[5]]
    mesh.join(loft([((0, .0, z), X * r, Y * r) for z, r in rings], sides, 'paint', w, caps=(True, True), crease=40))
    if detail == 2: return mesh.join(block((0, -.07, .06), (.04, .1, .18), 'polymer', w))
    bevel = .007 if not detail else 0
    mesh.join(block((0, -.09, .02), (.034, .10, .045), 'polymer', w, bevel, turn(X, .25)), block((0, -.09, .22), (.034, .10, .045), 'polymer', w, bevel), block((.07, .035, .14), (.05, .09, .16), 'polymer', w, bevel))
    if not detail:
        mesh.join(tube((.07, .045, .22), (.07, .045, .25), .024, 10, 'metal', w), block((.07, .045, .251), (.03, .03, .003), 'lens', w), block((0, -.058, -.12), (.06, .03, .16), 'pouch', w, .01),
                  *[loft([((0, 0, z - .012), X * .054, Y * .054), ((0, 0, z + .012), X * .054, Y * .054)], 14, 'polymer', w, caps=(True, True)) for z in (-.3, .3)])
    return mesh


def missile_launcher(detail):
    """Launch tube of a guided missile with thick ends and a large sight. Its grips are where the light launcher has them."""
    w = WEAPON; mesh = Mesh(); rings = [(-.62, .086), (-.54, .086), (-.53, .064), (.55, .064), (.56, .086), (.66, .086)]
    if detail == 2: rings = [(-.62, .072), (.66, .072)]
    mesh.join(loft([((0, 0, z), X * r, Y * r) for z, r in rings], (12, 8, 5)[detail], 'paint', w, caps=(True, True), crease=40))
    if detail == 2: return mesh.join(block((.10, .02, .16), (.10, .15, .22), 'polymer', w), block((0, -.10, .12), (.04, .10, .26), 'polymer', w))
    bevel = .008 if not detail else 0
    mesh.join(block((0, -.105, .02), (.034, .10, .045), 'polymer', w, bevel, turn(X, .25)), block((0, -.105, .22), (.034, .10, .045), 'polymer', w, bevel), block((.105, .02, .17), (.10, .15, .22), 'polymer', w, bevel))
    if not detail:
        mesh.join(tube((.105, .045, .28), (.105, .045, .33), .038, 9, 'metal', w), block((.105, .045, .331), (.044, .044, .003), 'lens', w), tube((.105, -.025, .28), (.105, -.025, .30), .02, 10, 'metal', w),
                  tube((.105, .045, .06), (.105, .045, .0), .024, 10, 'polymer', w), block((0, -.075, -.16), (.075, .03, .18), 'pouch', w, .01),
                  *[loft([((0, 0, z - .014), X * .069, Y * .069), ((0, 0, z + .014), X * .069, Y * .069)], 9, 'polymer', w, caps=(True, True)) for z in (-.32, .40)])
    return mesh


def seeker_launcher(detail):
    """Long thin tube of a missile for the air, with a round battery ahead of the grip and a flat aerial that folds out."""
    w = WEAPON; mesh = Mesh(); rings = [(-.60, .056), (-.55, .056), (-.54, .043), (.76, .043), (.77, .058), (.86, .058)]
    if detail == 2: rings = [(-.60, .050), (.86, .050)]
    mesh.join(loft([((0, 0, z), X * r, Y * r) for z, r in rings], (12, 7, 5)[detail], 'paint', w, caps=(True, True), crease=40))
    if detail == 2: return mesh.join(block((0, -.09, .14), (.05, .12, .26), 'polymer', w), block((.10, .03, .36), (.14, .10, .02), 'polymer', w))
    bevel = .008 if not detail else 0
    mesh.join(block((0, -.075, .10), (.060, .070, .30), 'polymer', w, bevel), block((0, -.118, .02), (.034, .085, .045), 'polymer', w, bevel, turn(X, .25)), block((0, -.118, .22), (.034, .085, .045), 'polymer', w, bevel),
              tube((0, -.060, .33), (0, -.155, .33), .040, (10, 6)[detail], 'metal', w), block((.115, .035, .36), (.15, .11, .016), 'polymer', w, bevel * .5))
    if not detail:
        mesh.join(block((.115, .035, .369), (.11, .012, .004), 'metal', w), block((.115, .035, .370), (.012, .08, .004), 'metal', w), tube((.055, .062, .02), (.055, .062, .30), .009, 6, 'metal', w),
                  block((.055, .080, .30), (.03, .04, .012), 'metal', w), block((.055, .080, .02), (.03, .04, .012), 'metal', w),
                  *[loft([((0, 0, z - .012), X * .048, Y * .048), ((0, 0, z + .012), X * .048, Y * .048)], 10, 'polymer', w, caps=(True, True)) for z in (-.30, .56)])
    return mesh


def mortar(detail):
    """Light infantry mortar: tube, base plate, bipod and sight. It stands on the ground at y = 0."""
    w = WEAPON; mesh = Mesh(); sides = (14, 7, 5)[detail]; along = unit((0, 1.18, .62)); foot = np.array((0, .05, -.26))
    end = foot + along * 1.02; first = X; second = np.cross(along, X)
    rings = [(0, .05), (.06, .05), (.07, .042), (.95, .042), (.96, .049), (1.02, .049)]
    if detail: rings = rings[1::2]
    mesh.join(loft([(foot + along * a, first * r, second * r) for a, r in rings], sides, 'paint', w, caps=(True, True), crease=40),
              tube((0, .0, -.27), (0, .035, -.27), .20, (12, 7, 6)[detail], 'metal', w, .15))
    head = foot + along * .66
    for side in (-1, 1): mesh.join(tube(head + (side * .03, -.02, .03), (side * .26, .01, .47), .013, (7, 4, 3)[detail], 'metal', w))
    if detail < 2:
        mesh.join(block(head + (0, -.005, .02), (.14, .05, .09), 'metal', w, .01 if not detail else 0), tube((-.17, .2, .33), (.17, .2, .33), .008, (6, 3)[detail], 'metal', w),
                  block(head + (.095, .06, .0), (.045, .09, .06), 'polymer', w, .008 if not detail else 0))
    if not detail: mesh.join(tube(head + (.095, .10, .02), head + (.095, .10, .07), .018, 9, 'metal', w), tube(head + (0, -.03, .04), head + (0, -.24, .10), .016, 8, 'metal', w))
    return mesh


def fallen_mortar(detail):
    """The mortar in its parts on the ground at y = 0: the tube on its side with the bipod folded along it, the base plate in front of it."""
    w = WEAPON; mesh = Mesh()
    mesh.join(tube((0, .05, -.45), (0, .05, .57), .049, (14, 7, 5)[detail], 'paint', w),
              tube((.10, 0, -.72), (.10, .035, -.72), .20, (12, 7, 6)[detail], 'metal', w, .15), block((0, .05, .21), (.14, .09, .05), 'metal', w, .01 if not detail else 0))
    for side in (-1, 1): mesh.join(tube((side * .075, .03, .20), (side * .11, .015, -.36), .013, (7, 4, 3)[detail], 'metal', w))
    return mesh


def medical_case(detail, w=WEAPON):
    """A case with a handle on top. It takes the place of a weapon, because the medic has none."""
    mesh = block((0, -.175, -.008), (.15, .22, .36), 'paint', w, .02 if not detail else 0)
    if detail < 2:
        mesh.join(tube((0, -.035, -.075), (0, -.035, .06), .014, (8, 4)[detail], 'polymer', w), *(tube((0, -.07, z), (0, -.03, z), .009, (6, 3)[detail], 'polymer', w) for z in (-.072, .057)))
        mesh.join(cross((.076, -.18, -.008), .065, Z, Y, w, detail), cross((-.076, -.18, -.008), .065, Z, Y, w, detail))
    if not detail: mesh.join(block((0, -.125, -.008), (.156, .012, .366), 'steel', w, 0), *(block((.078, -.115, z), (.012, .04, .03), 'steel', w, 0) for z in (-.12, .10)))
    return mesh


WEAPONS = dict(rifle=rifle, carbine=carbine, machine_gun=machine_gun, launcher=launcher, mortar=mortar, missile_launcher=missile_launcher, seeker_launcher=seeker_launcher, medical_case=medical_case,
               scoped_carbine=scoped_carbine, marksman_rifle=marksman_rifle, submachine_gun=submachine_gun)
# Grip of the left hand and the end of the barrel, in the frame of the weapon.
GRIPS = dict(rifle=((0, .012, .255), (0, .068, .52)), carbine=((0, .012, .235), (0, .068, .40)), machine_gun=((0, .01, .30), (0, .072, .76)), launcher=((0, -.09, .22), (0, 0, .53)),
             missile_launcher=((0, -.105, .22), (0, 0, .66)), seeker_launcher=((0, -.118, .22), (0, 0, .86)), medical_case=((0, -.035, .07), (0, 0, .18)), scoped_carbine=((0, .012, .235), (0, .068, .60)),
             marksman_rifle=((0, .012, .275), (0, .066, .94)), submachine_gun=((0, .012, .225), (0, .062, .36)))
# The figures of each squad: role, weapon.
SQUADS = dict(rifle_squad=(('leader', 'carbine'), ('gunner', 'machine_gun'), ('rifleman', 'rifle'), ('launcher', 'rifle')),
              combat_engineer=(('leader', 'carbine'), ('engineer', 'carbine'), ('engineer', 'rifle'), ('engineer', 'carbine')),
              machine_gun_team=(('gunner', 'machine_gun'), ('leader', 'carbine'), ('loader', 'carbine')),
              anti_tank_team=(('missile_gunner', 'carbine'), ('missile_loader', 'carbine')),
              mortar_team=(('mortar_gunner', 'carbine'), ('mortar_loader', 'carbine'), ('leader', 'carbine')),
              # The second figure is the soldier whom the medic pulls away and treats.
              field_medic=(('medic', 'medical_case'), ('wounded', 'rifle')),
              recon_team=(('observer', 'scoped_carbine'), ('signaller', 'carbine')),
              marksman_team=(('marksman', 'marksman_rifle'), ('spotter', 'carbine')),
              assault_squad=(('assault_leader', 'submachine_gun'), ('breacher', 'submachine_gun'), ('assault', 'submachine_gun'), ('breacher', 'submachine_gun')),
              drone_team=(('drone_pilot', 'carbine'), ('drone_carrier', 'carbine'), ('drone_carrier', 'carbine')),
              air_defence_team=(('air_gunner', 'carbine'), ('air_loader', 'carbine')))


# Soldiers with heavy armour and a visor.
ASSAULT = ('assault_leader', 'breacher', 'assault')


def figure(role, weapon, detail, engineers=False):
    """One soldier with the equipment of a role. The weapon stays in its own frame; the pose puts it into the hands."""
    engineer = engineers or role == 'engineer'
    head = field_hat(detail) if role in ('observer', 'signaller') else camouflage_hood(detail) if role == 'marksman' else helmet(detail).join(visor(detail) if role in ASSAULT else viewer(detail) if role == 'drone_pilot' else goggles(detail, not engineer))
    parts = dict(body=body(detail), helmet=head, vest=vest(detail).join(assault_armour(detail)) if role in ASSAULT else vest(detail), team=team_marks(detail),
                 pouches=pouches(detail, role), backpack=backpack(detail, 'engineer' if engineer and role != 'leader' else role), weapon=WEAPONS[weapon](detail))
    return parts
