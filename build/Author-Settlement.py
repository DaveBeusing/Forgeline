"""Generate the settlement kit: buildings, vehicles, field crops and trees for the battlefields.

Requires NumPy and Pillow. assets/source/world/authoring/settlement.kit.json holds the recipes. The same recipes
always give the same files. Run without arguments after a change and commit the result.
"""
import argparse
import hashlib
import json
import sys
from pathlib import Path
import numpy as np

sys.path.insert(0, str(Path(__file__).with_name('settlement')))
import models      # noqa: E402
import surfaces    # noqa: E402
import damage     # noqa: E402
from model_files import pack, write_json, write_views    # noqa: E402

ROOT = Path(__file__).resolve().parents[1]
WORLD = ROOT / 'assets/source/world'
PREFIX = 'mesh.world.settlement.'
MATERIAL = 'material.world.settlement'
LARGE = 9           # houses of this size in meters end with a card that shows pictures of them
# From this size on a small picture is too blurred, and a map has only a few of them. They keep their reduced mesh.
LANDMARK = 80
SURFACE = dict(baseColorFactor=[1, 1, 1, 1], metallicFactor=1, roughnessFactor=1, baseColorTexture='texture.world.settlement.base',
               normalTexture='texture.world.settlement.normal', ormTexture='texture.world.settlement.orm', uvScale=[1, 1], fineSurfaces=surfaces.fine_rows())


def pin_bounds(mesh, lo, hi):
    """The renderer scales a model by its bounds. Two specks give every form the same bounds."""
    for corner, step in ((lo, .01), (hi, -.01)):
        a, b, c = np.array(corner), np.array(corner), np.array(corner)
        b[0] += step
        c[2] += step
        u, v = surfaces.uv_rect('rubber')[:2]
        mesh.polygon((a, c, b) if step > 0 else (a, c, b), ((u, v), (u, v + .001), (u + .001, v)))


def resolve(kit, name):
    """A variant names the recipe it changes."""
    recipe = kit['models'][name]
    return {**kit['models'][recipe['like']], **recipe} if 'like' in recipe else recipe


def sort_parts(mesh):
    """Puts the triangles of every part next to each other and returns their ranges."""
    parts = np.asarray(mesh.parts)
    mesh.indices = np.asarray(mesh.indices).reshape(-1, 3)[np.argsort(parts, kind='stable')].reshape(-1).tolist()
    mesh.parts = np.sort(parts).tolist()


def ranges(mesh):
    """First triangle and count of every part, as written to the file."""
    corners = np.asarray(mesh.positions, '<f4')[np.asarray(mesh.indices).reshape(-1, 3)]
    drawn = np.linalg.norm(np.cross(corners[:, 1] - corners[:, 0], corners[:, 2] - corners[:, 0]), axis=1) > 1e-7
    counts = [int((drawn & (np.asarray(mesh.parts) == i)).sum()) for i in range(len(models.PARTS))]
    return {name: [sum(counts[:i]), counts[i]] for i, name in enumerate(models.PARTS)}


def windows(mesh, lo, hi):
    """Where soldiers can look out, in centimetres from the middle of the model and from its lower edge.

    Windows of one wall that repeat on several floors share an entry: the way out (x, z), the distance of the wall from the
    middle, the lower edges of the windows, and their places along the wall."""
    middle, rows = (lo + hi) / 2, {}
    for x, z, sill, out_x, out_z in mesh.openings:
        side = (round(out_x), round(out_z))
        x, z = x - middle[0], z - middle[2]
        wall, place = (z * side[1], x) if side[1] else (x * side[0], z)
        rows.setdefault((side, round(wall * 100), round((sill - lo[1]) * 100)), []).append(round(place * 100))
    shared = {}
    for (side, wall, sill), places in rows.items():
        shared.setdefault((side, wall, tuple(sorted(set(places)))), []).append(sill)
    entry = dict(walls=[dict(out=side, wall=wall, sills=sorted(sills), places=places) for (side, wall, places), sills in shared.items()])
    if mesh.flat:
        x0, z0, x1, z1, y = mesh.flat
        entry['roof'] = [round(float(v) * 100) for v in (x0 - middle[0], z0 - middle[2], x1 - middle[0], z1 - middle[2], y - lo[1])]
    return entry


def write_textures():
    folder = WORLD / 'textures/settlement'
    surfaces.write(folder)
    for name, usage, space, size, mips in (('base', 'baseColor', 'srgb', 2048, 5), ('normal', 'normal', 'linear', 2048, 5),
                                           ('orm', 'orm', 'linear', 1024, 4)):
        write_json(folder / f'settlement_{name}.asset.json', dict(
            id=f'texture.world.settlement.{name}', type='texture', source=f'settlement_{name}.png', textureUsage=usage,
            textureColorSpace=space, textureGenerateMipmaps=True, textureMaxDimension=size, textureFormat='bc7Unorm',
            textureMaxMipLevels=mips, textureCompressionQuality='balanced'))
    folder = WORLD / 'materials/common'
    write_json(folder / 'settlement.asset.json', dict(id=MATERIAL, type='material', source='settlement.material.json'))
    write_json(folder / 'settlement.material.json', SURFACE)


def write_damage(name, recipe, meshes, lo, hi, folder):
    """Use the original coordinates and material. Derived assets never enter the procedural model palette."""
    folder.mkdir(parents=True, exist_ok=True)
    report = {}
    for state in damage.STATES:
        entry = dict(originalBounds=[lo.tolist(), hi.tolist()], triangles=[], sha256=[], visibleBounds=[], parts=[])
        for level, source in enumerate(meshes):
            mesh = damage.derive(source, recipe, state, lo, hi)
            visible = np.asarray(mesh.positions)
            entry['visibleBounds'].append([visible.min(0).tolist(), visible.max(0).tolist()])
            sort_parts(mesh)
            entry['parts'].append(ranges(mesh))
            pin_bounds(mesh, lo, hi)
            suffix = f'_lod{level}' if level else ''
            stem = f'{name}.{state}{suffix}'
            path = folder / f'{stem}.glb'
            entry['triangles'].append(pack(mesh, path))
            entry['sha256'].append(hashlib.sha256(path.read_bytes()).hexdigest())
            definition = dict(id=PREFIX + 'damage.' + stem, type='mesh', source=path.name, materialReferences=[MATERIAL])
            if not level:
                distance = recipe.get('distance', 260)
                definition['lods'] = [dict(level=i, assetId=f'{PREFIX}damage.{name}.{state}_lod{i}',
                                          maxDistance=distance * (1 if i == 1 else 3)) for i in range(1, len(meshes))]
            write_json(folder / f'{stem}.asset.json', definition)
        report[state] = entry
    section_levels = [damage.collapse_sections(source, recipe, lo, hi) for source in meshes]
    report['collapseSections'] = []
    for section in range(len(section_levels[0])):
        entry = dict(triangles=[], sha256=[])
        for level, sections in enumerate(section_levels):
            mesh = sections[section]
            sort_parts(mesh)
            pin_bounds(mesh, lo, hi)
            suffix = f'_lod{level}' if level else ''
            stem = f'{name}.collapse{section}{suffix}'
            path = folder / f'{stem}.glb'
            entry['triangles'].append(pack(mesh, path))
            entry['sha256'].append(hashlib.sha256(path.read_bytes()).hexdigest())
            definition = dict(id=PREFIX + 'damage.' + stem, type='mesh', source=path.name, materialReferences=[MATERIAL])
            if not level:
                distance = recipe.get('distance', 260)
                definition['lods'] = [dict(level=i, assetId=f'{PREFIX}damage.{name}.collapse{section}_lod{i}',
                                          maxDistance=distance * (1 if i == 1 else 3)) for i in range(1, len(meshes))]
            write_json(folder / f'{stem}.asset.json', definition)
        report['collapseSections'].append(entry)
    return report


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=WORLD / 'meshes/settlement', help='folder for the models')
    parser.add_argument('--models-only', action='store_true', help='keep the textures')
    parser.add_argument('--damage-only', action='store_true', help='write derived building damage without touching intact exports or textures')
    arguments = parser.parse_args()
    kit = json.loads((WORLD / 'authoring/settlement.kit.json').read_text(encoding='utf-8'))
    arguments.output.mkdir(parents=True, exist_ok=True)
    report, openings, views = {}, {}, []
    damage_report = {}
    for name in kit['models']:
        recipe = resolve(kit, name)
        meshes = [models.build(recipe, detail) for detail in models.levels(recipe)]
        # The reduced forms set the size, so the footprint and the height on the map never change with the detail.
        corners = np.vstack([mesh.positions for mesh in meshes[-2:]])
        lo, hi = corners.min(0), corners.max(0)
        near = np.asarray(meshes[0].positions)
        if (near.min(0) < lo - .0005).any() or (near.max(0) > hi + .0005).any():
            raise ValueError(f'The near form of {name} is larger than its reduced forms.')
        if recipe['form'] in models.FOUNDED:
            damage_report[name] = write_damage(name, recipe, meshes, lo, hi, arguments.output / 'damage')
        if arguments.damage_only:
            continue
        if meshes[0].openings:
            openings[name] = windows(meshes[0], lo, hi)
        triangles = []
        for level, mesh in enumerate(meshes):
            sort_parts(mesh)
            pin_bounds(mesh, lo, hi)
            suffix = f'_lod{level}' if level else ''
            path = arguments.output / f'{name}{suffix}.glb'
            triangles.append(pack(mesh, path))
            definition = dict(id=PREFIX + name + suffix, type='mesh', source=path.name, materialReferences=[MATERIAL])
            if not level:
                card = len(meshes) == 3 and LARGE <= (hi - lo).max() < LANDMARK
                distance = recipe.get('distance', 260)
                definition['lods'] = [dict(level=i, assetId=f'{PREFIX}{name}_lod{i}', maxDistance=distance * (1, 3, 6)[i - 1])
                                      for i in range(1, len(meshes) + card)]
                if card:
                    views.append(f'{PREFIX}{name}_lod1')
            write_json(arguments.output / f'{name}{suffix}.asset.json', definition)
        if card:
            triangles.append(2)
        size = [round(float(v), 3) for v in hi - lo]
        report[name] = dict(sizeMeters=size, centreMeters=[round(float(v), 3) for v in ((lo + hi) / 2)[[0, 2]]], triangles=triangles,
                            sha256=hashlib.sha256((arguments.output / f'{name}.glb').read_bytes()).hexdigest())
        if recipe['form'] in models.FOUNDED:
            report[name]['parts'] = ranges(meshes[0])
    original_folder = WORLD / 'meshes/settlement' if arguments.damage_only else arguments.output
    original_hashes = {}
    for name in damage_report:
        original_hashes[name] = []
        for level in range(3):
            suffix = f'_lod{level}' if level else ''
            path = original_folder / f'{name}{suffix}.glb'
            original_hashes[name].append(hashlib.sha256(path.read_bytes()).hexdigest())
    write_json(arguments.output / 'damage' / 'damage-exports.json',
               dict(version=1, material=MATERIAL, models=damage_report, originalMeshesSha256=original_hashes))
    if not arguments.damage_only:
        write_json(arguments.output / 'exports.json', report)
        lines = ',\n'.join(f'"{name}":{json.dumps(entry, separators=(",", ":"))}' for name, entry in openings.items())
        (arguments.output / 'windows.json').write_text('{\n' + lines + '\n}\n', encoding='utf-8', newline='\n')
    if not arguments.models_only and not arguments.damage_only:
        write_textures()
        write_views(WORLD, 'settlement', 48, 5, views, [(MATERIAL, f'{MATERIAL}.views', {k: v for k, v in SURFACE.items() if k != 'fineSurfaces'})], 'texture.world.settlement.', lambda stem: f'{PREFIX}{stem}_lod3')
    for name, entry in report.items():
        print(f"{name:22} {entry['triangles']}  {entry['sizeMeters']}")


if __name__ == '__main__':
    main()
