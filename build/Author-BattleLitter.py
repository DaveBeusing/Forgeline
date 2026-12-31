"""Build the things that lie around after a fight: cartridge cases, crates, equipment of soldiers and parts of vehicles.

Every model is one small group for one place, in metres and flat on the ground. The number behind it is
GroundMark.Variant in the game. Requires NumPy.
python build/Author-BattleLitter.py
"""
import importlib.util
import json
import math
import random
from pathlib import Path


def load(name, file):
    spec = importlib.util.spec_from_file_location(name, Path(__file__).with_name(file))
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


wrecks = load('vehicle_wrecks', 'Author-VehicleWrecks.py')
Mesh, turned = wrecks.tank.Mesh, wrecks.turned
SOURCE = Path(__file__).resolve().parents[1]/'assets/source/world'
# Fields of the shared picture of surfaces.
OLIVE, STEEL, BLACK, SAND, BRASS, BANDAGE, WOOD = 0, 1, 2, 3, 5, 6, 10


def box(size, cell, bevel=0):
    mesh = Mesh()
    x, y, z = size
    mesh.box([-x/2, 0, -z/2], [x/2, y, z/2], cell, bevel)
    return mesh


def crate(length, open_lid):
    """A wooden box with a visible inside."""
    mesh = Mesh()
    width, height, wall = .42, .3, .03
    mesh.box([-length/2, 0, -width/2], [length/2, wall, width/2], WOOD)
    for side in (-1, 1):
        a, b = sorted((side*width/2, side*(width/2-wall)))
        mesh.box([-length/2, 0, a], [length/2, height, b], WOOD)
        a, b = sorted((side*length/2, side*(length/2-wall)))
        mesh.box([a, 0, -width/2], [b, height, width/2], WOOD)
    if open_lid: mesh.merge(turned(box((length, .03, width), WOOD), (0, 0, 0), pitch=-62, move=(0, .12, -width*.85)))
    return mesh


def helmet():
    mesh = Mesh()
    for low, high, radius in ((0, .07, .165), (.07, .13, .145), (.13, .17, .095)):
        mesh.cylinder([0, low, 0], [0, high, 0], radius, OLIVE, 10)
    return mesh


def cases(chance, count, reach):
    mesh = Mesh()
    for _ in range(count):
        angle, far = chance.uniform(0, math.tau), reach*chance.random()**.5
        mesh.merge(turned(box((.035, .03, .13), BRASS), (0, 0, 0), yaw=chance.uniform(0, 360), move=(math.cos(angle)*far, 0, math.sin(angle)*far)))
    return mesh


def casings(chance):
    mesh = cases(chance, 26, 1.1)
    for i in range(4):
        mesh.merge(turned(box((.1, .04, .24), BLACK), (0, 0, 0), yaw=chance.uniform(0, 360), move=(chance.uniform(-.9, .9), 0, chance.uniform(-.9, .9))))
    mesh.merge(turned(box((.2, .2, .34), OLIVE, .01), (0, 0, 0), yaw=30, move=(.75, 0, -.55)))
    mesh.merge(turned(box((.2, .2, .34), OLIVE, .01), (0, 0, 0), yaw=-50, roll=90, move=(-.4, .1, .95)))
    return mesh


def crates(chance):
    mesh = cases(chance, 10, 1)
    mesh.merge(turned(crate(.95, True), (0, 0, 0), yaw=20, move=(-.35, 0, .2)))
    mesh.merge(turned(crate(.8, False), (0, 0, 0), yaw=-65, pitch=90, move=(.75, .21, -.35)))
    tube = Mesh(); tube.cylinder([-.6, .07, 0], [.6, .07, 0], .07, OLIVE, 8, .05)
    mesh.merge(turned(tube, (0, 0, 0), yaw=48, move=(.25, 0, .95)))
    return mesh


def equipment(chance):
    mesh = cases(chance, 6, .9)
    mesh.merge(turned(helmet(), (0, 0, 0), move=(-.55, 0, .35)))
    mesh.merge(turned(helmet(), (0, 0, 0), roll=155, move=(.65, .16, .5)))
    pack = box((.36, .24, .46), OLIVE, .03); pack.box([-.13, .2, -.2], [.13, .29, .1], SAND, .02)
    mesh.merge(turned(pack, (0, 0, 0), yaw=70, move=(.15, 0, -.65)))
    rifle = box((.045, .05, .92), BLACK); rifle.box([-.02, .01, .02], [.16, .045, .1], BLACK); rifle.box([-.03, 0, -.5], [.07, .055, -.26], STEEL)
    mesh.merge(turned(rifle, (0, 0, 0), yaw=-35, move=(-.2, 0, -.15)))
    for i in range(3):
        mesh.merge(turned(box((.12, .02, .34), BANDAGE), (0, 0, 0), yaw=chance.uniform(0, 360), move=(chance.uniform(-.8, .3), 0, chance.uniform(.4, .95))))
    return mesh


def fittings(chance):
    mesh = Mesh()
    wheel = Mesh(); wheel.cylinder([0, 0, 0], [0, .22, 0], .4, BLACK, 14, .22); wheel.cylinder([0, .04, 0], [0, .15, 0], .23, STEEL, 10)
    mesh.merge(turned(wheel, (0, 0, 0), pitch=5, move=(-.5, .03, .35)))
    mesh.merge(turned(box((.85, .05, .55), STEEL), (0, 0, 0), yaw=25, roll=14, move=(.65, .1, -.2)))
    mesh.merge(turned(box((.35, .04, .7), BLACK), (0, 0, 0), yaw=-40, pitch=-12, move=(-.15, .07, -.8)))
    can = box((.17, .44, .33), SAND, .02); can.box([-.05, .44, -.1], [.05, .49, .1], SAND)
    mesh.merge(turned(can, (0, 0, 0), yaw=15, roll=90, move=(.85, .09, .75)))
    for i in range(5):
        mesh.merge(turned(box((chance.uniform(.08, .2), .03, chance.uniform(.1, .3)), BLACK), (0, 0, 0), yaw=chance.uniform(0, 360), move=(chance.uniform(-1.1, 1.1), 0, chance.uniform(-1.1, 1.1))))
    return mesh


if __name__ == '__main__':
    for number, build in enumerate((casings, crates, equipment, fittings)):
        name = build.__name__
        path = SOURCE/'sources/battle_litter'/f'{name}.gltf'
        path.parent.mkdir(parents=True, exist_ok=True)
        print(name, build(random.Random(number+1)).export(path)['triangles'])
        record = dict(id=f'mesh.world.litter.{name}', type='mesh', source=f'../../sources/battle_litter/{name}.gltf',
                      materialReferences=['material.world.litter'])
        asset = SOURCE/'meshes/litter'/f'{name}.asset.json'
        asset.parent.mkdir(parents=True, exist_ok=True)
        asset.write_text(json.dumps(record, indent=2)+'\n', encoding='utf-8', newline='\n')
