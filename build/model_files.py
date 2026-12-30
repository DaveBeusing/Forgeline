"""Write the models and definitions of the authoring scripts next to this file."""
import json
import struct
import numpy as np


def mirrored(uvs, indices):
    """One for every corner whose triangle shows the texture mirrored."""
    triangles = indices.reshape(-1, 3)
    a, b, c = (uvs[triangles[:, i]].astype(float) for i in range(3))
    turned = (b - a)[:, 0] * (c - a)[:, 1] - (b - a)[:, 1] * (c - a)[:, 0] > 0
    result = np.zeros(len(uvs), '<f4')
    result[triangles[turned].reshape(-1)] = 1
    return result


def check_tangents(path, positions, normals, uvs, indices):
    """The importer derives a tangent for every vertex. Without one, the model cannot use its normal map."""
    triangles = indices.reshape(-1, 3)
    p, t = positions[triangles].astype(float), uvs[triangles].astype(float)
    edges, steps = p[:, 1:] - p[:, :1], t[:, 1:] - t[:, :1]
    area = steps[:, 0, 0] * steps[:, 1, 1] - steps[:, 0, 1] * steps[:, 1, 0]
    valid = abs(area) > 1e-10
    tangents = np.zeros_like(edges[:, 0])
    tangents[valid] = (edges[valid, 0] * steps[valid, 1, 1:] - edges[valid, 1] * steps[valid, 0, 1:]) / area[valid, None]
    total = np.zeros(positions.shape)
    for corner in range(3):
        np.add.at(total, triangles[:, corner], tangents)
    total -= normals * (total * normals).sum(1, keepdims=True)
    if (np.linalg.norm(total, axis=1) < 1e-5).any():
        raise ValueError(f'{path.name} has a surface without a direction for its normal map.')


def pack(mesh, path, generator='ForgeLine settlement authoring'):
    """Binary glTF with one material slot."""
    positions, normals = np.asarray(mesh.positions, '<f4'), np.asarray(mesh.normals, '<f4')
    uvs, indices = np.asarray(mesh.uvs, '<f4'), np.asarray(mesh.indices, '<u4')
    # Equal corners share one vertex, unless one shows the texture mirrored. A shared tangent would cancel itself out there.
    rows = np.round(np.hstack((positions, normals, uvs, mirrored(uvs, indices)[:, None])), 5)
    _, first, inverse = np.unique(rows, axis=0, return_index=True, return_inverse=True)
    order = np.argsort(first)
    rank = np.empty_like(order)
    rank[order] = np.arange(len(order))
    first, indices = first[order], rank[inverse.reshape(-1)[indices]].astype('<u4')
    triangles = indices.reshape(-1, 3)
    corners = positions[first][triangles]
    area = np.linalg.norm(np.cross(corners[:, 1] - corners[:, 0], corners[:, 2] - corners[:, 0]), axis=1)
    used, indices = np.unique(triangles[area > 1e-7].reshape(-1), return_inverse=True)
    first, indices = first[used], indices.reshape(-1).astype('<u4')
    check_tangents(path, positions[first], normals[first], uvs[first], indices)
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
    document = dict(asset=dict(version='2.0', generator=generator), scene=0,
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


def write_views(world, name, picture, columns, sources, materials, texture, card):
    """Describe a sheet with pictures of the meshes from 32 directions. The asset compiler takes them.

    sources names the photographed mesh of every card. materials maps the source materials to those of the cards. texture and
    card are the prefix of the textures and a function that gives the id of a card.
    """
    folder = world / 'meshes' / name
    sheet = f'{name}.views.json'
    write_json(folder / sheet, dict(picture=picture, yaws=8, pitches=4, columns=columns, materials=[source for source, *_ in materials], meshes=list(sources)))
    # Normals and surfaces need less detail than the colours.
    half = max(columns * 8, -(-len(sources) // columns) * 4) * picture // 2
    shared = dict(type='texture', source=sheet, textureGenerateMipmaps=True, textureFormat='bc7Unorm', textureMaxMipLevels=5, textureCompressionQuality='fast')
    for source, target, definition in materials:
        climate, stem = target.split('.')[2:]
        season = stem.removeprefix(f'{name}_') + ('' if climate == name else f'_of_{climate}')
        write_json(folder / f'{name}_{season}.asset.json', dict(
            id=target.replace('material.', 'texture.', 1), viewsOf=source, textureUsage='baseColor', textureColorSpace='srgb', **shared))
        write_json(folder / f'{name}_{season}_material.asset.json', dict(id=target, type='material', source=f'{name}_{season}.material.json'))
        write_json(folder / f'{name}_{season}.material.json', dict(
            definition, baseColorTexture=target.replace('material.', 'texture.', 1), normalTexture=f'{texture}views_normal', ormTexture=f'{texture}views_orm', views=True))
    write_json(folder / f'{name}_views_normal.asset.json', dict(id=f'{texture}views_normal', textureUsage='normal', textureColorSpace='linear', textureMaxDimension=half, **dict(shared, textureMaxMipLevels=4)))
    write_json(folder / f'{name}_views_orm.asset.json', dict(id=f'{texture}views_orm', textureUsage='orm', textureColorSpace='linear', textureMaxDimension=half, **dict(shared, textureMaxMipLevels=4)))
    for source in sources:
        stem = source.rsplit('.', 1)[1].rsplit('_lod', 1)[0]
        write_json(folder / f'{stem}_lod3.asset.json', dict(id=card(stem), type='mesh', source=sheet, viewsOf=source, materialReferences=[materials[0][1]]))
