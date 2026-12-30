"""Generate the forest kit: trees, shrubs, dead wood and stumps, each with three detail levels and a card with pictures.

Requires NumPy and Pillow. assets/source/world/authoring/forest.kit.json holds the recipes. The same recipes always give
the same files. The asset compiler takes the pictures of the cards. Run without arguments after a change and commit the result.
"""
import argparse
import hashlib
import json
import sys
from pathlib import Path
import numpy as np

sys.path.insert(0, str(Path(__file__).with_name('forest')))
import atlas       # noqa: E402
import plants      # noqa: E402
from model_files import pack, write_json, write_views    # noqa: E402

ROOT = Path(__file__).resolve().parents[1]
WORLD = ROOT / 'assets/source/world'
PREFIX = 'mesh.world.forest.'
MATERIAL = 'material.world.forest.'
TEXTURE = 'texture.world.forest.'
# What only one climate shows has its name in the id, so that other matches do not load it.
CLIMATES = {'winter': 'world.winter.forest', 'golden': 'world.autumn.forest'}


def season_id(kind, season, views=False):
    if season in CLIMATES:
        return f'{kind}.{CLIMATES[season]}' + ('_views' if views else '')
    return f'{kind}.world.forest.' + ('views_' if views else '') + season


def recipes(kit):
    """All plants with their own name, in a fixed order."""
    for species, entry in kit['species'].items():
        for letter, variant in zip('abc', entry['variants'], strict=True):
            yield f'{species}_{letter}', entry['base'] | variant
    yield from kit['plants'].items()


def pin_bounds(mesh, lo, hi):
    """The renderer scales a plant by its bounds. Two specks give every level the bounds of the finest one."""
    u, v = atlas.uv_rect('bark_oak')[:2]
    for corner, step in ((lo, .01), (hi, -.01)):
        a, b, c = np.array(corner), np.array(corner), np.array(corner)
        b[0] += step
        c[2] += step
        mesh.polygon((a, c, b), ((u, v), (u, v + .001), (u + .001, v)))


def material(season):
    return dict(baseColorFactor=[1, 1, 1, 1], metallicFactor=0, roughnessFactor=1, baseColorTexture=season_id('texture', season),
                normalTexture=TEXTURE + 'normal', ormTexture=TEXTURE + 'orm', uvScale=[1, 1], foliage=True)


def write_textures(pictures):
    folder = WORLD / 'textures/forest'
    pictures.write(folder)
    for name, usage, space, size, mips in (*((season, 'baseColor', 'srgb', 1024, 5) for season in atlas.SEASONS),
                                           ('normal', 'normal', 'linear', 512, 4), ('orm', 'orm', 'linear', 512, 4)):
        write_json(folder / f'forest_{name}.asset.json', dict(
            id=season_id('texture', name) if name in atlas.SEASONS else TEXTURE + name, type='texture', source=f'forest_{name}.png', textureUsage=usage, textureColorSpace=space,
            textureGenerateMipmaps=True, textureMaxDimension=size, textureFormat='bc7Unorm', textureMaxMipLevels=mips,
            textureCompressionQuality='balanced'))
    folder = WORLD / 'materials/common'
    for season in atlas.SEASONS:
        write_json(folder / f'forest_{season}.asset.json', dict(id=season_id('material', season), type='material', source=f'forest_{season}.material.json'))
        write_json(folder / f'forest_{season}.material.json', material(season))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--output', type=Path, default=WORLD / 'meshes/forest', help='folder for the models')
    parser.add_argument('--models-only', action='store_true', help='keep the textures')
    arguments = parser.parse_args()
    kit = json.loads((WORLD / 'authoring/forest.kit.json').read_text(encoding='utf-8'))
    arguments.output.mkdir(parents=True, exist_ok=True)
    report, views = {}, []
    for name, recipe in recipes(kit):
        levels = [plants.build(recipe, level) for level in range(plants.LEVELS)]
        corners = np.vstack([level.positions for level in levels])
        # Every level turns around the same point, the foot of the plant.
        reach = np.abs(corners[:, [0, 2]]).max()
        lo, hi = np.array((-reach, corners[:, 1].min(), -reach)), np.array((reach, corners[:, 1].max(), reach))
        last = len(levels)
        if recipe['form'] != 'stump':
            views.append(f'{PREFIX}{name}_lod1')
            last += 1
        triangles = []
        for level, mesh in enumerate(levels):
            pin_bounds(mesh, lo, hi)
            suffix = f'_lod{level}' if level else ''
            path = arguments.output / f'{name}{suffix}.glb'
            triangles.append(pack(mesh, path, 'ForgeLine forest authoring'))
            definition = dict(id=PREFIX + name + suffix, type='mesh', source=path.name, materialReferences=[MATERIAL + 'summer'])
            if not level:
                # The distances only order the levels. The renderer chooses by size on the screen.
                definition['lods'] = [dict(level=i, assetId=f'{PREFIX}{name}_lod{i}', maxDistance=(120, 320, 4000)[i - 1]) for i in range(1, last)]
            write_json(arguments.output / f'{name}{suffix}.asset.json', definition)
        if last > len(levels):
            triangles.append(2)
        report[name] = dict(sizeMeters=[round(float(v), 3) for v in hi - lo], footMeters=round(float(-lo[1]), 3), triangles=triangles,
                            sha256=hashlib.sha256((arguments.output / f'{name}.glb').read_bytes()).hexdigest())
        print(f'{name:12} {report[name]["sizeMeters"]} {triangles}')
    write_json(arguments.output / 'exports.json', report)
    if not arguments.models_only:
        write_views(WORLD, 'forest', 64, 4, views, [
            (season_id('material', season), season_id('material', season, views=True), material(season)) for season in atlas.SEASONS], TEXTURE, lambda stem: f'{PREFIX}{stem}_lod3')
        write_textures(atlas.Atlas())


if __name__ == '__main__':
    main()
