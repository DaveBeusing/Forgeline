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


def disc(mesh, part, lod):
    """What is left of fast blades for the eye: a flat ring with two faces."""
    pivot, sideways, sides = np.asarray(part['pivot'], float), part.get('sideways', False), part['sides'][lod]
    up = np.array([1., 0, 0]) if sideways else np.array([0, 1., 0])
    for k in range(sides):
        a, b = 2*np.pi*k/sides, 2*np.pi*(k+1)/sides
        droop = -part.get('droop', 0)
        points = turned([(part['inner'], 0, 0), (part['radius'], droop, 0)], a, sideways)+turned([(part['radius'], droop, 0), (part['inner'], 0, 0)], b, sideways)
        for way in (up, -up): mesh.face([p+pivot for p in points], part['cell'], way)


def draw(mesh, part, lod):
    dict(shell=shell, rotor=rotor, disc=disc)[part['kind']](mesh, part, lod)
