"""Moving parts that several vehicles share: tracks with links that really run, antennas and hatches.

All values are metres: y above the ground, +z ahead. A track consists of four straight runs and the wraps around its two
end wheels. The runtime moves every piece by a share of one link and then starts again, so a piece only has to look the
same after one link. That is why every piece holds a whole number of links and an end wheel has one tooth for each.
"""
import math
import numpy as np

# The same length as VehiclePose.LinkMeters.
LINK = .3
HALF_PLATE = .027
PAD = .03


def radius(teeth):
    return teeth*LINK/math.tau


def bottom():
    """Height of the middle of a link that lies on the ground."""
    return HALF_PLATE+PAD


def pieces(spec):
    """Name, motion, pivot, rate, travel and the places (z, y, direction) of the links of every piece of one side."""
    ground = bottom()
    ends = []
    for key in ('front', 'rear'):
        end = spec[key]
        r, turn = radius(end['teeth']), math.tau/end['teeth']
        # The height follows from the slope below the wheel, which has to hold whole links.
        y = ground+math.sin(math.pi-end['links']*turn)*end['slope']-r*math.cos(end['links']*turn)
        ends.append(dict(end, r=r, turn=turn, y=y))
    front, rear = ends
    middle = sum(spec['x'])/2
    if abs(front['y']+front['r']-rear['y']-rear['r']) > 1e-6:
        raise ValueError('Both end wheels must reach the same height')

    def on(end, angle):
        return np.array([end['z']+end['r']*math.sin(angle), end['y']+end['r']*math.cos(angle)])

    def run(name, start, stop):
        way = stop-start
        length = float(np.linalg.norm(way))
        count = max(1, round(length/LINK))
        direction = math.atan2(way[1], way[0])
        places = [(*(start+way*(i+.5)/count), direction) for i in range(count)]
        return dict(name=name, motion='trackRun', pivot=[middle, *((start+stop)/2)[::-1]], rate=direction,
                    travel=length/count, links=places, pitch=length/count)

    def wrap(name, end, first):
        places = [(*on(end, first+(i+.5)*end['turn']), -(first+(i+.5)*end['turn'])) for i in range(end['links'])]
        return dict(name=name, motion='trackWrap', pivot=[middle, end['y'], end['z']], rate=1, travel=end['turn'],
                    links=places, pitch=LINK, end=end)

    leaves = on(front, front['links']*front['turn'])
    comes = on(rear, -rear['links']*rear['turn'])
    down = np.array([leaves[0]-(leaves[1]-ground)/math.tan(math.pi-front['links']*front['turn']), ground])
    up = np.array([comes[0]+(comes[1]-ground)/math.tan(math.pi-rear['links']*rear['turn']), ground])
    return [run('top', on(rear, 0), on(front, 0)), wrap('front_wheel', front, 0), run('front_slope', leaves, down),
            run('ground', down, up), run('rear_slope', up, comes), wrap('rear_wheel', rear, -rear['links']*rear['turn'])]


def block(mesh, x, place, along, out, cell, inside=True):
    """A box in the frame of a link: along its way and out of the loop."""
    z, y, direction = place
    way, outward = np.array([math.cos(direction), math.sin(direction)]), np.array([-math.sin(direction), math.cos(direction)])
    corners = {}
    for i, a in enumerate(along):
        for k, o in enumerate(out):
            q = np.array([z, y])+way*a+outward*o
            for j, side in enumerate(x):
                corners[j, i, k] = np.array([side, q[1], q[0]])
    centre = sum(corners.values())/8
    for axis in range(3):
        for value in (0, 1):
            if axis == 2 and value == 0 and not inside:
                continue
            a, b = [n for n in range(3) if n != axis]
            face = []
            for p, q in ((0, 0), (1, 0), (1, 1), (0, 1)):
                key = [0, 0, 0]
                key[axis], key[a], key[b] = value, p, q
                face.append(corners[tuple(key)])
            mesh.face(face, cell, sum(face)/4-centre)


def draw(mesh, piece, x):
    """Adds the links of one piece, and for a wrap the wheel that turns with them."""
    lo, hi = x
    for place in piece['links']:
        half = piece['pitch']*.45
        block(mesh, (lo, hi), place, (-half, half), (-HALF_PLATE, HALF_PLATE), 7)
        block(mesh, (lo+.03, hi-.03), place, (-half*.62, half*.38), (HALF_PLATE, HALF_PLATE+PAD), 2, inside=False)
    end = piece.get('end')
    if not end:
        return
    teeth, r, middle, width = end['teeth'], end['r']-HALF_PLATE, (lo+hi)/2, hi-lo
    # Everything here repeats with every tooth.
    for side in (-1, 1):
        a, b = sorted((middle+side*width*.30, middle+side*width*.40))
        mesh.cylinder([a, end['y'], end['z']], [b, end['y'], end['z']], r*.84, 7, teeth*2, r*.56)
        for k in range(teeth):
            angle = (k+.5)*end['turn']
            place = (end['z']+r*.45*math.sin(angle), end['y']+r*.45*math.cos(angle), -angle)
            block(mesh, (a+.01, b-.01), place, (-.035, .035), (-r*.25, r*.2), 1)
    mesh.cylinder([lo+.05, end['y'], end['z']], [hi-.05, end['y'], end['z']], r*.24, 15, teeth)


def antenna(mesh, foot, height):
    """A whip on a spring. It bends around its foot."""
    x, y, z = foot
    mesh.cylinder([x, y, z], [x, y+.14, z], .045, 1, 8)
    mesh.cylinder([x, y+.14, z], [x, y+height*.55, z], .019, 7, 5)
    mesh.cylinder([x, y+height*.55, z], [x, y+height, z], .012, 7, 5)


def lid(mesh, middle, radius):
    """The lid of a hatch, hinged at its back edge."""
    x, y, z = middle
    mesh.cylinder([x, y, z], [x, y+.05, z], radius, 15, 12)
    mesh.box([x-radius*.5, y+.05, z+radius*.35], [x+radius*.5, y+.085, z+radius*.45], 1)
    mesh.box([x-radius*.55, y-.01, z-radius*1.12], [x+radius*.55, y+.045, z-radius*.8], 1)
    mesh.cylinder([x, y-.012, z], [x, y, z], radius*.8, 2, 10)
