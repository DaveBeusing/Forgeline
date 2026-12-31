"""Curved hulls and rotors for the aircraft among the unit kits. Coordinates are metres as in the kits."""
import numpy as np


def quad(mesh, points, normals, cell, chart):
    """Four corners with a normal each. The chart is a quarter of the cell, so that every piece shows one plate."""
    row, column = divmod(cell, 4)
    corner = np.array([column, row])*.25+.018+np.array(chart)*.107
    first = len(mesh.positions)
    facing = np.cross(points[1]-points[0], points[2]-points[0])
    if np.linalg.norm(facing) < 1e-12: facing = np.cross(points[2]-points[0], points[3]-points[0])
    order = (0, 1, 2, 3) if np.dot(facing, sum(normals)) >= 0 else (3, 2, 1, 0)
    for k in order:
        mesh.positions.append(np.asarray(points[k], float)); mesh.normals.append(normals[k]/np.linalg.norm(normals[k]))
        mesh.uvs.append(corner+np.array([(0, 0), (1, 0), (1, 1), (0, 1)][k])*.107)
    for triangle in ((0, 1, 2), (0, 2, 3)):
        a, b, c = (mesh.positions[first+i] for i in triangle)
        if np.linalg.norm(np.cross(b-a, c-a)) > 1e-9: mesh.indices.extend(first+i for i in triangle)


def shell(mesh, part, lod):
    """A round body along Z. A section has its place, half its width, bottom, top and how angular it is (2 is an ellipse)."""
    sections = [s for i, s in enumerate(part['sections']) if lod < 2 or i not in part.get('fine', [])]
    kept = [i for i in range(len(part['sections'])) if lod < 2 or i not in part.get('fine', [])]
    sides = part['sides'][lod]
    def place(section, angle):
        z, half, bottom, top, power = section
        across, up = np.sin(angle), np.cos(angle)
        round_ = lambda v: np.sign(v)*abs(v)**(2/power)
        return np.array([part.get('x', 0)+half*round_(across), (bottom+top)/2+(top-bottom)/2*round_(up), z])
    angles = [2*np.pi*(k+.5)/sides for k in range(sides)]
    rings = [[place(s, a) for a in angles] for s in sections]
    middles = [np.array([part.get('x', 0), (s[2]+s[3])/2, s[0]]) for s in sections]
    def normal(i, k):
        along = rings[min(i+1, len(rings)-1)][k]-rings[max(i-1, 0)][k]
        around = rings[i][(k+1) % sides]-rings[i][k-1]
        n = np.cross(around, along)
        return n if np.dot(n, rings[i][k]-middles[i]) >= 0 else -n
    for i in range(len(rings)-1):
        for k in range(sides):
            j = (k+1) % sides
            angle = np.degrees(2*np.pi*(k+1)/sides)
            angle = min(angle, 360-angle)
            cell = part['cell']
            for first, last, low, high, other in part.get('glass', []):
                if first <= kept[i] < last and low <= angle <= high: cell = other
            quad(mesh, [rings[i][k], rings[i][j], rings[i+1][j], rings[i+1][k]], [normal(i, k), normal(i, j), normal(i+1, j), normal(i+1, k)], cell, (k % 2, i % 2))
    for ring, way in ((rings[0], rings[0][0][2]-rings[1][0][2]), (rings[-1], rings[-1][0][2]-rings[-2][0][2])):
        mesh.face(ring, part.get('endCell', part['cell']), [0, 0, way])


def turned(points, angle, sideways):
    """Turns a part of a rotor around its axis, which goes up or, for a tail rotor, to the side."""
    c, s = np.cos(angle), np.sin(angle)
    return [np.array([p[1], p[0]*c-p[2]*s, p[0]*s+p[2]*c]) if sideways else np.array([p[0]*c+p[2]*s, p[1], p[2]*c-p[0]*s]) for p in points]


def rotor(mesh, part, lod):
    """The blades of a rotor. They hang down a little at their tips."""
    pivot, sideways = np.asarray(part['pivot'], float), part.get('sideways', False)
    root, tip, chord, thick, droop = part['root'], part['tip'], part['chord'], part['thickness'], part.get('droop', 0)
    joints = np.linspace(root, tip, [4, 3, 2][lod])
    for blade in range(part['blades']):
        angle = 2*np.pi*(blade+part.get('phase', .5))/part['blades']
        rings = []
        for r in joints:
            share = (r-root)/(tip-root)
            half, up = chord/2*(1-.25*share**3), -droop*share*share
            lift = thick*(1-.5*share)
            # Flat below, highest in the front third.
            rings.append([(r, up, -half*1.2), (r, up+lift*.4, -half*.2), (r, up+lift, half*.45), (r, up, half*.8)])
        for a, b in zip(rings, rings[1:]):
            middle = np.mean(turned(a+b, angle, sideways), axis=0)
            for k in range(4):
                points = turned([a[k], a[(k+1) % 4], b[(k+1) % 4], b[k]], angle, sideways)
                mesh.face([p+pivot for p in points], part['cell'], np.mean(points, axis=0)-middle)
        for ring, way in ((rings[0], -1), (rings[-1], 1)):
            outward = turned([(way, 0, 0)], angle, sideways)[0]
            mesh.face([p+pivot for p in turned(ring, angle, sideways)], part.get('tipCell', part['cell']) if way > 0 else part['cell'], outward)


def wing(mesh, part, lod):
    """A wing or a fin from its root to its tip. Each end has the place of its front edge, its depth and its thickness."""
    ends = [(np.array(end[:3], float), end[3], end[4]) for end in (part['root'], part['tip'])]
    along = ends[1][0]-ends[0][0]
    up = np.cross([along[0], along[1], 0], [0, 0, 1])
    up /= np.linalg.norm(up)
    if up[1] < -1e-6 or abs(up[1]) <= 1e-6 and up[0] < 0: up = -up
    # Share of the depth behind the front edge and height of both sides. It is thickest in the front third.
    shape = [[(0, 0), (.06, .5), (.3, 1), (.65, .72), (1, .06)], [(0, 0), (.3, 1), (.7, .62), (1, .06)], [(0, .1), (.35, 1), (1, .1)]][lod]
    ring = [(a, h) for a, h in shape]+[(a, -h*.7) for a, h in reversed(shape[1:] if shape[0][1] == 0 else shape)]
    place = lambda end, point: end[0]+up*end[2]*.5*point[1]-np.array([0, 0, end[1]*point[0]])
    rings = [[place(end, point) for point in ring] for end in ends]
    count, normals = len(ring), []
    for k in range(count):
        # The rear edge is sharp, everything else is round.
        n = np.cross(rings[0][(k+1) % count]-rings[0][k-1], along)
        normals.append(n if np.dot(n, up*(ring[k][1] or 0)-np.array([0, 0, ring[k][0]-.4])) >= 0 else -n)
    joints = part.get('joints', [3, 2, 1])[lod]
    for j in range(joints):
        a, b = ([p+(q-p)*t for p, q in zip(*rings)] for t in (j/joints, (j+1)/joints))
        for k in range(count):
            i = (k+1) % count
            quad(mesh, [a[k], a[i], b[i], b[k]], [normals[k], normals[i], normals[i], normals[k]], part.get('lowCell', part['cell']) if ring[k][1] < 0 and ring[i][1] < 0 else part['cell'], (k % 2, j % 2))
    for ring_, way, cell in ((rings[0], -1, part['cell']), (rings[1], 1, part.get('tipCell', part['cell']))):
        mesh.face(ring_, cell, along*way)


def draw(mesh, part, lod):
    dict(shell=shell, rotor=rotor, wing=wing)[part['kind']](mesh, part, lod)
