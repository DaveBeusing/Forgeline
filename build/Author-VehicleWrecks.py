"""Build the wrecks of vehicles from the parts of the intact ones.

Every vehicle gets a burnt-out shell on bare rims, with a smaller form for the distance. Every vehicle with a turret also gets a
wreck that stands with open hatches and one that has lost its turret, and tracked ones a wreck beside a track that has come off.
Requires NumPy. Run it again after a kit of a vehicle has changed:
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
TRUCKS = ('cargo_truck', 'supply_truck', 'troop_truck', 'jamming_vehicle')
# Paint burns off. What is left looks like bare dark steel.
PAINT, STEEL, SOOT = 0, 7, 2
# Canvas and load burn away, and missiles go off.
GONE = ('bed_cover', 'cargo_strap', 'missile_1', 'missile_2', 'missile_3', 'missile_4')
# In a shell nothing else keeps its colour either. Fittings are darker than plates, and glass has left black holes.
CHARRED = {1: 9, 4: SOOT, 5: 9, 6: 9, 10: SOOT, 11: 9, 12: SOOT, 13: SOOT, 14: 9}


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


def recoloured(mesh, fields):
    """Moves surfaces to other fields of the shared picture."""
    for i, uv in enumerate(mesh.uvs):
        u, v = float(uv[0]), float(uv[1])
        old = int(u*4)+4*int(v*4)
        new = fields.get(old, old)
        mesh.uvs[i] = np.array([u+(new % 4-old % 4)*.25, v+(new//4-old//4)*.25])
    return mesh


def burnt(mesh):
    """Moves everything painted to the field of bare steel in the shared picture."""
    return recoloured(mesh, {PAINT: STEEL})


def top(mesh, x, z):
    """The highest surface above a point of the ground, or None."""
    corners = np.asarray(mesh.positions, float)[np.asarray(mesh.indices).reshape(-1, 3)]
    a, b, c = corners[:, 0], corners[:, 1]-corners[:, 0], corners[:, 2]-corners[:, 0]
    area = b[:, 0]*c[:, 2]-b[:, 2]*c[:, 0]
    flat = np.abs(area) > 1e-9
    a, b, c, area = a[flat], b[flat], c[flat], area[flat]
    u = ((x-a[:, 0])*c[:, 2]-(z-a[:, 2])*c[:, 0])/area
    v = ((z-a[:, 2])*b[:, 0]-(x-a[:, 0])*b[:, 2])/area
    inside = (u >= 0) & (v >= 0) & (u+v <= 1)
    return float((a[:, 1]+u*b[:, 1]+v*c[:, 1])[inside].max()) if inside.any() else None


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

    def shell(self, level):
        hull, _, _ = tank.chassis(self.kit, level)
        gun, _, _ = tank.turret(self.kit, level)
        return self.metres(hull), self.metres(gun)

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
        self.pivot = (np.array([socket[k] for k in 'xyz'])*self.scale+self.middle if socket else
                      np.mean(body.positions, axis=0) if body.positions else self.middle)
        self.track = self.kit['tracks']['x'] if 'tracks' in self.kit else None
        self.rear = -self.scale[2]*.45

    def parts(self, module):
        return module.get('parts', self.shared.get(module.get('source'), []))

    def modules(self, names, skip=()):
        mesh = tank.Mesh()
        for module in self.kit['modules']:
            if module['name'] not in names or module['name'] in skip: continue
            for part in self.parts(module): mesh.merge(support.component(part, 1))
        return mesh

    def shell(self, level):
        """Hull and turret after a long fire: no tyres, canvas, load or aerials, and everything that could swing hangs open."""
        hull, gun = tank.Mesh(), tank.Mesh()
        wheel = 0
        for module in self.kit['modules']:
            name = module['name']
            if name not in self.kit['intactModules'] or name.startswith(GONE) or name[:8] == 'antenna_' and name[8:].isdigit(): continue
            mesh, parts = tank.Mesh(), self.parts(module)
            if name.startswith('wheel_'):
                # Only the rim is left of a wheel.
                rims = [part for part in parts if part['kind'] != 'lugs' and part['cell'] != SOOT]
                # The far form of a wheel is one cylinder.
                parts = rims if level < 2 else [dict(part, radius=max(rim.get('radius', 0) for rim in rims)) for part in parts if part['kind'] == 'wheel' and level in part.get('lods', [level])][:1]
            # Of a tilt only the hoops are left, which the intact truck shows from close up alone.
            detail = 0 if name == 'bed_hoops' and level == 1 else level
            for part in parts: mesh.merge(support.component(part, detail))
            if not mesh.positions: continue
            motion = self.kit['motions'].get(name) or next((m for key, m in self.kit['motions'].items() if key == name.replace('commander_lid', 'commander_hatch')), None)
            if name.startswith('wheel_'):
                middle = (np.min(mesh.positions, axis=0)+np.max(mesh.positions, axis=0))/2
                turned(mesh, middle, roll=(0, 9, -6, 4, -11)[wheel % 5])
                wheel += 1
            elif name.startswith('cargo_pallet'):
                # The load has burnt down.
                base = lowest(mesh)
                mesh.positions = [np.array([p[0], base+(p[1]-base)*.45, p[2]]) for p in mesh.positions]
                recoloured(mesh, {cell: SOOT for cell in range(16)})
            elif name.startswith('antenna_'):
                # The mast has bent in the heat.
                turned(mesh, (0, *np.min([p for p in self.positions('antenna_mast', level)], axis=0)[1:]), pitch=-24, roll=14)
            elif motion and motion['kind'] == 'gate':
                turned(mesh, motion['pivot'], yaw=70 if motion['pivot'][0] < 0 else -55)
            elif motion and motion['kind'] == 'hatch':
                x, y, z = motion['pivot']
                turned(mesh, (x, y, z), pitch=-100)
                hole = tank.Mesh(); hole.cylinder([x, y-.02, z+.3], [x, y+.03, z+.3], .25, SOOT, 8); mesh.merge(hole)
            (gun if name in (self.kit.get('turretModules') or ()) else hull).merge(mesh)
        return hull, gun

    def positions(self, name, level):
        mesh = tank.Mesh()
        for module in self.kit['modules']:
            if module['name'] == name:
                for part in self.parts(module): mesh.merge(support.component(part, level))
        return mesh.positions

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


def shell(vehicle, level, lean, settle=None):
    """What is left after a long fire. The vehicle has sunk onto its rims, and its gun has lost its strength."""
    hull, gun = vehicle.shell(level)
    hole = (0, -.34*vehicle.scale[2]) if vehicle.track or not gun.positions else (0, .3*vehicle.scale[2])
    height = top(hull, *hole)
    if height is not None:
        radius = .17*vehicle.scale[0]
        hull.cylinder([hole[0], height-.1, hole[1]], [hole[0], height+.02, hole[1]], radius, SOOT, 9 if level < 2 else 6)
        for k in range(6 if level < 2 else 0):
            # Torn plates around the place where the fire broke through.
            plate = tank.Mesh(); plate.box([-.2, 0, -.015], [.2, .16+.07*(k % 3), .015], STEEL)
            angle = 60*k+15
            hull.merge(turned(plate, (0, 0, 0), yaw=angle, pitch=34, move=(hole[0]+math.sin(math.radians(angle))*radius, height, hole[1]+math.cos(math.radians(angle))*radius)))
    if gun.positions:
        turned(gun, vehicle.pivot, yaw=9*lean, pitch=2, move=(0, -.03, 0))
        base = vehicle.pivot[2]+.18*vehicle.scale[2]
        gun.positions = [p-np.array([0, .03*max(0, p[2]-base)**2, 0]) for p in gun.positions]
    hull.merge(gun)
    mesh = turned(hull, (0, 0, 0), roll=2.6*lean, pitch=-1.4)
    # All forms of a shell stand equally high.
    settle = -lowest(mesh)-.05 if settle is None else settle
    mesh.positions = [(p+np.array([0, settle, 0])-vehicle.middle)/vehicle.scale for p in mesh.positions]
    mesh.normals = [(n*vehicle.scale)/np.linalg.norm(n*vehicle.scale) for n in mesh.normals]
    return recoloured(burnt(mesh), CHARRED), settle


def author(family, update):
    vehicle = Tank() if family == 'main_battle_tank' else Support(family)
    report = {}
    material = [f'material.directorate.unit.{family}']
    lean = 1 if (FAMILIES+TRUCKS).index(family) % 2 else -1
    settle = None
    for name, level in (('wreck', 1), ('wreck_lod1', 2)):
        path = SOURCE/'sources/wrecks'/f'{family}_{name}.gltf'
        mesh, settle = shell(vehicle, level, lean, settle)
        report[name] = mesh.export(path)['triangles']
        if update:
            record = dict(id=f'unit.directorate.{family}.{name.replace("_", ".")}', type='mesh', source=(Path('..')/path.relative_to(SOURCE)).as_posix(),
                          materialReferences=material)
            if level == 1:
                record['lods'] = [dict(level=1, assetId=f'unit.directorate.{family}.wreck.lod1', maxDistance=140)]
            (vehicle.folder/f'{family}_{name}.asset.json').write_text(json.dumps(record, indent=2)+'\n', encoding='utf-8', newline='\n')
    if family in TRUCKS:
        print(family, json.dumps(report))
        return
    for shape in ('wreck_open', 'wreck_turret') + (('wreck_track',) if vehicle.track else ()):
        path = SOURCE/'sources/wrecks'/f'{family}_{shape}.gltf'
        report[shape] = wreck(vehicle, shape).export(path)['triangles']
        if update:
            record = dict(id=f'unit.directorate.{family}.{shape}', type='mesh', source=(Path('..')/path.relative_to(SOURCE)).as_posix(),
                          materialReferences=material)
            (vehicle.folder/f'{family}_{shape}.asset.json').write_text(json.dumps(record, indent=2)+'\n', encoding='utf-8', newline='\n')
    print(family, json.dumps(report))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--family', choices=FAMILIES+TRUCKS, action='append')
    parser.add_argument('--update-metadata', action='store_true')
    args = parser.parse_args()
    for family in args.family or FAMILIES+TRUCKS:
        author(family, args.update_metadata)
