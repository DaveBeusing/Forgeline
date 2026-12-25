"""Generate the settlement kit: buildings, vehicles, field crops and trees for the battlefields.

Requires NumPy and Pillow. assets/source/world/authoring/settlement.kit.json holds the recipes. The same recipes
always give the same files. Run without arguments after a change and commit the result.
"""
import argparse
import hashlib
import json
import struct
import sys
from pathlib import Path
import numpy as np

sys.path.insert(0, str(Path(__file__).with_name('settlement')))
import models      # noqa: E402
import surfaces    # noqa: E402

ROOT = Path(__file__).resolve().parents[1]
WORLD = ROOT / 'assets/source/world'
PREFIX = 'mesh.world.settlement.'
MATERIAL = 'material.world.settlement'


def pin_bounds(mesh, lo, hi):
    """The renderer scales a model by its bounds. Two specks give the coarse form the bounds of the fine one."""
    for corner, step in ((lo, .01), (hi, -.01)):
        a, b, c = np.array(corner), np.array(corner), np.array(corner)
        b[0] += step
        c[2] += step
        u, v = surfaces.uv_rect('rubber')[:2]
        mesh.polygon((a, c, b) if step > 0 else (a, c, b), ((u, v), (u, v + .001), (u + .001, v)))


def pack(mesh, path):
    """Binary glTF with one material slot."""
    positions, normals = np.asarray(mesh.positions, '<f4'), np.asarray(mesh.normals, '<f4')
    uvs, indices = np.asarray(mesh.uvs, '<f4'), np.asarray(mesh.indices, '<u4')
    # Equal corners share one vertex.
    rows = np.round(np.hstack((positions, normals, uvs)), 5)
    _, first, inverse = np.unique(rows, axis=0, return_index=True, return_inverse=True)
    order = np.argsort(first)
    rank = np.empty_like(order)
    rank[order] = np.arange(len(order))
    first, indices = first[order], rank[inverse.reshape(-1)[indices]].astype('<u4')
    triangles = indices.reshape(-1, 3)
    corners = positions[first][triangles]
    area = np.linalg.norm(np.cross(corners[:, 1] - corners[:, 0], corners[:, 2] - corners[:, 0]), axis=1)
    indices = triangles[area > 1e-7].reshape(-1)
    arrays = (positions[first], normals[first], uvs[first], indices)
    blob, views, accessors = b'', [], []
    for array, kind, component in zip(arrays, ('VEC3', 'VEC3', 'VEC2', 'SCALAR'), (5126, 5126, 5126, 5125)):
        data = array.tobytes()
        views.append(dict(buffer=0, byteOffset=len(blob), byteLength=len(data), target=34963 if kind == 'SCALAR' else 34962))
        accessor = dict(bufferView=len(views) - 1, componentType=component, count=len(array), type=kind)
        if len(accessors) == 0:
            accessor.update(min=array.min(0).tolist(), max=array.max(0).tolist())
        accessors.append(accessor)
        blob += data
    document = dict(asset=dict(version='2.0', generator='ForgeLine settlement authoring'), scene=0,
                    scenes=[dict(nodes=[0])], nodes=[dict(mesh=0)], buffers=[dict(byteLength=len(blob))],
                    bufferViews=views, accessors=accessors,
                    meshes=[dict(name=path.stem, primitives=[dict(attributes=dict(POSITION=0, NORMAL=1, TEXCOORD_0=2), indices=3, mode=4)])])
    text = json.dumps(document, separators=(',', ':')).encode()
    text += b' ' * (-len(text) % 4)
    path.write_bytes(struct.pack('<4sII', b'glTF', 2, 28 + len(text) + len(blob)) +
                     struct.pack('<I4s', len(text), b'JSON') + text + struct.pack('<I4s', len(blob), b'BIN\0') + blob)
    return len(indices) // 3


def write_json(path, value):
    path.write_text(json.dumps(value, indent=2) + '\n', encoding='utf-8', newline='\n')


def write_textures():
    folder = WORLD / 'textures/settlement'
    surfaces.write(folder)
    for name, usage, space, size, mips in (('base', 'baseColor', 'srgb', 2048, 5), ('normal', 'normal', 'linear', 1024, 4),
                                           ('orm', 'orm', 'linear', 512, 3)):
        write_json(folder / f'settlement_{name}.asset.json', dict(
            id=f'texture.world.settlement.{name}', type='texture', source=f'settlement_{name}.png', textureUsage=usage,
            textureColorSpace=space, textureGenerateMipmaps=True, textureMaxDimension=size, textureFormat='bc7Unorm',
            textureMaxMipLevels=mips, textureCompressionQuality='balanced'))
    folder = WORLD / 'materials/common'
    write_json(folder / 'settlement.asset.json', dict(id=MATERIAL, type='material', source='settlement.material.json'))
    write_json(folder / 'settlement.material.json', dict(
        baseColorFactor=[1, 1, 1, 1], metallicFactor=1, roughnessFactor=1, baseColorTexture='texture.world.settlement.base',
        normalTexture='texture.world.settlement.normal', ormTexture='texture.world.settlement.orm', uvScale=[1, 1]))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=WORLD / 'meshes/settlement', help='folder for the models')
    parser.add_argument('--models-only', action='store_true', help='keep the textures')
    arguments = parser.parse_args()
    kit = json.loads((WORLD / 'authoring/settlement.kit.json').read_text(encoding='utf-8'))
    arguments.output.mkdir(parents=True, exist_ok=True)
    report = {}
    for name, recipe in kit['models'].items():
        fine, coarse = models.build(recipe, True), models.build(recipe, False)
        corners = np.vstack((fine.positions, coarse.positions))
        lo, hi = corners.min(0), corners.max(0)
        pin_bounds(fine, lo, hi)
        pin_bounds(coarse, lo, hi)
        files = {}
        for mesh, suffix in ((fine, ''), (coarse, '_lod1')):
            path = arguments.output / f'{name}{suffix}.glb'
            files[suffix] = pack(mesh, path)
            definition = dict(id=PREFIX + name + suffix, type='mesh', source=path.name, materialReferences=[MATERIAL])
            if not suffix:
                definition['lods'] = [dict(level=1, assetId=PREFIX + name + '_lod1', maxDistance=recipe.get('distance', 260))]
            write_json(arguments.output / f'{name}{suffix}.asset.json', definition)
        size = [round(float(v), 3) for v in hi - lo]
        report[name] = dict(sizeMeters=size, centreMeters=[round(float(v), 3) for v in ((lo + hi) / 2)[[0, 2]]],
                            triangles=files[''], coarseTriangles=files['_lod1'],
                            sha256=hashlib.sha256((arguments.output / f'{name}.glb').read_bytes()).hexdigest())
    write_json(arguments.output / 'exports.json', report)
    if not arguments.models_only:
        write_textures()
    for name, entry in report.items():
        print(f"{name:22} {entry['triangles']:5} {entry['coarseTriangles']:5}  {entry['sizeMeters']}")


if __name__ == '__main__':
    main()
