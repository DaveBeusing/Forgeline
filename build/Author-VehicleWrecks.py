"""Build the wrecks of armoured vehicles from the parts of the intact ones.

Every vehicle with a turret gets a wreck that stands with open hatches and one that has lost its turret. Tracked ones also get
a wreck beside a track that has come off. Requires NumPy. Run it again after a kit of a vehicle has changed:
python build/Author-VehicleWrecks.py --update-metadata
"""
import argparse
import importlib.util
import json
import math
from pathlib import Path
import numpy as np


def load(name, file):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name(file))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


support = load('combat_support', 'Author-CombatSupportUnits.py')
tank = support.geometry
SOURCE = support.SOURCE
FAMILIES = ('main_battle_tank', 'light_tank', 'assault_tank', 'flak_tank', 'infantry_fighting_vehicle', 'self_propelled_artillery',
            'air_defence_launcher', 'armoured_carrier', 'missile_carrier', 'patrol_vehicle', 'scout_vehicle')
# Paint burns off. What is left looks like bare dark steel.
PAINT, STEEL, SOOT = 0, 7, 2


def turned(mesh, pivot, yaw=0, pitch=0, roll=0, move=(0, 0, 0)):
    """Turns a part around a point: roll around +z, then pitch around +x, then yaw around +y. Angles are degrees."""
    a, b, c = (math.radians(v) for v in (yaw, pitch, roll))
    y = np.array([[math.cos(a), 0, math.sin(a)], [0, 1, 0], [-math.sin(a), 0, math.cos(a)]])
    x = np.array([[1, 0, 0], [0, math.cos(b), -math.sin(b)], [0, math.sin(b), math.cos(b)]])
    z = np.array([[math.cos(c), -math.sin(c), 0], [math.sin(c), math.cos(c), 0], [0, 0, 1]])
    rotation, pivot, move = y@x@z, np.asarray(pivot, float), np.asarray(move, float)
    mesh.positions = [rotation@(p-pivot)+pivot+move for p in mesh.positions]
    mesh.normals = [rotation@n for n in mesh.normals]
    return mesh


def lowest(mesh):
    return min(p[1] for p in mesh.positions)


def burnt(mesh):
    """Moves everything painted to the field of bare steel in the shared picture."""
    for i, uv in enumerate(mesh.uvs):
        u, v = float(uv[0]), float(uv[1])
        if int(u*4)+4*int(v*4) == PAINT:
            mesh.uvs[i] = np.array([u+(STEEL % 4)*.25, v+(STEEL//4)*.25])
    return mesh


class Tank:
    """The main battle tank has a kit and an exporter of its own, in shares of its size."""
    def __init__(self):
        self.kit = json.loads((SOURCE/'authoring/main_battle_tank.kit.json').read_text())
        self.folder = SOURCE/'vehicles'
        self.scale, self.middle = tank.SCALE, tank.MIDDLE
        self.pivot = np.array([0, .05, 0])*self.scale+self.middle
        self.track = [v*self.scale[0] for v in self.kit['tracks']['xRange']]
        self.rear = min(p[0] for p in self.kit['tracks']['outerProfile'])*self.scale[2]

    def metres(self, mesh):
        mesh.positions = [p*self.scale+self.middle for p in mesh.positions]
        mesh.normals = [(n/self.scale)/np.linalg.norm(n/self.scale) for n in mesh.normals]
        return mesh

    def hull(self, shed):
        whole = tank.Mesh.belt
        if shed: tank.Mesh.belt = lambda mesh, profile, x0, x1, inset: None if x1 > 0 else whole(mesh, profile, x0, x1, inset)
        try: mesh, _, _ = tank.chassis(self.kit, 1)
        finally: tank.Mesh.belt = whole
        return self.metres(mesh)

    def turret(self):
        mesh, _, _ = tank.turret(self.kit, 1)
        x, y, z, r = self.kit['turret']['lid']
        mesh = self.metres(mesh)
        # The lid stands upright behind its hole. The kit has it in metres.
        mesh.box([x-r, y, z-r-.05], [x+r, y+r*2, z-r], 15)
        mesh.cylinder([x, y-.02, z], [x, y+.03, z], r*.9, SOOT, 8)
        return mesh


class Support:
    def __init__(self, family):
        self.kit = json.loads((SOURCE/'authoring'/f'{family}.kit.json').read_text(encoding='utf-8'))
        self.shared = json.loads((SOURCE/'authoring/combat_support.modules.json').read_text(encoding='utf-8'))['modules']
        self.folder = SOURCE/support.FOLDERS[family]
        self.scale = np.asarray(self.kit['gameScaleMeters'], float)
        self.middle = np.array([0, self.kit['heightOffsetMeters'], 0], float)
        socket = next(s for s in self.kit['sockets'] if s['name'] == 'turret_pivot') if any(s['name'] == 'turret_pivot' for s in self.kit['sockets']) else None
        body = self.modules(self.kit['turretModules'])
        self.pivot = np.array([socket[k] for k in 'xyz'])*self.scale+self.middle if socket else np.mean(body.positions, axis=0)
        self.track = self.kit['tracks']['x'] if 'tracks' in self.kit else None
        self.rear = -self.scale[2]*.45

    def modules(self, names, skip=()):
        mesh = tank.Mesh()
        for module in self.kit['modules']:
            if module['name'] not in names or module['name'] in skip: continue
            for part in module.get('parts', self.shared.get(module.get('source'), [])): mesh.merge(support.component(part, 1))
        return mesh

    def hull(self, shed):
        return self.modules(self.kit['chassisModules'], ('track_1',) if shed else ())

    def turret(self):
        mesh = self.modules(self.kit['turretModules'])
        hatch = self.kit['motions'].get('commander_hatch')
        if hatch:
            x, y, z = hatch['pivot']
            plate = tank.Mesh(); plate.box([x-.28, y, z-.05], [x+.28, y+.56, z], 15); mesh.merge(plate)
            hole = tank.Mesh(); hole.cylinder([x, y-.02, z+.3], [x, y+.03, z+.3], .25, SOOT, 8); mesh.merge(hole)
        return mesh


def lying_track(vehicle):
    """The track has run off to the rear and lies there in a slight bend."""
    mesh = tank.Mesh()
    inner, outer = vehicle.track
    width, z, x, turn = outer-inner, vehicle.rear*.2, outer+.35, math.radians(4)
    for i in range(18):
        link = tank.Mesh(); link.box([-width/2, 0, -.13], [width/2, .07+.03*(i % 2), .13], SOOT)
        angle = turn*i
        mesh.merge(turned(link, (0, 0, 0), yaw=math.degrees(-angle), roll=3*(-1)**i, move=(x+width/2, .01+.05*max(0, math.sin(i*.7)), z)))
        z -= .3*math.cos(angle); x += .3*math.sin(angle)
    return mesh


def wreck(vehicle, shape):
    side = vehicle.scale[0]/2
    mesh = turned(vehicle.hull(shape == 'wreck_track'), (0, 0, 0), roll={'wreck_open': 1.5, 'wreck_turret': -1.5, 'wreck_track': -3.5}[shape], pitch=1)
    settle = -lowest(mesh)-.06
    mesh.positions = [p+np.array([0, settle, 0]) for p in mesh.positions]
    turret = vehicle.turret()
    if shape == 'wreck_turret':
        ring = min(vehicle.scale[0]*.24, .35*(max(p[0] for p in turret.positions)-min(p[0] for p in turret.positions)))
        mesh.cylinder([vehicle.pivot[0], vehicle.pivot[1]-.1, vehicle.pivot[2]], [vehicle.pivot[0], vehicle.pivot[1]+.05, vehicle.pivot[2]], ring, SOOT, 12)
        for k in range(5):
            # Torn plates around the hole.
            plate = tank.Mesh(); plate.box([-.16, 0, -.02], [.16, .24+.05*(k % 3), .02], STEEL)
            angle = 72*k+20
            mesh.merge(turned(plate, (0, 0, 0), yaw=angle, pitch=25, move=vehicle.pivot+np.array([math.sin(math.radians(angle))*ring, .02, math.cos(math.radians(angle))*ring])))
        turned(turret, vehicle.pivot, yaw=62, pitch=-8, roll=158)
        reach = min(p[0] for p in turret.positions)
        turret.positions = [p+np.array([side+.45-reach, -lowest(turret)-.08, -vehicle.scale[2]*.12]) for p in turret.positions]
    else:
        turned(turret, vehicle.pivot, yaw=38 if shape == 'wreck_open' else -24, pitch=3, move=(0, settle-.04, 0))
    mesh.merge(turret)
    if shape == 'wreck_track': mesh.merge(lying_track(vehicle))
    mesh.positions = [(p-vehicle.middle)/vehicle.scale for p in mesh.positions]
    mesh.normals = [(n*vehicle.scale)/np.linalg.norm(n*vehicle.scale) for n in mesh.normals]
    return burnt(mesh)


def author(family, update):
    vehicle = Tank() if family == 'main_battle_tank' else Support(family)
    report = {}
    for shape in ('wreck_open', 'wreck_turret') + (('wreck_track',) if vehicle.track else ()):
        path = SOURCE/'sources/wrecks'/f'{family}_{shape}.gltf'
        report[shape] = wreck(vehicle, shape).export(path)['triangles']
        if update:
            record = dict(id=f'unit.directorate.{family}.{shape}', type='mesh', source=(Path('..')/path.relative_to(SOURCE)).as_posix(),
                          materialReferences=[f'material.directorate.unit.{family}'])
            (vehicle.folder/f'{family}_{shape}.asset.json').write_text(json.dumps(record, indent=2)+'\n', encoding='utf-8', newline='\n')
    print(family, json.dumps(report))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--family', choices=FAMILIES, action='append')
    parser.add_argument('--update-metadata', action='store_true')
    args = parser.parse_args()
    for family in args.family or FAMILIES:
        author(family, args.update_metadata)
